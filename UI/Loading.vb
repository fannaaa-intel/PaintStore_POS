Imports System.ComponentModel
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

' =============================================================================
'  Loading states  —  Spinner, SkeletonLoader and BusyOverlay
'  (docs/DESIGN_SYSTEM.md §6 Loading).
' =============================================================================

''' <summary>A turning arc in Brand500, 1 s per turn. Static when motion is off.</summary>
<DesignerCategory("Code")>
Public Class Spinner
    Inherits Control

    Private _color As Color = Theme.Brand500

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.SupportsTransparentBackColor Or
                 ControlStyles.ResizeRedraw, True)
        BackColor = Theme.Clear
        Size = New Size(24, 24)
        TabStop = False
    End Sub

    Public Property ArcColor As Color
        Get
            Return _color
        End Get
        Set(value As Color)
            _color = value
            Invalidate()
        End Set
    End Property

    Protected Overrides Sub OnHandleCreated(e As EventArgs)
        MyBase.OnHandleCreated(e)
        Motion.Ticker(Me, 16)
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim d As Integer = Math.Min(Width, Height) - 4
        DrawArc(e.Graphics, New Rectangle((Width - d) \ 2, (Height - d) \ 2, d, d), _color,
                Math.Max(2.0F, d / 9.0F))
    End Sub

    ''' <summary>Draws one frame of the spinner (used by AppButton and overlays too).</summary>
    Public Shared Sub DrawArc(g As Graphics, rect As Rectangle, color As Color, thickness As Single)
        If rect.Width <= 2 Then Return
        Dim oldMode = g.SmoothingMode
        g.SmoothingMode = SmoothingMode.AntiAlias
        Using track As New Pen(Theme.Alpha(color, 50), thickness)
            g.DrawEllipse(track, rect)
        End Using
        Dim start As Single = CSng(Motion.Phase(1000) * 360.0) - 90.0F
        Using arc As New Pen(color, thickness) With {.StartCap = LineCap.Round, .EndCap = LineCap.Round}
            g.DrawArc(arc, rect, start, 100.0F)
        End Using
        g.SmoothingMode = oldMode
    End Sub
End Class

''' <summary>
''' Placeholder rows (N150 bars with an N100 shimmer, 1.2 s) shown while a
''' read-only list loads. Docks to fill its host; remove it when rows arrive.
''' </summary>
<DesignerCategory("Code")>
Public Class SkeletonLoader
    Inherits Control

    Public Property RowHeight As Integer = Theme.RowH
    Public Property Columns As Integer = 4

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw, True)
        BackColor = Theme.N0
        TabStop = False
        Dock = DockStyle.Fill
    End Sub

    Protected Overrides Sub OnHandleCreated(e As EventArgs)
        MyBase.OnHandleCreated(e)
        Motion.Ticker(Me, 33)
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.Clear(BackColor)
        Surface.HighQuality(g)
        Dim pad As Integer = Theme.S4
        Dim rows As Integer = Math.Max(1, (Height - pad) \ RowHeight)
        Dim colW As Integer = Math.Max(40, (Width - pad * 2) \ Math.Max(1, Columns))
        ' Widths vary per column/row so it reads as text, not a grid of bricks.
        Dim widths() As Double = {0.72, 0.5, 0.36, 0.6, 0.44, 0.3}
        Dim shimmerX As Double = Motion.Phase(1200) * (Width + 300) - 150
        Using bar As New SolidBrush(Theme.N150)
            For r As Integer = 0 To rows - 1
                Dim y As Integer = pad \ 2 + r * RowHeight + (RowHeight - 10) \ 2
                For c As Integer = 0 To Columns - 1
                    Dim w As Integer = CInt(colW * widths((r + c) Mod widths.Length))
                    Dim rc As New Rectangle(pad + c * colW, y, w, 10)
                    g.FillRoundedRectangle(bar, rc, 4)
                Next
                Using div As New Pen(Theme.N100)
                    g.DrawLine(div, pad, pad \ 2 + (r + 1) * RowHeight - 1, Width - pad, pad \ 2 + (r + 1) * RowHeight - 1)
                End Using
            Next
        End Using
        If Motion.Enabled Then
            ' A soft lighter band sweeping left to right.
            Dim band As New Rectangle(CInt(shimmerX) - 75, 0, 150, Height)
            Using lg As New LinearGradientBrush(band, Theme.Alpha(Theme.N0, 0), Theme.Alpha(Theme.N0, 0), 0.0F)
                Dim cb As New ColorBlend(3)
                cb.Colors = {Theme.Alpha(Theme.N0, 0), Theme.Alpha(Theme.N0, 170), Theme.Alpha(Theme.N0, 0)}
                cb.Positions = {0.0F, 0.5F, 1.0F}
                lg.InterpolationColors = cb
                g.FillRectangle(lg, band)
            End Using
        End If
    End Sub

    ''' <summary>Puts a skeleton over host; returns it so the caller can remove it.</summary>
    Public Shared Function Cover(host As Control, Optional columns As Integer = 4,
                                 Optional rowHeight As Integer = 0) As SkeletonLoader
        Dim s As New SkeletonLoader With {.Columns = columns}
        If rowHeight > 0 Then s.RowHeight = rowHeight
        host.Controls.Add(s)
        s.BringToFront()
        Return s
    End Function

    ''' <summary>Removes the skeleton and fades the real rows in.</summary>
    Public Sub Done()
        Dim host As Control = Parent
        If host IsNot Nothing Then host.Controls.Remove(Me)
        Dispose()
        If host IsNot Nothing Then Motion.Reveal(host)
    End Sub
End Class

''' <summary>
''' A scrim (20%) plus spinner over a card while a write that must stay
''' synchronous runs. The UI thread is busy during the write, so the overlay
''' is painted once before the work starts and the spinner holds still.
'''
'''     Using BusyOverlay.Show(card, "Saving…")
'''         SaveSale()
'''     End Using
''' </summary>
Public NotInheritable Class BusyOverlay
    Implements IDisposable

    Private ReadOnly _cover As BusyCover
    Private ReadOnly _host As Control
    Private ReadOnly _oldCursor As Cursor

    Private Sub New(host As Control, caption As String)
        _host = host
        _oldCursor = Cursor.Current
        _cover = New BusyCover(host, caption) With {.Bounds = New Rectangle(0, 0, host.Width, host.Height)}
        host.Controls.Add(_cover)
        _cover.BringToFront()
        _cover.Refresh()
        Cursor.Current = Cursors.WaitCursor
    End Sub

    Public Shared Function Show(host As Control, Optional caption As String = "") As BusyOverlay
        If host Is Nothing OrElse host.IsDisposed OrElse Not host.IsHandleCreated Then Return New BusyOverlay()
        Return New BusyOverlay(host, caption)
    End Function

    ' A no-op overlay for a host that is not on screen.
    Private Sub New()
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        If _cover Is Nothing Then Return
        Cursor.Current = If(_oldCursor, Cursors.Default)
        If Not _host.IsDisposed Then _host.Controls.Remove(_cover)
        _cover.Dispose()
    End Sub

    Private NotInheritable Class BusyCover
        Inherits Control
        Private ReadOnly _shot As Bitmap
        Private ReadOnly _caption As String

        Public Sub New(host As Control, caption As String)
            _caption = If(caption, "")
            SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                     ControlStyles.OptimizedDoubleBuffer Or ControlStyles.Opaque, True)
            Try
                If host.Width > 0 AndAlso host.Height > 0 Then
                    _shot = New Bitmap(host.Width, host.Height)
                    host.DrawToBitmap(_shot, New Rectangle(0, 0, host.Width, host.Height))
                End If
            Catch
                _shot = Nothing
            End Try
        End Sub

        Protected Overrides Sub OnPaint(e As PaintEventArgs)
            Dim g = e.Graphics
            If _shot IsNot Nothing Then
                g.DrawImageUnscaled(_shot, 0, 0)
            Else
                g.Clear(Theme.N0)
            End If
            Using br As New SolidBrush(Theme.Alpha(Theme.N900, 51))
                g.FillRectangle(br, ClientRectangle)
            End Using
            Surface.HighQuality(g)
            Dim cw As Integer = If(_caption = "", 64, Math.Max(140, TextRenderer.MeasureText(_caption, Theme.FontBodyStrong).Width + 72))
            Dim ch As Integer = 56
            Dim card As New Rectangle((Width - cw) \ 2, (Height - ch) \ 2, cw, ch)
            Surface.Shadow(g, card, Theme.RadiusLg, 2)
            Surface.Fill(g, card, Theme.RadiusLg, Theme.N0)
            Dim sp As New Rectangle(card.X + Theme.S5, card.Y + (ch - 22) \ 2, 22, 22)
            If _caption = "" Then sp.X = card.X + (cw - 22) \ 2
            Spinner.DrawArc(g, sp, Theme.Brand500, 2.5F)
            If _caption <> "" Then
                TextRenderer.DrawText(g, _caption, Theme.FontBodyStrong,
                    New Rectangle(sp.Right + Theme.S3, card.Y, card.Right - sp.Right - Theme.S4, ch),
                    Theme.N800, Surface.TextLeft)
            End If
        End Sub

        Protected Overrides Sub Dispose(disposing As Boolean)
            If disposing AndAlso _shot IsNot Nothing Then _shot.Dispose()
            MyBase.Dispose(disposing)
        End Sub
    End Class
End Class
