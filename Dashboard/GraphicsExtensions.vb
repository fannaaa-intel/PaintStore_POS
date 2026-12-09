Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Runtime.CompilerServices

Module GraphicsExtensions

    <Extension>
    Public Sub FillRoundedRectangle(g As Graphics, brush As Brush, rect As Rectangle, radius As Integer)
        Using path As GraphicsPath = RoundedRect(rect, radius)
            g.FillPath(brush, path)
        End Using
    End Sub

    <Extension>
    Public Sub DrawRoundedRectangle(g As Graphics, pen As Pen, rect As Rectangle, radius As Integer)
        Using path As GraphicsPath = RoundedRect(rect, radius)
            g.DrawPath(pen, path)
        End Using
    End Sub

    ' Paints the square background behind a rounded button/card. With
    ' anti-aliasing on, a rectangle that starts at (0,0) covers only half of
    ' the first pixel row and column, so the control's own BackColor bled
    ' through as a faint line along the top and left edges of every rounded
    ' button (Settings tabs, PDF/Print, Change Password...). Filling with
    ' anti-aliasing off covers every pixel; the rounded shape drawn on top
    ' keeps its smooth edges.
    <Extension>
    Public Sub FillBackground(g As Graphics, brush As Brush, rect As Rectangle)
        Dim old As SmoothingMode = g.SmoothingMode
        g.SmoothingMode = SmoothingMode.None
        g.FillRectangle(brush, rect)
        g.SmoothingMode = old
    End Sub

    Private Function RoundedRect(rect As Rectangle, radius As Integer) As GraphicsPath
        ' Clamped to half the shorter side: Theme.RadiusPill (999) gives a
        ' true pill, and a radius larger than a small rect no longer breaks
        ' the path into a bow-tie.
        radius = Math.Max(0, Math.Min(radius, Math.Min(rect.Width, rect.Height) \ 2))
        Dim path As New GraphicsPath()
        If radius = 0 Then
            path.AddRectangle(rect)
            Return path
        End If
        Dim d As Integer = radius * 2

        path.AddArc(rect.X, rect.Y, d, d, 180, 90)
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90)
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90)
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90)

        path.CloseFigure()
        Return path
    End Function

End Module