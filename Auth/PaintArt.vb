Imports System.Drawing
Imports System.Drawing.Drawing2D

' =============================================================================
'  PaintArt  —  the sign-in screen's paint-store artwork, drawn in code.
'
'  Left (dark) panel of the login card, top to bottom:
'    · a fan of five paint chips under the tagline (FanPivot)
'    · the three check-mark lines (ChecklistTop, placed by LogIn)
'    · three wide, overlapping diagonal brush strokes (teal, warm yellow,
'      coral) with bristle-streaked ends, drips under the coral one, and a
'      flat brush resting at the end of the teal stroke.
'  Plus the white brush glyph for the logo tile and the short teal stroke
'  under "Welcome back". No image files.
'
'  Coordinates are card pixels (the card is a fixed 900 × 520; the left panel
'  is 360 wide), so the art lines up with the labels LogIn places.
' =============================================================================
Public NotInheritable Class PaintArt
    Private Sub New()
    End Sub

    Public Shared ReadOnly Teal As Color = Theme.FromRgb(0, 168, 142)       ' #00A88E
    Public Shared ReadOnly Yellow As Color = Theme.FromRgb(242, 193, 78)    ' #F2C14E
    Public Shared ReadOnly Coral As Color = Theme.FromRgb(231, 111, 81)     ' #E76F51
    Private Shared ReadOnly Mint As Color = Theme.FromRgb(127, 209, 195)
    Private Shared ReadOnly Orange As Color = Theme.FromRgb(244, 162, 97)

    Private Shared ReadOnly Bristle As Color = Theme.FromRgb(222, 196, 152)
    Private Shared ReadOnly WoodLight As Color = Theme.FromRgb(196, 138, 78)
    Private Shared ReadOnly WoodDark As Color = Theme.FromRgb(132, 84, 40)
    Private Shared ReadOnly MetalLight As Color = Theme.FromRgb(232, 236, 240)
    Private Shared ReadOnly MetalMid As Color = Theme.FromRgb(176, 184, 192)
    Private Shared ReadOnly MetalDark As Color = Theme.FromRgb(118, 126, 136)

    ''' <summary>Top of the first check-mark line on the left panel.</summary>
    Public Const ChecklistTop As Integer = 262

    ''' <summary>Rivet of the chip fan; chips fan upward from here.</summary>
    Public Shared ReadOnly FanPivot As New PointF(86, 250)

    Private Structure Stroke
        Public A As PointF
        Public B As PointF
        Public H As Single
        Public Clr As Color
        Public Seed As Integer
    End Structure

    ' Painted in this order, so the yellow overlaps the teal and the coral the yellow.
    Private Shared ReadOnly Strokes() As Stroke = {
        New Stroke With {.A = New PointF(26, 420), .B = New PointF(282, 386), .H = 36, .Clr = Teal, .Seed = 3},
        New Stroke With {.A = New PointF(12, 454), .B = New PointF(326, 414), .H = 36, .Clr = Yellow, .Seed = 7},
        New Stroke With {.A = New PointF(36, 488), .B = New PointF(304, 454), .H = 34, .Clr = Coral, .Seed = 11}}

    ' Drips under the coral stroke: position along it (0..1) and full length.
    Private Shared ReadOnly Drips() As (along As Single, len As Single, w As Single) = {
        (0.3F, 18.0F, 7.0F), (0.64F, 12.0F, 6.0F)}

    ''' <summary>The area the paint-in animation repaints (strokes, drips, brush).</summary>
    Public Shared Function ArtBounds(splitX As Integer) As Rectangle
        Return New Rectangle(0, 240, splitX, 280)
    End Function

    ' ── Whole panel ──────────────────────────────────────────────────────────
    Public Shared Sub DrawPanel(g As Graphics, strokeP() As Double, dripP As Double)
        Surface.HighQuality(g)
        DrawFan(g)
        For i As Integer = 0 To Strokes.Length - 1
            DrawStroke(g, Strokes(i), strokeP(i))
        Next
        If dripP > 0 Then
            Dim c = Strokes(2)
            For Each d In Drips
                DrawDrip(g, c, d.along, CSng(d.len * dripP), d.w)
            Next
        End If
        ' The brush rides the leading edge of the teal stroke while it paints,
        ' then rests at its end.
        Dim s0 = Strokes(0)
        Dim p As Single = CSng(Math.Max(0.0, Math.Min(1.0, strokeP(0))))
        If p > 0 Then
            Dim tip As New PointF(s0.A.X + (s0.B.X - s0.A.X) * p - 2, s0.A.Y + (s0.B.Y - s0.A.Y) * p)
            DrawBrush(g, tip, -58.0F, 1.0F, Color.Empty)
        End If
    End Sub

    ''' <summary>
    ''' The three strokes, muted toward the dark background and scaled up, along
    ''' the bottom-left of a full-screen cover (the idle lock). No brush, no drips.
    ''' </summary>
    Public Shared Sub DrawBackdrop(g As Graphics, area As Rectangle, background As Color, Optional fade As Double = 0.72)
        Dim k As Single = Math.Max(1.2F, area.Height / 768.0F * 2.0F)
        DrawStrokeSet(g, New PointF(area.X - 20 * k, area.Bottom - 512 * k), k, 0, background, fade)
    End Sub

    ''' <summary>
    ''' The three strokes as decoration: moved to origin, scaled, rotated about
    ''' origin by rotateDeg, and faded toward the background they sit on
    ''' (fade 0 = full colour, 1 = invisible).
    ''' </summary>
    Public Shared Sub DrawStrokeSet(g As Graphics, origin As PointF, scale As Single, rotateDeg As Single,
                                    background As Color, fade As Double)
        Surface.HighQuality(g)
        Dim state = g.Save()
        g.TranslateTransform(origin.X, origin.Y)
        If rotateDeg <> 0 Then g.RotateTransform(rotateDeg)
        g.ScaleTransform(scale, scale)
        For Each st In Strokes
            Dim muted As Stroke = st
            muted.Clr = Theme.Mix(st.Clr, background, fade)
            DrawStroke(g, muted, 1.0)
        Next
        g.Restore(state)
    End Sub

    ' ── Brush stroke ─────────────────────────────────────────────────────────
    Private Shared Sub DrawStroke(g As Graphics, s As Stroke, progress As Double)
        If progress <= 0 Then Return
        Dim dx As Single = s.B.X - s.A.X, dy As Single = s.B.Y - s.A.Y
        Dim full As Single = CSng(Math.Sqrt(dx * dx + dy * dy))
        Dim L As Single = CSng(full * Math.Min(1.0, progress))
        If L < 4 Then Return
        Dim hh As Single = s.H / 2
        Dim taper As Single = Math.Min(14.0F, L / 3)

        Dim state = g.Save()
        g.TranslateTransform(s.A.X, s.A.Y)
        g.RotateTransform(CSng(Math.Atan2(dy, dx) * 180 / Math.PI))

        ' Outline: slightly wavy long edges, combed (bristle) ends.
        Dim pts As New List(Of PointF)
        Const teeth As Integer = 7
        ' start end, bottom to top
        For k As Integer = 2 * teeth To 0 Step -1
            Dim y As Single = -hh + 2 * hh * k / (2 * teeth)
            Dim x As Single = If(k Mod 2 = 0, taper * 0.55F * Noise(s.Seed, k), taper)
            pts.Add(New PointF(x, y))
        Next
        Dim x0 As Single = taper
        Do While x0 < L - taper
            pts.Add(New PointF(x0, -hh + 1.3F * CSng(Math.Sin(x0 * 0.08 + s.Seed)) + 0.6F * Noise(s.Seed + 5, CInt(x0))))
            x0 += 9
        Loop
        ' leading end, top to bottom
        For k As Integer = 0 To 2 * teeth
            Dim y As Single = -hh + 2 * hh * k / (2 * teeth)
            Dim x As Single = If(k Mod 2 = 0, L - taper * 0.55F * Noise(s.Seed + 1, k), L - taper)
            pts.Add(New PointF(x, y))
        Next
        x0 = L - taper
        Do While x0 > taper
            pts.Add(New PointF(x0, hh + 1.3F * CSng(Math.Sin(x0 * 0.07 + s.Seed * 2)) - 0.6F * Noise(s.Seed + 9, CInt(x0))))
            x0 -= 9
        Loop

        Using path As New GraphicsPath()
            path.AddPolygon(pts.ToArray())
            Using br As New LinearGradientBrush(New RectangleF(0, -hh - 1, Math.Max(L, 1), s.H + 2),
                                                Theme.Mix(s.Clr, Theme.White, 0.16), Theme.Mix(s.Clr, Theme.N900, 0.1),
                                                LinearGradientMode.Vertical)
                g.FillPath(br, path)
            End Using
        End Using

        ' Bristle texture: thin light and dark streaks along the stroke.
        For i As Integer = 0 To 6
            Dim y As Single = -hh + (i + 0.5F) * (s.H / 7) + (Noise(s.Seed + 20, i) - 0.5F) * 2
            Dim xs As Single = taper * 0.6F + Noise(s.Seed + 30, i) * 24
            Dim xe As Single = L - taper * 0.4F - Noise(s.Seed + 40, i) * 40
            If xe <= xs + 4 Then Continue For
            Dim c As Color = If(i Mod 2 = 0, Theme.Alpha(Theme.Mix(s.Clr, Theme.White, 0.4), 70),
                                             Theme.Alpha(Theme.Mix(s.Clr, Theme.N900, 0.22), 70))
            Using pen As New Pen(c, 1.2F)
                g.DrawLine(pen, xs, y, xe, y)
            End Using
        Next

        ' Bristle streaks trailing off both ends.
        For i As Integer = 0 To 4
            Dim y As Single = -hh + s.H * (0.12F + 0.19F * i)
            Dim w As Single = 1.4F + Noise(s.Seed + 50, i) * 1.6F
            Using pen As New Pen(Theme.Alpha(s.Clr, 190), w)
                pen.StartCap = LineCap.Round : pen.EndCap = LineCap.Round
                Dim ext As Single = 4 + Noise(s.Seed + 60, i) * 14
                g.DrawLine(pen, L - taper, y, L + ext, y + (Noise(s.Seed + 70, i) - 0.5F) * 2)
                Dim ext0 As Single = 3 + Noise(s.Seed + 80, i) * 10
                g.DrawLine(pen, taper, y, -ext0, y + (Noise(s.Seed + 90, i) - 0.5F) * 2)
            End Using
        Next

        g.Restore(state)
    End Sub

    ' A drip hanging straight down (gravity, not the stroke angle) from the
    ' stroke's lower edge.
    Private Shared Sub DrawDrip(g As Graphics, s As Stroke, along As Single, len As Single, w As Single)
        If len < 1 Then Return
        Dim px As Single = s.A.X + (s.B.X - s.A.X) * along
        Dim py As Single = s.A.Y + (s.B.Y - s.A.Y) * along + s.H / 2 - 6
        Dim hw As Single = w / 2
        Dim bulb As Single = w + 3.5F
        Dim neck As Single = Math.Min(7.0F, len)
        Using path As New GraphicsPath()
            ' Flares out of the stroke, runs down, ends in a round bead.
            path.AddBezier(px - hw - 6, py, px - hw - 1, py + 1, px - hw, py + neck * 0.5F, px - hw, py + neck)
            path.AddLine(px - hw, py + neck, px - hw + 0.4F, py + len)
            path.AddArc(px - bulb / 2, py + len - bulb / 2, bulb, bulb, 180, -180)
            path.AddLine(px + hw - 0.4F, py + len, px + hw, py + neck)
            path.AddBezier(px + hw, py + neck, px + hw, py + neck * 0.5F, px + hw + 1, py + 1, px + hw + 6, py)
            path.CloseFigure()
            Using br As New SolidBrush(Theme.Mix(s.Clr, Theme.N900, 0.08))
                g.FillPath(br, path)
            End Using
        End Using
        Using hi As New SolidBrush(Theme.Alpha(Theme.White, 120))
            g.FillEllipse(hi, px - bulb / 4 - 0.5F, py + len - 1.5F, 2.8F, 2.8F)
        End Using
    End Sub

    ' ── Flat brush ───────────────────────────────────────────────────────────
    ' Drawn along +x from the bristle tip (0,0) to the end of the handle
    ' (112,0), then rotated by angleDeg about the tip. mono <> Empty draws a
    ' single-colour glyph (logo tile).
    Private Shared Sub DrawBrush(g As Graphics, tip As PointF, angleDeg As Single, scale As Single, mono As Color)
        Dim state = g.Save()
        g.TranslateTransform(tip.X, tip.Y)
        g.RotateTransform(angleDeg)
        g.ScaleTransform(scale, scale)
        Dim isMono As Boolean = mono <> Color.Empty

        ' Handle: wooden paddle with a rounded end and a hanging hole.
        Using handle As New GraphicsPath()
            handle.AddLine(46.0F, -7.5F, 86.0F, -5.0F)
            handle.AddLine(86.0F, -5.0F, 98.0F, -7.0F)
            handle.AddLine(98.0F, -7.0F, 110.0F, -7.0F)
            handle.AddArc(103.0F, -7.0F, 14.0F, 14.0F, 270, 180)
            handle.AddLine(110.0F, 7.0F, 98.0F, 7.0F)
            handle.AddLine(98.0F, 7.0F, 86.0F, 5.0F)
            handle.AddLine(86.0F, 5.0F, 46.0F, 7.5F)
            handle.CloseFigure()
            If isMono Then
                Using br As New SolidBrush(mono) : g.FillPath(br, handle) : End Using
            Else
                Using br As New LinearGradientBrush(New RectangleF(46, -8, 72, 16), WoodLight, WoodDark, LinearGradientMode.Vertical)
                    g.FillPath(br, handle)
                End Using
                Using hole As New SolidBrush(Theme.Sidebar)
                    g.FillEllipse(hole, 106.0F, -2.2F, 4.4F, 4.4F)
                End Using
            End If
        End Using

        ' Ferrule: crimped metal band.
        Dim ferrule As New RectangleF(26, -10, 21, 20)
        If isMono Then
            Using br As New SolidBrush(Theme.Alpha(mono, 200)) : g.FillRectangle(br, ferrule) : End Using
        Else
            Using br As New LinearGradientBrush(ferrule, MetalLight, MetalDark, LinearGradientMode.Vertical)
                Dim blend As New ColorBlend(3)
                blend.Colors = {MetalMid, MetalLight, MetalDark}
                blend.Positions = {0.0F, 0.35F, 1.0F}
                br.InterpolationColors = blend
                g.FillRectangle(br, ferrule)
            End Using
            Using pen As New Pen(Theme.Alpha(MetalDark, 200), 1.0F)
                g.DrawLine(pen, 31.0F, -10.0F, 31.0F, 10.0F)
                g.DrawLine(pen, 34.0F, -10.0F, 34.0F, 10.0F)
            End Using
        End If

        ' Bristles, tipped in teal paint.
        Using bristles As New GraphicsPath()
            bristles.AddPolygon({New PointF(0, -5.5F), New PointF(2.5F, -7.5F), New PointF(26, -9.5F),
                                 New PointF(26, 9.5F), New PointF(2.5F, 7.5F), New PointF(0, 5.5F)})
            If isMono Then
                Using br As New SolidBrush(mono) : g.FillPath(br, bristles) : End Using
            Else
                Using br As New LinearGradientBrush(New RectangleF(0, -10, 27, 20), Teal, Bristle, LinearGradientMode.Horizontal)
                    Dim b As New Blend(4)
                    b.Factors = {0.0F, 0.0F, 1.0F, 1.0F}
                    b.Positions = {0.0F, 0.38F, 0.62F, 1.0F}
                    br.Blend = b
                    g.FillPath(br, bristles)
                End Using
                Using pen As New Pen(Theme.Alpha(WoodDark, 70), 0.8F)
                    For i As Integer = -3 To 3
                        g.DrawLine(pen, 10.0F, i * 2.3F, 25.0F, i * 2.6F)
                    Next
                End Using
            End If
        End Using
        g.Restore(state)
    End Sub

    ''' <summary>White brush glyph centred in the logo tile.</summary>
    Public Shared Sub DrawBrushGlyph(g As Graphics, tile As Rectangle, clr As Color)
        Dim scale As Single = tile.Width / 150.0F
        ' The brush's centre lies 59 units along its axis from the tip.
        Dim ang As Single = -45.0F
        Dim half As Single = 59 * scale
        Dim cx As Single = tile.X + tile.Width / 2.0F, cy As Single = tile.Y + tile.Height / 2.0F
        Dim rad As Double = ang * Math.PI / 180
        Dim tip As New PointF(CSng(cx - Math.Cos(rad) * half), CSng(cy - Math.Sin(rad) * half))
        DrawBrush(g, tip, ang, scale, clr)
        ' A dab of paint where the tip touches.
        Using br As New SolidBrush(Theme.Alpha(clr, 170))
            g.FillEllipse(br, tip.X - 5.5F, tip.Y - 0.5F, 7.0F, 4.0F)
        End Using
    End Sub

    ' ── Paint-chip fan ───────────────────────────────────────────────────────
    Private Shared Sub DrawFan(g As Graphics)
        Dim colors() As Color = {Teal, Mint, Yellow, Orange, Coral}
        Const chipW As Integer = 18, chipH As Integer = 60
        For i As Integer = 0 To colors.Length - 1
            Dim state = g.Save()
            g.TranslateTransform(FanPivot.X, FanPivot.Y)
            g.RotateTransform(-36 + i * 18)
            Dim chip As New Rectangle(-chipW \ 2, -chipH, chipW, chipH + 6)
            Surface.Fill(g, chip, Theme.RadiusXs, colors(i))
            ' Paler band at the top of each chip, as on a real fan deck.
            Using br As New SolidBrush(Theme.Alpha(Theme.White, 60))
                g.FillRectangle(br, chip.X + 2, chip.Y + 3, chip.Width - 4, 7)
            End Using
            Surface.Stroke(g, chip, Theme.RadiusXs, Theme.Alpha(Theme.N900, 70))
            g.Restore(state)
        Next
        ' Rivet.
        Using br As New SolidBrush(Theme.N200)
            g.FillEllipse(br, FanPivot.X - 3.5F, FanPivot.Y - 3.5F, 7.0F, 7.0F)
        End Using
        Using br As New SolidBrush(Theme.N500)
            g.FillEllipse(br, FanPivot.X - 1.5F, FanPivot.Y - 1.5F, 3.0F, 3.0F)
        End Using
    End Sub

    ' ── "Welcome back" underline ─────────────────────────────────────────────
    Public Shared Sub DrawUnderline(g As Graphics, start As PointF, length As Single)
        Dim h As Single = 5.0F
        Using path As New GraphicsPath()
            path.AddBezier(start.X, start.Y + h * 0.7F, start.X + length * 0.3F, start.Y - 0.5F,
                           start.X + length * 0.7F, start.Y + 0.2F, start.X + length, start.Y + 0.8F)
            path.AddBezier(start.X + length, start.Y + 0.8F, start.X + length * 0.98F, start.Y + h * 0.6F,
                           start.X + length * 0.6F, start.Y + h + 0.4F, start.X, start.Y + h * 0.7F)
            path.CloseFigure()
            Using br As New SolidBrush(Teal)
                g.FillPath(br, path)
            End Using
        End Using
        Using pen As New Pen(Theme.Alpha(Teal, 150), 1.2F)
            pen.StartCap = LineCap.Round : pen.EndCap = LineCap.Round
            g.DrawLine(pen, start.X + length - 4, start.Y + 2.2F, start.X + length + 5, start.Y + 1.8F)
            g.DrawLine(pen, start.X + length - 8, start.Y + 3.6F, start.X + length + 2, start.Y + 3.8F)
        End Using
    End Sub

    ' Deterministic 0..1 noise, so the strokes look hand-made but identical on every paint.
    Private Shared Function Noise(seed As Integer, i As Integer) As Single
        Dim v As Double = Math.Sin(seed * 12.9898 + i * 78.233) * 43758.5453
        Return CSng(v - Math.Floor(v))
    End Function
End Class
