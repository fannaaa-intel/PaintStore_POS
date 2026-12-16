Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

' =============================================================================
'  Surface  —  the shared drawing recipes: rounded shapes (one radius family),
'  the layered soft shadow for Elev1-3, and the focus ring. Every UI/ control
'  draws through here so a card, a button and a modal share the same curve.
' =============================================================================
Public NotInheritable Class Surface

    Private Sub New()
    End Sub

    ''' <summary>Anti-aliased drawing with pixel-accurate edges.</summary>
    Public Shared Sub HighQuality(g As Graphics)
        g.SmoothingMode = SmoothingMode.AntiAlias
        g.PixelOffsetMode = PixelOffsetMode.HighQuality
    End Sub

    ''' <summary>
    ''' A paint colour as a round swatch: the colour, a soft highlight, a fine
    ''' edge and a light outer ring. Used wherever a product row shows a paint,
    ''' so the cashier and inventory screens match (Dec 2026). A grey square
    ''' read as a missing picture.
    ''' </summary>
    Public Shared Sub PaintSwatch(g As Graphics, bounds As Rectangle, colour As Color)
        g.SmoothingMode = SmoothingMode.AntiAlias
        Dim dot As New Rectangle(bounds.X + 2, bounds.Y + 2, bounds.Width - 5, bounds.Height - 5)
        Using br As New SolidBrush(colour) : g.FillEllipse(br, dot) : End Using
        Using br As New SolidBrush(Theme.Alpha(Theme.White, 70))
            g.FillEllipse(br, New Rectangle(dot.X + dot.Width \ 5, dot.Y + dot.Height \ 6, dot.Width \ 3, dot.Height \ 4))
        End Using
        Using pen As New Pen(Theme.Alpha(Theme.Shadow, 70), 1.0F) : g.DrawEllipse(pen, dot) : End Using
        Using pen As New Pen(Theme.N150, 1.5F)
            g.DrawEllipse(pen, New Rectangle(bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1))
        End Using
    End Sub

    ''' <summary>
    ''' A rounded rectangle path. The radius is clamped to half the shorter
    ''' side, so RadiusPill (999) gives a true pill instead of a broken path.
    ''' </summary>
    Public Shared Function RoundRect(rect As RectangleF, radius As Single) As GraphicsPath
        Dim path As New GraphicsPath()
        Dim r As Single = Math.Max(0F, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2.0F))
        If r < 0.5F Then
            path.AddRectangle(rect)
            Return path
        End If
        Dim d As Single = r * 2
        path.AddArc(rect.X, rect.Y, d, d, 180, 90)
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90)
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90)
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90)
        path.CloseFigure()
        Return path
    End Function

    Public Shared Function RoundRect(rect As Rectangle, radius As Integer) As GraphicsPath
        Return RoundRect(New RectangleF(rect.X, rect.Y, rect.Width, rect.Height), CSng(radius))
    End Function

    Public Shared Sub Fill(g As Graphics, rect As Rectangle, radius As Integer, color As Color)
        If rect.Width <= 0 OrElse rect.Height <= 0 Then Return
        Using path = RoundRect(rect, radius), br As New SolidBrush(color)
            g.FillPath(br, path)
        End Using
    End Sub

    Public Shared Sub Stroke(g As Graphics, rect As Rectangle, radius As Integer, color As Color,
                             Optional width As Single = 1.0F)
        If rect.Width <= 0 OrElse rect.Height <= 0 Then Return
        Using path = RoundRect(rect, radius), pen As New Pen(color, width)
            g.DrawPath(pen, path)
        End Using
    End Sub

    ' ── Elevation ────────────────────────────────────────────────────────────
    ' level is continuous so a card can lift smoothly: 0 = flat, 1 = Elev1,
    ' 2 = Elev2, 3 = Elev3. Values in between blend the two neighbours.
    Public Shared Function ElevationAt(level As Double) As (OffsetY As Double, Spread As Double, PeakAlpha As Double)
        Dim steps = {(0.0, 0.0, 0.0),
                     (CDbl(Theme.Elev1.OffsetY), CDbl(Theme.Elev1.Spread), CDbl(Theme.Elev1.PeakAlpha)),
                     (CDbl(Theme.Elev2.OffsetY), CDbl(Theme.Elev2.Spread), CDbl(Theme.Elev2.PeakAlpha)),
                     (CDbl(Theme.Elev3.OffsetY), CDbl(Theme.Elev3.Spread), CDbl(Theme.Elev3.PeakAlpha))}
        level = Math.Max(0.0, Math.Min(3.0, level))
        Dim lo As Integer = CInt(Math.Floor(level))
        If lo >= 3 Then Return steps(3)
        Dim t As Double = level - lo
        Dim a = steps(lo), b = steps(lo + 1)
        Return (Motion.Lerp(a.Item1, b.Item1, t), Motion.Lerp(a.Item2, b.Item2, t), Motion.Lerp(a.Item3, b.Item3, t))
    End Function

    ''' <summary>How far a shadow at this level reaches outside its card.</summary>
    Public Shared Function ShadowReach(level As Double) As Integer
        Dim e = ElevationAt(level)
        Return CInt(Math.Ceiling(e.Spread + e.OffsetY))
    End Function

    ''' <summary>
    ''' The layered soft shadow (same recipe as PanelRenderer): stacked rounded
    ''' rects with a quadratic falloff, in the green-black Theme.Shadow.
    ''' </summary>
    Public Shared Sub Shadow(g As Graphics, card As Rectangle, radius As Integer, level As Double)
        If level <= 0.01 OrElse card.Width <= 0 OrElse card.Height <= 0 Then Return
        Dim e = ElevationAt(level)
        Dim spread As Integer = Math.Max(1, CInt(Math.Round(e.Spread)))
        For i As Integer = spread To 1 Step -1
            Dim t As Double = i / CDbl(spread)
            Dim alpha As Integer = CInt(Math.Round(e.PeakAlpha * (1.0 - t) * (1.0 - t))) + 1
            Dim sr As New Rectangle(card.X - i, CInt(card.Y - i + e.OffsetY),
                                    card.Width + i * 2, card.Height + i * 2)
            Fill(g, sr, radius + i, Theme.Alpha(Theme.Shadow, alpha))
        Next
    End Sub

    ' ── Focus ring: 2 px Brand600, 2 px outside the control's shape ─────────
    Public Shared Sub FocusRing(g As Graphics, rect As Rectangle, radius As Integer)
        Dim r As Rectangle = rect
        r.Inflate(2, 2)
        Using path = RoundRect(r, radius + 2), pen As New Pen(Theme.FocusRing, 2.0F)
            g.DrawPath(pen, path)
        End Using
    End Sub

    ''' <summary>Fills the control with the colour behind it (for rounded corners).</summary>
    Public Shared Sub ClearToParent(g As Graphics, c As Control)
        Dim old = g.SmoothingMode
        g.SmoothingMode = SmoothingMode.None
        Using br As New SolidBrush(Motion.BackOf(If(c.Parent, c)))
            g.FillRectangle(br, c.ClientRectangle)
        End Using
        g.SmoothingMode = old
    End Sub

    ' ── Text helpers ─────────────────────────────────────────────────────────
    Public Const TextLeft As TextFormatFlags = TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or
        TextFormatFlags.EndEllipsis Or TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine
    Public Const TextCenter As TextFormatFlags = TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter Or
        TextFormatFlags.EndEllipsis Or TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine
    Public Const TextRight As TextFormatFlags = TextFormatFlags.Right Or TextFormatFlags.VerticalCenter Or
        TextFormatFlags.EndEllipsis Or TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine

    ''' <summary>Flags for MEASURING one line. Never measure with EndEllipsis:
    ''' with an empty proposed size it returns the width of "…" alone.</summary>
    Public Const TextMeasure As TextFormatFlags = TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine

    Public Shared Function TextWidth(s As String, f As Font) As Integer
        If String.IsNullOrEmpty(s) Then Return 0
        Return TextRenderer.MeasureText(s, f, Size.Empty, TextMeasure).Width
    End Function

    ''' <summary>Text with alpha (fades), drawn with GDI+.</summary>
    Public Shared Sub TextAlpha(g As Graphics, s As String, f As Font, rect As RectangleF, color As Color,
                                Optional align As StringAlignment = StringAlignment.Near)
        Dim old = g.TextRenderingHint
        g.TextRenderingHint = Drawing.Text.TextRenderingHint.ClearTypeGridFit
        Using br As New SolidBrush(color), sf As New StringFormat With {
                  .Alignment = align, .LineAlignment = StringAlignment.Center,
                  .Trimming = StringTrimming.EllipsisCharacter, .FormatFlags = StringFormatFlags.NoWrap}
            g.DrawString(s, f, br, rect, sf)
        End Using
        g.TextRenderingHint = old
    End Sub

End Class
