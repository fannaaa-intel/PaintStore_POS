Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

' =============================================================================
'  LoginCanvas  -  the left column of the sign-in page (Dec 22 2026; replaced
'  the fan deck and the rotating sayings).
'
'  One idea, told once: a wide paintbrush loaded with the store's six colours
'  paints a single stroke across the column when the page opens, then rests at
'  the end of it. Ink drops gather on the brush, fall, and land in a small
'  pool of paint; each landing recolours the pool and the word "color" in the
'  headline (and, through ColorLanded, the stroke under "Welcome back").
'
'  Interaction: the brush leans a little toward the mouse, a click leaves an
'  ink drop, and Nudge() (called when a field gets the focus) lets the next
'  drop go early.
'
'  How it stays cheap: everything that does not move (background, painted
'  stroke, logo, text, the dry-brush edge) lives in one bitmap. The stroke is
'  added to it a few segments at a time while the brush travels, so a frame is
'  a blit plus the brush, the drop and the pool, and after the opening only
'  those small areas are invalidated (~30 fps). The timer stops while the page
'  is hidden. With motion off (Windows setting or PAINTPOS_MOTION=off) the
'  finished picture is drawn at once and nothing moves.
' =============================================================================
Public Class LoginCanvas
    Inherits Control

    ''' <summary>A drop reached the pool; the page may pick up its colour.</summary>
    Public Event ColorLanded(clr As Color)

    ' Width of the ragged, dry-brush right edge (white shows through it).
    Public Const EdgeW As Integer = 18

    ' The brush's load, top edge of the stroke to the bottom edge.
    Private Shared ReadOnly Load() As Color = {
        PaintArt.Coral, PaintArt.Orange, PaintArt.Yellow, PaintArt.Sage, PaintArt.Teal, PaintArt.Blue}

    ' ── Timing (seconds) ─────────────────────────────────────────────────────
    Private Const IntroSec As Double = 1.7       ' the brush crosses the column
    Private Const HangSec As Double = 1.3        ' a drop gathers on the bristles
    Private Const SettleSec As Double = 2.6      ' ripples die away
    Private Const SpreadSec As Double = 0.9      ' the new colour fills the pool
    Private Const InkSec As Double = 2.4         ' life of a clicked ink drop

    Private Const Segs As Integer = 170          ' path samples
    Private Const Hairs As Integer = 84          ' bristle tracks in the stroke

    Private ReadOnly _clock As New Stopwatch()
    Private ReadOnly _timer As New Timer With {.Interval = 15}
    Private _started As Boolean

    ' ── Geometry (rebuilt on resize) ─────────────────────────────────────────
    Private _k As Single = 1                     ' scale against a 760 x 768 column
    Private _strokeW As Single
    Private ReadOnly _ctr(Segs) As PointF
    Private ReadOnly _tan(Segs) As PointF
    Private _pool As PointF
    Private _poolR As SizeF
    Private _base As Bitmap
    Private _painted As Integer
    Private _wordRect As Rectangle

    ' ── Moving parts ─────────────────────────────────────────────────────────
    Private _lean As Double                      ' degrees, follows the mouse
    Private _leanTo As Double
    Private _dropAt As Double = -1               ' when the current drop began to gather
    Private _dropFrom As PointF                  ' where it let go
    Private _dropLanded As Boolean
    Private _dropN As Integer                    ' which colour is falling
    Private _poolOld As Color = Color.Empty      ' empty until the first landing
    Private _poolNew As Color = Color.Empty
    Private _landedAt As Double = -10

    ' Two runs of wet paint off the low side of the stroke, after the opening:
    ' where along the stroke, how far (px at scale 1), how wide.
    Private Shared ReadOnly Drips() As (At As Double, Len As Single, W As Single) = {(0.735, 46.0F, 9.0F), (0.665, 24.0F, 6.5F)}
    Private Const DripSec As Double = 3.4
    Private _dripAt As Double = -1

    Private Structure Ink
        Public At As PointF
        Public Clr As Color
        Public Born As Double
        Public Seed As Integer
    End Structure
    Private ReadOnly _ink As New List(Of Ink)
    Private _inkN As Integer

    Private _storeName As String = StoreSettings.DEF_NAME

    Public Sub New()
        SetStyle(ControlStyles.AllPaintingInWmPaint Or ControlStyles.OptimizedDoubleBuffer Or
                 ControlStyles.UserPaint Or ControlStyles.Opaque, True)
        SetStyle(ControlStyles.Selectable, False)
        TabStop = False
        BackColor = Theme.Sidebar
        AccessibleRole = AccessibleRole.Graphic
        AddHandler _timer.Tick, AddressOf OnFrame
    End Sub

    ''' <summary>The name shown beside the logo (Admin > Store Settings).</summary>
    Public Property StoreName As String
        Get
            Return _storeName
        End Get
        Set(value As String)
            _storeName = If(value, "")
            AccessibleName = _storeName
            Rebuild()
        End Set
    End Property

    ''' <summary>Starts the opening stroke. Call once, when the page is shown.</summary>
    Public Sub Start()
        If _started Then Return
        _started = True
        If Not Motion.Enabled Then
            PaintSegments(Segs)
            _poolNew = PaintArt.Teal
            Rebuild()
            RaiseEvent ColorLanded(_poolNew)
            Return
        End If
        _clock.Start()
        _timer.Start()
    End Sub

    ''' <summary>Lets the next drop fall early (a field got the focus).</summary>
    Public Sub Nudge()
        If Not _timer.Enabled OrElse _dropAt < 0 Then Return
        Dim t As Double = Now - _dropAt
        If Not _dropLanded Then
            If t < HangSec - 0.25 Then _dropAt = Now - (HangSec - 0.25)
        ElseIf Now - _landedAt > 0.5 Then
            NextDrop(HangSec - 0.45)
        End If
    End Sub

    Private ReadOnly Property Now As Double
        Get
            Return _clock.Elapsed.TotalSeconds
        End Get
    End Property

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then
            _timer.Dispose()
            If _base IsNot Nothing Then _base.Dispose()
            _base = Nothing
        End If
        MyBase.Dispose(disposing)
    End Sub

    Protected Overrides Sub OnVisibleChanged(e As EventArgs)
        MyBase.OnVisibleChanged(e)
        If Not _started OrElse Not Motion.Enabled Then Return
        If Visible Then
            _clock.Start() : _timer.Start()
        End If
    End Sub

    Protected Overrides Sub OnResize(e As EventArgs)
        MyBase.OnResize(e)
        Rebuild()
    End Sub

    Protected Overrides Sub OnMouseMove(e As MouseEventArgs)
        MyBase.OnMouseMove(e)
        If Height > 0 Then _leanTo = 5.0 * (e.Y / CDbl(Height) - 0.5) * 2
    End Sub

    Protected Overrides Sub OnMouseLeave(e As EventArgs)
        MyBase.OnMouseLeave(e)
        _leanTo = 0
    End Sub

    Protected Overrides Sub OnMouseDown(e As MouseEventArgs)
        MyBase.OnMouseDown(e)
        If Not _timer.Enabled Then Return
        If _ink.Count >= 8 Then _ink.RemoveAt(0)
        _ink.Add(New Ink With {.At = e.Location, .Clr = Load(_inkN Mod Load.Length), .Born = Now, .Seed = 11 + _inkN * 7})
        _inkN += 1
    End Sub

    ' ── Frame ────────────────────────────────────────────────────────────────
    Private Sub OnFrame(sender As Object, e As EventArgs)
        ' After a log-in this page stays loaded but hidden. WinForms does not
        ' tell a child when its form hides, so the frame checks for itself;
        ' OnVisibleChanged (which does run on show) starts it again.
        If Not Visible Then
            _timer.Stop() : _clock.Stop()
            Return
        End If
        If _base Is Nothing Then Return
        Dim t As Double = Now

        If _painted < Segs Then
            PaintSegments(CInt(Math.Floor(Motion.EaseInOut(Math.Min(1.0, t / IntroSec)) * Segs)))
            If _painted >= Segs Then
                _timer.Interval = 30
                _dripAt = t
                NextDrop(0)
            End If
            Invalidate()
            Return
        End If

        InvalidateF(BrushBounds())
        If t - _dripAt < DripSec + 0.3 Then
            For Each d In Drips
                Dim p = OnStroke(CInt(d.At * Segs), 0.9F)
                InvalidateF(New RectangleF(p.X - 12 * _k, p.Y - 8 * _k, 24 * _k, (d.Len + 24) * _k))
            Next
        End If
        _lean += (_leanTo - _lean) * 0.12

        If _dropAt >= 0 Then
            Dim age As Double = t - _dropAt
            If Not _dropLanded Then
                If age < HangSec Then _dropFrom = DropOrigin()
                If age >= HangSec + FallSec() Then
                    _dropLanded = True
                    _landedAt = t
                    _poolOld = _poolNew
                    _poolNew = Load(_dropN)
                    RaiseEvent ColorLanded(_poolNew)
                End If
            ElseIf t - _landedAt > SettleSec Then
                NextDrop(0)
            End If
            InvalidateF(DropBounds())
            If t - _landedAt < SettleSec + 0.2 Then
                InvalidateF(PoolBounds())
                If t - _landedAt < SpreadSec + 0.2 Then Invalidate(_wordRect)
            End If
        End If

        For i As Integer = _ink.Count - 1 To 0 Step -1
            Dim r As Single = 62 * _k
            InvalidateF(New RectangleF(_ink(i).At.X - r, _ink(i).At.Y - r, r * 2, r * 2))
            If t - _ink(i).Born > InkSec Then _ink.RemoveAt(i)
        Next
    End Sub

    Private Sub NextDrop(headStart As Double)
        If _dropLanded Then _dropN = (_dropN + 1) Mod Load.Length
        _dropLanded = False
        _dropAt = Now - headStart
        _dropFrom = DropOrigin()
    End Sub

    Private Sub InvalidateF(r As RectangleF)
        Dim b As Rectangle = Rectangle.Ceiling(r)
        b.Inflate(2, 2)
        Invalidate(b)
    End Sub

    ' ── Geometry ─────────────────────────────────────────────────────────────
    Private Sub Rebuild()
        If Width < 60 OrElse Height < 60 Then Return
        _k = Math.Max(0.6F, Math.Min(Width / 760.0F, Height / 768.0F))
        _strokeW = 118 * _k

        ' One S-curve: in from the left edge, a dip, then up to the right.
        Dim w As Single = Width, h As Single = Height
        Dim p0 As New PointF(-70 * _k, h * 0.33F), p1 As New PointF(w * 0.24F, h * 0.2F)
        Dim p2 As New PointF(w * 0.3F, h * 0.8F), p3 As New PointF(w * 0.63F, h * 0.48F)
        For i As Integer = 0 To Segs
            Dim t As Single = CSng(i / Segs), u As Single = 1 - t
            _ctr(i) = New PointF(
                u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X,
                u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y)
            Dim dx As Single = u * u * (p1.X - p0.X) + 2 * u * t * (p2.X - p1.X) + t * t * (p3.X - p2.X)
            Dim dy As Single = u * u * (p1.Y - p0.Y) + 2 * u * t * (p2.Y - p1.Y) + t * t * (p3.Y - p2.Y)
            Dim l As Single = CSng(Math.Sqrt(dx * dx + dy * dy))
            _tan(i) = New PointF(dx / l, dy / l)
        Next

        ' The pool sits straight under the corner the drops fall from.
        _poolR = New SizeF(98 * _k, 14 * _k)
        _pool = New PointF(DropOrigin(True).X, h - 92 * _k)

        If _base IsNot Nothing Then _base.Dispose()
        _base = New Bitmap(Width, Height, Imaging.PixelFormat.Format32bppPArgb)
        Using g = Graphics.FromImage(_base)
            g.Clear(Theme.Sidebar)
            Surface.HighQuality(g)
            DrawText(g)
        End Using
        Dim upTo As Integer = _painted
        _painted = 0
        PaintSegments(upTo)
        Using g = Graphics.FromImage(_base)
            DrawEdge(g)
        End Using
        Invalidate()
    End Sub

    ' A point on the stroke: segment i, u = -1 (top edge) .. 1 (bottom edge).
    Private Function OnStroke(i As Integer, u As Single) As PointF
        ' Pressure: the stroke swells and thins a little along its length.
        Dim half As Single = _strokeW / 2 * CSng(1 + 0.05 * Math.Sin(i * 0.055) + 0.02 * Math.Sin(i * 0.21))
        Return New PointF(_ctr(i).X - _tan(i).Y * half * u, _ctr(i).Y + _tan(i).X * half * u)
    End Function

    Private Function BrushAngle() As Double
        Dim i As Integer = Math.Min(_painted, Segs)
        Dim a As Double = Math.Atan2(_tan(i).Y, _tan(i).X) * 180 / Math.PI
        If _painted < Segs Then Return a
        Return a + _lean + 1.4 * Math.Sin(Now * 2 * Math.PI / 5.5)
    End Function

    ' The lower corner of the bristles, where paint gathers.
    Private Function DropOrigin(Optional atRest As Boolean = False) As PointF
        Dim a As Double = If(atRest, Math.Atan2(_tan(Segs).Y, _tan(Segs).X), BrushAngle() * Math.PI / 180)
        Dim x As Double = 16 * _k, y As Double = _strokeW * 0.485
        Return New PointF(CSng(_ctr(Segs).X + Math.Cos(a) * x - Math.Sin(a) * y),
                          CSng(_ctr(Segs).Y + Math.Sin(a) * x + Math.Cos(a) * y))
    End Function

    Private Function Gravity() As Double
        Return 1500 * _k
    End Function

    Private Function FallSec() As Double
        Return Math.Sqrt(2 * Math.Max(1, _pool.Y - _dropFrom.Y) / Gravity())
    End Function

    Private Function BrushBounds() As RectangleF
        Dim c As PointF = _ctr(Segs)
        Dim r As Single = 300 * _k
        Return New RectangleF(c.X - 80 * _k, c.Y - r, r + 80 * _k, r + 90 * _k)
    End Function

    Private Function DropBounds() As RectangleF
        Return New RectangleF(_dropFrom.X - 22 * _k, _dropFrom.Y - 22 * _k, 44 * _k, _pool.Y - _dropFrom.Y + 44 * _k)
    End Function

    Private Function PoolBounds() As RectangleF
        Return New RectangleF(_pool.X - _poolR.Width * 1.2F, _pool.Y - 74 * _k, _poolR.Width * 2.4F, 74 * _k + _poolR.Height * 1.8F)
    End Function

    ' ── The painted stroke ───────────────────────────────────────────────────
    ' Adds segments up to `upTo` to the base bitmap. Each hair of the brush
    ' leaves its own track: its colour, its own thickness, and short dry gaps
    ' toward the edges, which is what makes it read as brushed paint.
    Private Sub PaintSegments(upTo As Integer)
        upTo = Math.Max(0, Math.Min(Segs, upTo))
        If _base Is Nothing OrElse upTo <= _painted Then Return
        Using g = Graphics.FromImage(_base)
            Surface.HighQuality(g)
            Dim track As Single = _strokeW / Hairs
            For j As Integer = 0 To Hairs - 1
                Dim u As Single = CSng(-0.985 + 1.97 * j / (Hairs - 1))
                Dim tone As Double = Noise(3, j)
                Dim clr As Color = LoadAt((u + 1) / 2 + (Noise(5, j) - 0.5) * 0.07)
                clr = If(tone > 0.5, Theme.Mix(clr, Theme.White, (tone - 0.5) * 0.34),
                                     Theme.Mix(clr, Theme.N900, (0.5 - tone) * 0.36))
                ' Wet sheen, a third of the way down from the top edge.
                clr = Theme.Mix(clr, Theme.White, 0.2 * Math.Exp(-((u + 0.42) / 0.1) ^ 2))
                Dim rim As Double = Math.Max(0, (Math.Abs(u) - 0.8) / 0.2)      ' 0 inside .. 1 at the edge
                Using pen As New Pen(clr, track * CSng(1.9 - rim * 0.7 + Noise(7, j) * 0.5))
                    pen.StartCap = LineCap.Round : pen.EndCap = LineCap.Round : pen.LineJoin = LineJoin.Round
                    Dim run As New List(Of PointF)
                    For i As Integer = _painted To upTo
                        ' Dry spells, slowly varying along the track.
                        Dim dry As Double = 0.5 + 0.5 * Math.Sin(i * (0.045 + 0.05 * Noise(9, j)) + Noise(11, j) * 40)
                        If dry < rim * 0.62 Then
                            FlushRun(g, pen, run)
                        Else
                            run.Add(OnStroke(i, u))
                        End If
                    Next
                    FlushRun(g, pen, run)
                End Using
            Next
        End Using
        _painted = upTo
    End Sub

    Private Shared Sub FlushRun(g As Graphics, pen As Pen, run As List(Of PointF))
        If run.Count > 1 Then g.DrawLines(pen, run.ToArray())
        run.Clear()
    End Sub

    Private Shared Function LoadAt(v As Double) As Color
        Dim p As Double = Math.Max(0, Math.Min(1, v)) * (Load.Length - 1)
        Dim i As Integer = Math.Min(Load.Length - 2, CInt(Math.Floor(p)))
        Return Theme.Mix(Load(i), Load(i + 1), p - i)
    End Function

    ' ── Static text ──────────────────────────────────────────────────────────
    Private Const FlagsL As TextFormatFlags = TextFormatFlags.Left Or TextFormatFlags.Top Or TextFormatFlags.NoPadding Or
                                              TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine
    Private ReadOnly _headFont As Font = Theme.SemiboldBold(30)

    Private Function PadX() As Integer
        Return CInt(Math.Max(36, 56 * _k))
    End Function

    Private Sub DrawText(g As Graphics)
        Dim x As Integer = PadX(), y As Integer = CInt(44 * _k)
        Dim tile As New Rectangle(x, y, 44, 44)
        If Not BrandLogo.Draw(g, tile) Then
            Surface.Fill(g, tile, Theme.RadiusLg, PaintArt.Teal)
            PaintArt.DrawBrushGlyph(g, tile, Theme.White)
        End If
        TextRenderer.DrawText(g, _storeName, Theme.SemiboldBold(14), New Rectangle(x + 56, y, Width - x - 56 - 60, 44), Theme.White,
                              TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or TextFormatFlags.EndEllipsis Or
                              TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine)

        ' "Every color / starts here." - the word "color" is drawn live.
        Dim lineH As Integer = TextRenderer.MeasureText(g, "Eg", _headFont, Size.Empty, FlagsL).Height
        Dim subH As Integer = 44
        Dim top As Integer = Height - CInt(56 * _k) - subH - 8 - lineH * 2 + 10
        Dim every As Size = TextRenderer.MeasureText(g, "Every ", _headFont, Size.Empty, FlagsL)
        Dim word As Size = TextRenderer.MeasureText(g, "color", _headFont, Size.Empty, FlagsL)
        TextRenderer.DrawText(g, "Every ", _headFont, New Point(x, top), Theme.White, FlagsL)
        TextRenderer.DrawText(g, "starts here.", _headFont, New Point(x, top + lineH - 6), Theme.White, FlagsL)
        _wordRect = New Rectangle(x + every.Width, top, word.Width + 4, lineH)
        TextRenderer.DrawText(g, "Point of sale, inventory, and procurement in one place.", Theme.Regular(10),
                              New Rectangle(x, top + lineH * 2 + 2, CInt(Math.Min(250, _pool.X - _poolR.Width - x - 12)), subH),
                              Theme.SidebarText, TextFormatFlags.Left Or TextFormatFlags.Top Or TextFormatFlags.WordBreak Or
                              TextFormatFlags.NoPadding Or TextFormatFlags.NoPrefix)
    End Sub

    ' The right edge: the dark coat runs dry into the white column, in fine
    ' vertical hair tracks that get sparser outward, instead of a ruled line.
    Private Sub DrawEdge(g As Graphics)
        g.SmoothingMode = SmoothingMode.AntiAlias
        Dim edge = Function(y As Single) CSng(Width - EdgeW + 1.2 * Math.Sin(y * 0.008 + 1))
        Dim pts As New List(Of PointF) From {New PointF(Width + 2, -2)}
        For y As Integer = -2 To Height + 8 Step 8 : pts.Add(New PointF(edge(y), y)) : Next
        pts.Add(New PointF(Width + 2, Height + 8))
        Using br As New SolidBrush(Theme.White) : g.FillPolygon(br, pts.ToArray()) : End Using
        Const Tracks As Integer = 11
        For j As Integer = 0 To Tracks - 1
            Dim off As Single = 0.4F + j * (EdgeW - 3.0F) / Tracks
            Dim cover As Double = 0.94 - 0.84 * j / (Tracks - 1)
            Using pen As New Pen(Theme.Sidebar, 1.1F + 0.9F * Noise(27, j))
                pen.StartCap = LineCap.Round : pen.EndCap = LineCap.Round
                Dim run As New List(Of PointF)
                For y As Integer = -4 To Height + 8 Step 4
                    Dim wet As Double = 0.5 + 0.3 * Math.Sin(y * (0.011 + 0.012 * Noise(21, j)) + Noise(23, j) * 40) +
                                        0.2 * Math.Sin(y * (0.037 + 0.03 * Noise(25, j)) + j * 2.4)
                    If wet < cover Then run.Add(New PointF(edge(y) + off, y)) Else FlushRun(g, pen, run)
                Next
                FlushRun(g, pen, run)
            End Using
        Next
    End Sub

    ' ── Paint ────────────────────────────────────────────────────────────────
    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        If _base Is Nothing Then
            g.Clear(Theme.Sidebar)
            Return
        End If
        g.CompositingMode = CompositingMode.SourceCopy
        g.DrawImage(_base, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel)
        g.CompositingMode = CompositingMode.SourceOver
        Surface.HighQuality(g)

        Dim t As Double = Now
        Dim word As Color = Theme.White
        If _poolNew <> Color.Empty Then
            word = Theme.Mix(If(_poolOld = Color.Empty, Theme.White, _poolOld), _poolNew,
                             If(_timer.Enabled, (t - _landedAt) / SpreadSec, 1.0))
            ' Lifted a little so the deeper blues stay readable on the dark coat.
            word = Theme.Mix(word, Theme.White, 0.22)
        End If
        If e.ClipRectangle.IntersectsWith(_wordRect) Then
            TextRenderer.DrawText(g, "color", _headFont, _wordRect.Location, word, FlagsL)
        End If

        If _started AndAlso _painted >= Segs Then DrawDrips(g, If(_timer.Enabled, t - _dripAt, 99))
        For Each k In _ink : DrawInk(g, k, t - k.Born) : Next
        If _poolNew <> Color.Empty Then DrawPool(g, If(_timer.Enabled, t - _landedAt, 99))
        If _dropAt >= 0 AndAlso Not _dropLanded Then DrawDrop(g, t - _dropAt)
        If _started Then DrawBrush(g)
    End Sub

    ' A flat 4-inch brush, bristles on the end of the stroke, handle forward.
    Private Sub DrawBrush(g As Graphics)
        Dim i As Integer = Math.Min(_painted, Segs)
        Dim state = g.Save()
        g.TranslateTransform(_ctr(i).X, _ctr(i).Y)
        g.RotateTransform(CSng(BrushAngle()))
        g.ScaleTransform(_k, _k)
        Const HW As Single = 60                  ' half width at the paint end

        Using handle As New GraphicsPath()
            handle.AddLine(92, -47, 112, -46)
            handle.AddBezier(112, -46, 142, -44, 140, -17, 172, -15)
            handle.AddBezier(172, -15, 205, -13, 232, -21, 262, -19)
            handle.AddBezier(262, -19, 288, -17, 288, 17, 262, 19)
            handle.AddBezier(262, 19, 232, 21, 205, 13, 172, 15)
            handle.AddBezier(172, 15, 140, 17, 142, 44, 112, 46)
            handle.AddLine(112, 46, 92, 47)
            handle.CloseFigure()
            ' Soft shadow of the whole brush on the coat behind it.
            g.TranslateTransform(5, 9)
            Using br As New SolidBrush(Theme.Alpha(Theme.Black, 46))
                g.FillPath(br, handle)
                g.FillRectangle(br, 20, -54, 74, 108)
            End Using
            g.TranslateTransform(-5, -9)
            Using br As New LinearGradientBrush(New RectangleF(90, -48, 200, 96), PaintArt.WoodLight, PaintArt.WoodDark, LinearGradientMode.Vertical)
                g.FillPath(br, handle)
            End Using
            Using pen As New Pen(Theme.Alpha(Theme.White, 70), 2.4F)
                pen.StartCap = LineCap.Round : pen.EndCap = LineCap.Round
                g.DrawBezier(pen, 150, -20, 178, -7, 220, -14, 258, -12)
            End Using
            Using hole As New SolidBrush(Theme.Sidebar) : g.FillEllipse(hole, 258, -5, 10, 10) : End Using
        End Using

        ' Bristles: loaded with paint at the tip, bare hair at the ferrule.
        Const N As Integer = 30
        For j As Integer = 0 To N - 1
            Dim v As Single = CSng(-1 + 2.0 * (j + 0.5) / N)
            Dim tipX As Single = -9 + 9 * Noise(31, j)
            Dim wide As Single = HW / N * 1.25F
            Dim paint As Color = LoadAt((v + 1) / 2)
            paint = If(j Mod 2 = 0, Theme.Mix(paint, Theme.White, 0.1 * Noise(33, j)), Theme.Mix(paint, Theme.N900, 0.14 * Noise(33, j)))
            Dim hair As Color = Theme.Mix(PaintArt.Bristle, PaintArt.WoodDark, 0.1 + 0.3 * Noise(35, j))
            Using br As New LinearGradientBrush(New RectangleF(-12, -70, 78, 140), paint, hair, LinearGradientMode.Horizontal)
                br.InterpolationColors = New ColorBlend(4) With {.Colors = {paint, paint, hair, hair},
                                                                 .Positions = {0.0F, 0.48F, 0.82F, 1.0F}}
                g.FillPolygon(br, {New PointF(tipX, v * HW - wide), New PointF(64, v * 54 - wide),
                                   New PointF(64, v * 54 + wide), New PointF(tipX, v * HW + wide)})
            End Using
        Next

        ' Ferrule: a crimped metal band with two pins.
        Dim band As New RectangleF(58, -55, 37, 110)
        Using path = Surface.RoundRect(band, 3)
            Using br As New LinearGradientBrush(RectangleF.Inflate(band, 1, 1), PaintArt.MetalLight, PaintArt.MetalDark, LinearGradientMode.Vertical)
                br.InterpolationColors = New ColorBlend(4) With {
                    .Colors = {PaintArt.MetalMid, PaintArt.MetalLight, PaintArt.MetalMid, PaintArt.MetalDark},
                    .Positions = {0.0F, 0.28F, 0.6F, 1.0F}}
                g.FillPath(br, path)
            End Using
        End Using
        Using pen As New Pen(Theme.Alpha(Theme.N900, 60), 1.4F)
            g.DrawLine(pen, 66, -54, 66, 54)
            g.DrawLine(pen, 87, -54, 87, 54)
        End Using
        Using br As New SolidBrush(Theme.Alpha(Theme.N900, 90))
            g.FillEllipse(br, 74, -30, 5, 5)
            g.FillEllipse(br, 74, 25, 5, 5)
        End Using
        g.Restore(state)
    End Sub

    ' Each run starts inside the stroke and ends in a rounded, heavier bead.
    Private Sub DrawDrips(g As Graphics, age As Double)
        For i As Integer = 0 To Drips.Length - 1
            Dim d = Drips(i)
            Dim p As Double = Motion.EaseInOut(Math.Max(0, Math.Min(1.0, (age - i * 0.5) / (DripSec - 0.5))))
            If p <= 0.01 Then Continue For
            Dim a As PointF = OnStroke(CInt(d.At * Segs), 0.86F)
            Dim r As Single = d.W * _k / 2, y As Single = CSng(a.Y + (8 + d.Len * p) * _k)
            Using path As New GraphicsPath()
                path.AddLine(a.X - r * 1.5F, a.Y, a.X + r * 1.5F, a.Y)
                path.AddBezier(a.X + r * 1.5F, a.Y, a.X + r * 0.7F, a.Y + 10 * _k, a.X + r * 0.75F, y - r * 3, a.X + r, y)
                path.AddArc(a.X - r, y - r, r * 2, r * 2, 0, 180)
                path.AddBezier(a.X - r, y, a.X - r * 0.75F, y - r * 3, a.X - r * 0.7F, a.Y + 10 * _k, a.X - r * 1.5F, a.Y)
                path.CloseFigure()
                Using br As New SolidBrush(Theme.Mix(LoadAt(0.96), Theme.White, 0.06)) : g.FillPath(br, path) : End Using
            End Using
            Using br As New SolidBrush(Theme.Alpha(Theme.White, 120))
                g.FillEllipse(br, a.X - r * 0.5F, y - r * 0.7F, r * 0.5F, r * 0.9F)
            End Using
        Next
    End Sub

    ' Gathers on the bristles, stretches, lets go and falls.
    Private Sub DrawDrop(g As Graphics, age As Double)
        Dim r As Single = 10.5F * _k
        Dim clr As Color = Load(_dropN)
        If age < HangSec Then
            Dim p As Double = age / HangSec
            Dim rr As Single = CSng(r * (0.15 + 0.85 * Motion.EaseOut(p)))
            Dim sag As Single = CSng(r * 1.5 * p * p)
            FillDrop(g, New PointF(_dropFrom.X, _dropFrom.Y + sag), rr, rr + sag, clr)
        Else
            Dim f As Double = age - HangSec
            Dim y As Double = _dropFrom.Y + r * 1.5 + 0.5 * Gravity() * f * f
            If y < _pool.Y Then FillDrop(g, New PointF(_dropFrom.X, CSng(y)), r, CSng(r * (1.6 + Math.Min(1.2, f * 2.4))), clr)
        End If
    End Sub

    ' A round belly of radius r at c with a point `tail` above its centre.
    Private Shared Sub FillDrop(g As Graphics, c As PointF, r As Single, tail As Single, clr As Color)
        If r < 0.6F Then Return
        Using path As New GraphicsPath()
            path.AddArc(c.X - r, c.Y - r, r * 2, r * 2, 0, 180)
            path.AddBezier(c.X - r, c.Y, c.X - r, c.Y - tail * 0.5F, c.X - r * 0.2F, c.Y - tail * 0.7F, c.X, c.Y - tail)
            path.AddBezier(c.X, c.Y - tail, c.X + r * 0.2F, c.Y - tail * 0.7F, c.X + r, c.Y - tail * 0.5F, c.X + r, c.Y)
            path.CloseFigure()
            Using br As New SolidBrush(clr) : g.FillPath(br, path) : End Using
        End Using
        Using br As New SolidBrush(Theme.Alpha(Theme.White, 150))
            g.FillEllipse(br, c.X - r * 0.5F, c.Y - r * 0.3F, r * 0.42F, r * 0.62F)
        End Using
    End Sub

    ' The pool's outline at scale s: a flat, slightly uneven puddle.
    Private Function PoolPath(s As Double) As GraphicsPath
        Const N As Integer = 28
        Dim pts(N - 1) As PointF
        For i As Integer = 0 To N - 1
            Dim a As Double = 2 * Math.PI * i / N
            Dim f As Double = s * (1 + 0.05 * Math.Sin(2 * a + 0.6) + 0.035 * Math.Sin(3 * a + 2.1))
            pts(i) = New PointF(CSng(_pool.X + Math.Cos(a) * _poolR.Width * f), CSng(_pool.Y + Math.Sin(a) * _poolR.Height * f))
        Next
        Dim path As New GraphicsPath()
        path.AddClosedCurve(pts, 0.5F)
        Return path
    End Function

    Private Sub DrawPool(g As Graphics, age As Double)
        Dim spread As Double = Motion.EaseOut(Math.Min(1.0, age / SpreadSec))
        ' The paint has a little thickness: a deeper rim showing underneath.
        Dim deep As Color = Theme.Mix(Theme.Mix(If(_poolOld = Color.Empty, _poolNew, _poolOld), _poolNew, spread), Theme.N900, 0.3)
        Using path = PoolPath(If(_poolOld = Color.Empty, Math.Max(0.03, spread), 1)), br As New SolidBrush(deep)
            g.TranslateTransform(0, 2.0F * _k)
            g.FillPath(br, path)
            g.TranslateTransform(0, -2.0F * _k)
        End Using
        If _poolOld <> Color.Empty Then
            Using path = PoolPath(1), br As New SolidBrush(_poolOld) : g.FillPath(br, path) : End Using
        End If
        If spread > 0.02 Then
            Using path = PoolPath(spread), br As New SolidBrush(_poolNew) : g.FillPath(br, path) : End Using
        End If
        ' Ripples: two rings running out to the rim.
        For i As Integer = 0 To 1
            Dim p As Double = (age - i * 0.34) / 1.7
            If p <= 0.03 OrElse p >= 1 Then Continue For
            Dim s As Double = Motion.EaseOut(p) * If(_poolOld = Color.Empty, spread, 1.0) * 0.96
            Using path = PoolPath(s), pen As New Pen(Theme.Alpha(Theme.White, CInt(130 * (1 - p))), 1.6F * _k)
                g.DrawPath(pen, path)
            End Using
        Next
        ' Light on the wet surface.
        If spread > 0.5 OrElse _poolOld <> Color.Empty Then
            Using pen As New Pen(Theme.Alpha(Theme.White, 90), 2.2F * _k)
                pen.StartCap = LineCap.Round : pen.EndCap = LineCap.Round
                g.DrawArc(pen, _pool.X - _poolR.Width * 0.82F, _pool.Y - _poolR.Height * 0.72F,
                          _poolR.Width * 1.64F, _poolR.Height * 1.44F, 196, 38)
            End Using
        End If
        ' A few beads thrown up by the landing.
        If age < 0.62 Then
            Using br As New SolidBrush(_poolNew)
                For i As Integer = 0 To 5
                    Dim vx As Double = (Noise(41, i + _dropN) - 0.5) * 190 * _k
                    Dim vy As Double = -(150 + 150 * Noise(43, i + _dropN)) * _k
                    Dim y As Double = _pool.Y + vy * age + 0.5 * 1000 * _k * age * age
                    If y > _pool.Y + 2 Then Continue For
                    Dim r As Single = CSng(1.6 + 2.2 * Noise(45, i)) * _k
                    g.FillEllipse(br, CSng(_pool.X + vx * age) - r, CSng(y) - r, r * 2, r * 2)
                Next
            End Using
        End If
    End Sub

    ' A clicked ink drop: a bead that spreads, throws a few dots and soaks in.
    Private Sub DrawInk(g As Graphics, k As Ink, age As Double)
        If age < 0 OrElse age > InkSec Then Return
        Dim grow As Double = Motion.EaseOut(Math.Min(1.0, age / 0.45))
        Dim a As Integer = CInt(255 * Math.Min(1.0, (InkSec - age) / 1.2))
        Dim r As Single = CSng(17 * grow * _k)
        Using br As New SolidBrush(Theme.Alpha(k.Clr, a))
            g.FillEllipse(br, k.At.X - r, k.At.Y - r, r * 2, r * 2)
            For i As Integer = 0 To 7
                Dim ang As Double = (i + Noise(k.Seed, i)) * Math.PI / 4
                Dim dist As Double = (21 + 27 * Noise(k.Seed + 1, i) ^ 2) * grow * _k
                Dim rr As Single = CSng((1.2 + 4.2 * Noise(k.Seed + 2, i) ^ 2) * grow * _k)
                g.FillEllipse(br, CSng(k.At.X + Math.Cos(ang) * dist) - rr, CSng(k.At.Y + Math.Sin(ang) * dist) - rr, rr * 2, rr * 2)
            Next
        End Using
    End Sub

    ' Deterministic 0..1 noise, so the art is identical on every paint.
    Private Shared Function Noise(seed As Integer, i As Integer) As Single
        Dim v As Double = Math.Sin(seed * 12.9898 + i * 78.233) * 43758.5453
        Return CSng(v - Math.Floor(v))
    End Function
End Class
