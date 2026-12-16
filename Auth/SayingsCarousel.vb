Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

' =============================================================================
'  SayingsCarousel  -  the rotating "sayings" on the sign-in screen's dark
'  panel (Dec 2026; replaced the static three-line checklist).
'
'  Like a web hero carousel: a coloured quote mark, a general saying (no
'  role or category - owner, Dec 2026), and a row of progress pills. Every few seconds the saying slides up
'  and fades into the next while the active pill fills. Hover pauses it;
'  clicking a pill jumps to that saying.
'
'  Its background is TRANSPARENT: the card behind it paints first. It used
'  to clear itself to the panel colour, and its rectangle reaches over the
'  top of the paintbrush handle, which cut a notch out of the handle. The
'  card's art is a cached bitmap, so letting it show through stays cheap.
'  With motion off (Windows "show animations" off) it still rotates, with
'  plain cuts and no fill.
' =============================================================================
Public Class SayingsCarousel
    Inherits Control

    Private Structure Saying
        Public Text As String
        Public Accent As Color
    End Structure

    ' General sayings for everyone who signs in - no role, no category.
    Private Shared ReadOnly Items() As Saying = {
        New Saying With {.Text = "Every colour tells a story. Help each customer find theirs.", .Accent = PaintArt.Teal},
        New Saying With {.Text = "Measure twice, mix once - a perfect match starts with care.", .Accent = PaintArt.Yellow},
        New Saying With {.Text = "Small details make the finest finish.", .Accent = PaintArt.Coral},
        New Saying With {.Text = "Good service is the best coat of paint a store can have.", .Accent = PaintArt.Teal},
        New Saying With {.Text = "Together we turn blank walls into something beautiful.", .Accent = PaintArt.Yellow}}

    Private Const HOLD_MS As Integer = 6000
    Private Const SWAP_MS As Integer = 520

    Private _index As Integer
    Private _prev As Integer = -1
    Private _swap As Double = 1.0              ' 0..1 while sliding to _index
    Private _shownAt As DateTime = DateTime.Now
    Private _paused As Boolean
    Private _pausedFor As TimeSpan
    Private ReadOnly _clock As New Timer With {.Interval = 40}

    Private ReadOnly _quoteFont As Font = Theme.Bold(30.0F)
    Private ReadOnly _textFont As Font = Theme.Semibold(13.0F)

    Public Sub New()
        SetStyle(ControlStyles.AllPaintingInWmPaint Or ControlStyles.OptimizedDoubleBuffer Or
                 ControlStyles.UserPaint Or ControlStyles.ResizeRedraw, True)
        SetStyle(ControlStyles.Selectable, False)
        SetStyle(ControlStyles.SupportsTransparentBackColor, True)
        TabStop = False
        BackColor = Color.Transparent
        Cursor = Cursors.Default
        _index = (DateTime.Now.DayOfYear) Mod Items.Length   ' a different opener each day
        AddHandler _clock.Tick, AddressOf OnClock
        _clock.Start()
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then
            _clock.Stop()
            _clock.Dispose()
        End If
        MyBase.Dispose(disposing)
    End Sub

    ' Fraction of the hold time used (fills the active pill).
    Private ReadOnly Property Progress As Double
        Get
            Dim held As TimeSpan = If(_paused, _pausedFor, DateTime.Now - _shownAt)
            Return Math.Max(0.0, Math.Min(1.0, held.TotalMilliseconds / HOLD_MS))
        End Get
    End Property

    Private Sub OnClock(sender As Object, e As EventArgs)
        If IsDisposed OrElse Not Visible Then Return
        If Not _paused AndAlso (DateTime.Now - _shownAt).TotalMilliseconds >= HOLD_MS Then
            GoTo_((_index + 1) Mod Items.Length)
            Return
        End If
        ' Only the pills move between swaps: repaint just that strip.
        If Motion.Enabled AndAlso Not _paused Then Invalidate(PillsRect())
    End Sub

    Private Sub GoTo_(i As Integer)
        If i = _index Then Return
        _prev = _index
        _index = i
        _shownAt = DateTime.Now
        _pausedFor = TimeSpan.Zero
        If Not Motion.Enabled Then
            _swap = 1.0
            Invalidate()
            Return
        End If
        _swap = 0.0
        Motion.Run(SWAP_MS,
            Sub(t)
                _swap = t
                If Not IsDisposed Then Invalidate()
            End Sub, owner:=Me, key:="swap")
    End Sub

    ' ── Hover pauses; a pill click jumps ─────────────────────────────────────
    Protected Overrides Sub OnMouseEnter(e As EventArgs)
        MyBase.OnMouseEnter(e)
        _pausedFor = DateTime.Now - _shownAt
        _paused = True
    End Sub

    Protected Overrides Sub OnMouseLeave(e As EventArgs)
        MyBase.OnMouseLeave(e)
        _paused = False
        _shownAt = DateTime.Now - _pausedFor
        Cursor = Cursors.Default
    End Sub

    Protected Overrides Sub OnMouseMove(e As MouseEventArgs)
        MyBase.OnMouseMove(e)
        Cursor = If(PillAt(e.Location) >= 0, Cursors.Hand, Cursors.Default)
    End Sub

    Protected Overrides Sub OnMouseClick(e As MouseEventArgs)
        MyBase.OnMouseClick(e)
        Dim i As Integer = PillAt(e.Location)
        If i >= 0 Then
            GoTo_(i)
            _pausedFor = TimeSpan.Zero
        End If
    End Sub

    ' ── Layout ───────────────────────────────────────────────────────────────
    Private Const PILL_H As Integer = 4
    Private Const PILL_W As Integer = 22
    Private Const PILL_ON_W As Integer = 44
    Private Const PILL_GAP As Integer = 6

    Private Function PillsRect() As Rectangle
        Return New Rectangle(0, Height - PILL_H - 6, Width, PILL_H + 6)
    End Function

    Private Function PillBounds(i As Integer) As Rectangle
        Dim x As Integer = 0
        For k As Integer = 0 To i - 1
            x += If(k = _index, PILL_ON_W, PILL_W) + PILL_GAP
        Next
        Return New Rectangle(x, Height - PILL_H - 3, If(i = _index, PILL_ON_W, PILL_W), PILL_H)
    End Function

    Private Function PillAt(p As Point) As Integer
        For i As Integer = 0 To Items.Length - 1
            Dim r = PillBounds(i)
            r.Inflate(2, 7)
            If r.Contains(p) Then Return i
        Next
        Return -1
    End Function

    ' ── Paint ────────────────────────────────────────────────────────────────
    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        ' No Clear: the card (and the brush art) shows through.
        g.SmoothingMode = SmoothingMode.AntiAlias

        ' Out, then in: the old saying lifts and fades over the first half,
        ' the new one rises into place over the second (never both at once).
        Const SLIDE As Integer = 14
        If _prev >= 0 AndAlso _swap < 0.5 Then
            Dim t As Double = Motion.EaseInOut(_swap * 2)
            DrawSaying(g, Items(_prev), CInt(-SLIDE * t), 1.0 - t)
        Else
            Dim t As Double = If(_prev >= 0 AndAlso _swap < 1.0, Motion.EaseOut((_swap - 0.5) * 2), 1.0)
            DrawSaying(g, Items(_index), CInt(SLIDE * (1.0 - t)), t)
        End If

        ' Progress pills.
        For i As Integer = 0 To Items.Length - 1
            Dim r = PillBounds(i)
            Using br As New SolidBrush(Theme.Alpha(Theme.White, If(i = _index, 46, 34)))
                g.FillRoundedRectangle(br, r, PILL_H \ 2)
            End Using
            If i = _index Then
                Dim fw As Integer = If(Motion.Enabled, CInt(r.Width * Progress), r.Width)
                If fw >= PILL_H Then
                    Using br As New SolidBrush(Items(i).Accent)
                        g.FillRoundedRectangle(br, New Rectangle(r.X, r.Y, fw, r.Height), PILL_H \ 2)
                    End Using
                End If
            End If
        Next
    End Sub

    ' One saying at a vertical offset, faded towards the background by alpha:
    ' a large quote mark in the accent colour, then the saying.
    Private Sub DrawSaying(g As Graphics, s As Saying, dy As Integer, alpha As Double)
        If alpha <= 0.01 Then Return
        Dim a As Double = Math.Max(0.0, Math.Min(1.0, alpha))
        Dim y As Integer = dy
        TextRenderer.DrawText(g, ChrW(&H201C), _quoteFont, New Point(-3, y - 6), Blend(s.Accent, a),
                              TextFormatFlags.NoPrefix Or TextFormatFlags.NoPadding)
        y += 34
        Dim flags As TextFormatFlags = TextFormatFlags.WordBreak Or TextFormatFlags.NoPrefix Or
                                       TextFormatFlags.NoPadding Or TextFormatFlags.EndEllipsis
        TextRenderer.DrawText(g, s.Text, _textFont, New Rectangle(0, y, Width, 66), Blend(Theme.White, a), flags)
    End Sub

    ' Colour faded towards the panel colour (text cannot take alpha cleanly).
    Private Function Blend(c As Color, a As Double) As Color
        Dim b = Theme.Sidebar       ' the panel colour behind the text
        Dim mix = Function(x As Integer, y As Integer) Math.Max(0, Math.Min(255, CInt(x + (y - x) * a)))
        Return Color.FromArgb(mix(b.R, c.R), mix(b.G, c.G), mix(b.B, c.B))
    End Function

End Class
