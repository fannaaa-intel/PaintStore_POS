Imports System.Drawing
Imports System.Drawing.Drawing2D

' =============================================================================
'  PaintArt  —  the sign-in screen's paint-store artwork, drawn in code.
'
'  Left (dark) panel of the login card, below the rotating sayings:
'    · an abstract wet-paint piece: curved brush swooshes of different widths,
'      glossy paint blobs and splatter, in a many-colour palette;
'    · in front, a paint colour fan deck (seven sample strips, four shades
'      each) that fans open from the bottom-left corner.
'  The page around the card, the white form side and the idle lock carry
'  smaller, faded abstract clusters (each corner in its own palette).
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
    Public Shared ReadOnly Orange As Color = Theme.FromRgb(240, 140, 64)    ' #F08C40
    Public Shared ReadOnly Sage As Color = Theme.FromRgb(128, 178, 108)     ' #80B26C
    Public Shared ReadOnly Blue As Color = Theme.FromRgb(64, 124, 196)      ' #407CC4
    Public Shared ReadOnly Plum As Color = Theme.FromRgb(142, 92, 168)      ' #8E5CA8

    Private Shared ReadOnly Paper As Color = Theme.FromRgb(248, 245, 238)
    Private Shared ReadOnly Bristle As Color = Theme.FromRgb(222, 196, 152)
    Private Shared ReadOnly WoodLight As Color = Theme.FromRgb(196, 138, 78)
    Private Shared ReadOnly WoodDark As Color = Theme.FromRgb(132, 84, 40)
    Private Shared ReadOnly MetalLight As Color = Theme.FromRgb(232, 236, 240)
    Private Shared ReadOnly MetalMid As Color = Theme.FromRgb(176, 184, 192)
    Private Shared ReadOnly MetalDark As Color = Theme.FromRgb(118, 126, 136)

    ''' <summary>Top of the rotating sayings on the left panel.</summary>
    Public Const SayingsTop As Integer = 194

    ' ── Shapes ───────────────────────────────────────────────────────────────
    ' A curved brush stroke along a cubic Bézier, H wide.
    Private Class Swoosh
        Public P0, P1, P2, P3 As PointF
        Public H As Single
        Public Clr As Color
        Public Seed As Integer
    End Class

    ' A splatter drop (with satellite droplets).
    Private Class Dab
        Public C As PointF
        Public R As Single
        Public Clr As Color
        Public Seed As Integer
    End Class

    Private Shared Function Sw(x0 As Single, y0 As Single, x1 As Single, y1 As Single, x2 As Single, y2 As Single,
                               x3 As Single, y3 As Single, h As Single, clr As Color, seed As Integer) As Swoosh
        Return New Swoosh With {.P0 = New PointF(x0, y0), .P1 = New PointF(x1, y1), .P2 = New PointF(x2, y2),
                                .P3 = New PointF(x3, y3), .H = h, .Clr = clr, .Seed = seed}
    End Function

    Private Shared Function Db(x As Single, y As Single, r As Single, clr As Color, seed As Integer) As Dab
        Return New Dab With {.C = New PointF(x, y), .R = r, .Clr = clr, .Seed = seed}
    End Function

    ' ── Left panel: colour fan deck ──────────────────────────────────────────
    ' Pivot just past the panel's left edge, below the bottom; strips fan
    ' from FanOpen (most upright) to FanClosed.
    Private Shared ReadOnly FanPivot As New PointF(-8, 590)
    Private Shared ReadOnly FanColors() As Color = {Coral, Orange, Yellow, Sage, Teal, Blue}
    Private Const FanOpen As Single = -74.0F
    Private Const FanClosed As Single = -24.0F
    Private Const FanLen As Single = 252.0F
    Private Const FanW As Single = 36.0F
    ''' <summary>How far a hovered strip slides out along its length (px).</summary>
    Private Const FanLift As Single = 16.0F

    Public Shared ReadOnly Property FanCount As Integer
        Get
            Return FanColors.Length
        End Get
    End Property

    ''' <summary>
    ''' The area the fan animation repaints: below the sayings (which end at
    ''' 328); the fan, swayed and lifted, stays under it.
    ''' </summary>
    Public Shared Function ArtBounds(splitX As Integer) As Rectangle
        Return New Rectangle(0, 330, splitX, 190)
    End Function

    ' Strip i's angle: opening (fanP 0..1) plus a slow sway (swaySec, seconds
    ' on a running clock; each strip a little out of step, so it breathes).
    Private Shared Function FanAngle(i As Integer, fanP As Double, swaySec As Double) As Single
        Dim n As Integer = FanColors.Length
        Dim final As Single = FanOpen + i * (FanClosed - FanOpen) / (n - 1)
        Dim t As Double = Motion.EaseOut(Clamp01(fanP))
        Dim sway As Double = 1.3 * Math.Sin(swaySec * 2 * Math.PI / 5.0 + i * 0.75) * t
        Return CSng(FanClosed + (final - FanClosed) * t + sway)
    End Function

    ''' <summary>
    ''' The fan deck. fanP 0..1 opens it; swaySec drives the idle sway;
    ''' lift(i) 0..1 slides strip i out (hover).
    ''' </summary>
    Public Shared Sub DrawPanel(g As Graphics, fanP As Double, swaySec As Double, lift() As Double)
        Surface.HighQuality(g)
        If fanP <= 0 Then Return
        ' Upright strips first, so each lower strip lies over the one above it.
        For i As Integer = 0 To FanColors.Length - 1
            Dim l As Single = If(lift IsNot Nothing AndAlso i < lift.Length, CSng(lift(i)), 0F)
            DrawFanCard(g, FanPivot, FanAngle(i, fanP, swaySec), FanColors(i), l * FanLift)
        Next
    End Sub

    ''' <summary>The strip under pt (card pixels), topmost first; -1 if none.</summary>
    Public Shared Function FanHit(pt As Point, fanP As Double, swaySec As Double, lift() As Double) As Integer
        If fanP <= 0 Then Return -1
        For i As Integer = FanColors.Length - 1 To 0 Step -1
            Dim a As Double = FanAngle(i, fanP, swaySec) * Math.PI / 180
            Dim dx As Double = pt.X - FanPivot.X, dy As Double = pt.Y - FanPivot.Y
            Dim lx As Double = dx * Math.Cos(a) + dy * Math.Sin(a)
            Dim ly As Double = -dx * Math.Sin(a) + dy * Math.Cos(a)
            Dim off As Double = If(lift IsNot Nothing AndAlso i < lift.Length, lift(i), 0) * FanLift
            If lx >= off - 18 AndAlso lx <= off + FanLen AndAlso Math.Abs(ly) <= FanW / 2 Then Return i
        Next
        Return -1
    End Function

    Private Shared Sub DrawFanCard(g As Graphics, pivot As PointF, angleDeg As Single, clr As Color, slide As Single)
        Dim state = g.Save()
        g.TranslateTransform(pivot.X, pivot.Y)
        g.RotateTransform(angleDeg)
        g.TranslateTransform(slide, 0)
        Dim hw As Single = FanW / 2
        Dim body As New RectangleF(-18, -hw, FanLen + 18, FanW)

        ' Soft shadow on the strip below.
        Using sh = RoundRectF(New RectangleF(body.X, body.Y + 3, body.Width + 1, body.Height), 6)
            Using br As New SolidBrush(Theme.Alpha(Color.Black, 55))
                g.FillPath(br, sh)
            End Using
        End Using
        Using paperPath = RoundRectF(body, 6)
            Using br As New SolidBrush(Paper)
                g.FillPath(br, paperPath)
            End Using
        End Using

        ' Three shades, lightest nearest the pivot, deepest at the tip.
        Dim shades() As Color = {Theme.Mix(clr, Theme.White, 0.5), clr, Theme.Mix(clr, Theme.N900, 0.2)}
        Dim x0 As Single = FanLen * 0.45F
        Dim x1 As Single = FanLen - 5
        Dim gap As Single = 2.5F
        Dim cw As Single = (x1 - x0 - gap * (shades.Length - 1)) / shades.Length
        For k As Integer = 0 To shades.Length - 1
            Dim r As New RectangleF(x0 + k * (cw + gap), -hw + 3.5F, cw, FanW - 7)
            Using chip = RoundRectF(r, 2.5F)
                Using br As New SolidBrush(shades(k))
                    g.FillPath(br, chip)
                End Using
            End Using
        Next
        ' Printed label lines on the plain part of the strip.
        Using pen As New Pen(Theme.Alpha(Theme.N900, 40), 1.6F)
            pen.StartCap = LineCap.Round : pen.EndCap = LineCap.Round
            g.DrawLine(pen, x0 - 40, -4.0F, x0 - 12, -4.0F)
            g.DrawLine(pen, x0 - 40, 2.5F, x0 - 22, 2.5F)
        End Using
        g.Restore(state)
    End Sub

    ' ── Decorative clusters (page corners, form side, idle lock) ─────────────
    ' Laid out from a bottom-left corner at (0,0), reaching up (−y) and right.
    Private Shared ReadOnly Palettes()() As Color = {
        New Color() {Teal, Yellow, Coral, Plum},
        New Color() {Blue, Coral, Yellow, Sage},
        New Color() {Sage, Plum, Orange, Teal}}

    Private Shared ReadOnly ClusterSwooshes() As Swoosh = {
        Sw(-10, -40, 60, -150, 170, -120, 300, -172, 34, Color.Empty, 31),
        Sw(-6, -96, 70, -110, 120, -60, 236, -70, 20, Color.Empty, 33),
        Sw(18, -6, 110, -72, 214, -18, 332, -62, 15, Color.Empty, 37)}
    ' Swoosh i takes palette colour i; splats name their palette slot.
    Private Shared ReadOnly ClusterSplats() As (x As Single, y As Single, r As Single, pal As Integer) = {
        (192.0F, -128.0F, 5.0F, 3),
        (58.0F, -150.0F, 4.0F, 2),
        (300.0F, -116.0F, 3.6F, 1),
        (262.0F, -26.0F, 4.4F, 3),
        (24.0F, -128.0F, 3.0F, 1)}

    ''' <summary>
    ''' A faded abstract cluster at a corner. flipX / flipY mirror it so it
    ''' grows into the area from any corner; palette 0..2 picks its colours.
    ''' fade 0 = full colour, 1 = invisible against background.
    ''' </summary>
    Public Shared Sub DrawCluster(g As Graphics, corner As PointF, scale As Single, flipX As Boolean, flipY As Boolean,
                                  palette As Integer, background As Color, fade As Double)
        Surface.HighQuality(g)
        Dim pal = Palettes(Math.Max(0, Math.Min(Palettes.Length - 1, palette)))
        Dim state = g.Save()
        g.TranslateTransform(corner.X, corner.Y)
        g.ScaleTransform(If(flipX, -scale, scale), If(flipY, -scale, scale))
        Dim mute = Function(c As Color) Theme.Mix(c, background, fade)

        For i As Integer = 0 To ClusterSwooshes.Length - 1
            DrawSwoosh(g, ClusterSwooshes(i), mute(pal(i)), 1.0)
        Next
        For i As Integer = 0 To ClusterSplats.Length - 1
            Dim d = ClusterSplats(i)
            DrawSplat(g, Db(d.x, d.y, d.r, Color.Empty, 43 + i * 3 + palette), mute(pal(d.pal)), 1.0F)
        Next
        g.Restore(state)
    End Sub

    ''' <summary>
    ''' Faded clusters at the bottom-left and top-right of a full-screen cover
    ''' (the log-in page, the idle lock), in two different palettes.
    ''' </summary>
    Public Shared Sub DrawBackdrop(g As Graphics, area As Rectangle, background As Color, Optional fade As Double = 0.72)
        Dim k As Single = Math.Max(1.0F, area.Height / 768.0F * 1.7F)
        DrawCluster(g, New PointF(area.X - 14 * k, area.Bottom + 10 * k), k, False, False, 0, background, fade)
        DrawCluster(g, New PointF(area.Right + 14 * k, area.Y - 10 * k), k, True, True, 1, background, fade)
    End Sub

    ' ── Floating swatches (log-in page margins) ──────────────────────────────
    Private Enum Bit
        Chip
        Drop
        Ring
        Dot
    End Enum

    ' Position as a fraction of the page, size in px at 768 high, angle, colour.
    Private Shared ReadOnly Floaters() As (fx As Single, fy As Single, kind As Bit, size As Single, ang As Single, clr As Color) = {
        (0.075F, 0.15F, Bit.Chip, 26, -12, Coral),
        (0.135F, 0.25F, Bit.Dot, 6, 0, Teal),
        (0.05F, 0.37F, Bit.Ring, 18, 0, Yellow),
        (0.115F, 0.5F, Bit.Drop, 16, 0, Blue),
        (0.045F, 0.62F, Bit.Chip, 18, 20, Sage),
        (0.27F, 0.07F, Bit.Drop, 12, 0, Coral),
        (0.41F, 0.08F, Bit.Chip, 14, 30, Yellow),
        (0.58F, 0.06F, Bit.Dot, 7, 0, Plum),
        (0.905F, 0.4F, Bit.Chip, 24, 14, Teal),
        (0.955F, 0.53F, Bit.Dot, 6, 0, Coral),
        (0.875F, 0.6F, Bit.Drop, 18, 0, Yellow),
        (0.935F, 0.72F, Bit.Ring, 22, 0, Plum),
        (0.87F, 0.87F, Bit.Chip, 16, -22, Blue),
        (0.7F, 0.93F, Bit.Dot, 8, 0, Sage),
        (0.52F, 0.95F, Bit.Ring, 14, 0, Teal),
        (0.35F, 0.93F, Bit.Chip, 12, 40, Orange)}

    ''' <summary>
    ''' Small faded paint bits (swatch chips, drops, rings, dots) scattered in
    ''' the page margins; any that would touch avoid (the card) are skipped.
    ''' </summary>
    Public Shared Sub DrawFloaters(g As Graphics, area As Rectangle, avoid As Rectangle, background As Color, fade As Double)
        Surface.HighQuality(g)
        Dim k As Single = Math.Max(1.0F, area.Height / 768.0F)
        Dim keepOut As Rectangle = Rectangle.Inflate(avoid, 18, 18)
        For Each f In Floaters
            Dim sz As Single = f.size * k
            Dim cx As Single = area.X + area.Width * f.fx, cy As Single = area.Y + area.Height * f.fy
            Dim box As New Rectangle(CInt(cx - sz), CInt(cy - sz), CInt(sz * 2), CInt(sz * 2))
            If box.IntersectsWith(keepOut) Then Continue For
            Dim clr As Color = Theme.Mix(f.clr, background, fade)
            Dim state = g.Save()
            g.TranslateTransform(cx, cy)
            g.RotateTransform(f.ang)
            Select Case f.kind
                Case Bit.Chip
                    Using path = RoundRectF(New RectangleF(-sz / 2, -sz / 2, sz, sz), sz * 0.18F)
                        Using br As New SolidBrush(clr) : g.FillPath(br, path) : End Using
                    End Using
                Case Bit.Drop
                    Using path As New GraphicsPath()
                        Dim r As Single = sz * 0.42F
                        path.AddBezier(0, -sz * 0.62F, r * 0.5F, -sz * 0.2F, r, 0, r, sz * 0.1F)
                        path.AddArc(-r, sz * 0.1F - r, r * 2, r * 2, 0, 180)
                        path.AddBezier(-r, sz * 0.1F, -r, 0, -r * 0.5F, -sz * 0.2F, 0, -sz * 0.62F)
                        path.CloseFigure()
                        Using br As New SolidBrush(clr) : g.FillPath(br, path) : End Using
                    End Using
                Case Bit.Ring
                    Using pen As New Pen(clr, Math.Max(2.0F, sz * 0.14F))
                        g.DrawEllipse(pen, -sz / 2, -sz / 2, sz, sz)
                    End Using
                Case Else
                    Using br As New SolidBrush(clr) : g.FillEllipse(br, -sz / 2, -sz / 2, sz, sz) : End Using
            End Select
            g.Restore(state)
        Next
    End Sub

    ' ── Brush swoosh ─────────────────────────────────────────────────────────
    Private Shared Sub DrawSwoosh(g As Graphics, s As Swoosh, clr As Color, progress As Double)
        If progress <= 0.03 Then Return
        Const N As Integer = 44
        Dim ctr(N) As PointF, nrm(N) As PointF, tng(N) As PointF, w(N) As Single
        For i As Integer = 0 To N
            Dim t As Single = CSng(progress * i / N)
            ctr(i) = BezPt(s, t)
            tng(i) = BezTan(s, t)
            nrm(i) = New PointF(-tng(i).Y, tng(i).X)
            w(i) = HalfWidth(s, t)
        Next
        Dim at = Function(i As Integer, k As Single) New PointF(ctr(i).X + nrm(i).X * w(i) * k, ctr(i).Y + nrm(i).Y * w(i) * k)

        Dim pts As New List(Of PointF)
        Const teeth As Integer = 6
        For i As Integer = 0 To N : pts.Add(at(i, 1)) : Next
        ' Leading end: combed bristle edge, top to bottom.
        For k As Integer = 1 To 2 * teeth - 1
            Dim f As Single = 1 - 2.0F * k / (2 * teeth)
            Dim d As Single = If(k Mod 2 = 1, -s.H * (0.1F + 0.22F * Noise(s.Seed + 1, k)), s.H * 0.04F)
            Dim p = at(N, f)
            pts.Add(New PointF(p.X + tng(N).X * d, p.Y + tng(N).Y * d))
        Next
        For i As Integer = N To 0 Step -1 : pts.Add(at(i, -1)) : Next
        ' Start: blunter combed edge, bottom to top.
        For k As Integer = 1 To 2 * teeth - 1
            Dim f As Single = -1 + 2.0F * k / (2 * teeth)
            Dim d As Single = If(k Mod 2 = 1, s.H * (0.06F + 0.12F * Noise(s.Seed + 2, k)), -s.H * 0.03F)
            Dim p = at(0, f)
            pts.Add(New PointF(p.X + tng(0).X * d, p.Y + tng(0).Y * d))
        Next

        Using path As New GraphicsPath()
            path.AddPolygon(pts.ToArray())
            Using br As New SolidBrush(clr)
                g.FillPath(br, path)
            End Using
        End Using

        ' Bristle streaks along the stroke.
        Dim light As Color = Theme.Alpha(Theme.Mix(clr, Theme.White, 0.4), 90)
        Dim dark As Color = Theme.Alpha(Theme.Mix(clr, Theme.N900, 0.28), 80)
        For j As Integer = 0 To 7
            Dim k As Single = -0.82F + j * (1.64F / 7)
            Dim i0 As Integer = 1 + CInt(Noise(s.Seed + 20, j) * 6)
            Dim i1 As Integer = N - CInt(Noise(s.Seed + 30, j) * 9)
            If i1 - i0 < 2 Then Continue For
            Dim line(i1 - i0) As PointF
            For i As Integer = i0 To i1 : line(i - i0) = at(i, k) : Next
            Using pen As New Pen(If(j Mod 2 = 0, light, dark), Math.Max(0.9F, s.H / 26))
                g.DrawLines(pen, line)
            End Using
        Next
        ' Wet sheen near the top edge.
        Dim h0 As Integer = CInt(N * 0.12), h1 As Integer = CInt(N * 0.62)
        If h1 - h0 >= 2 Then
            Dim sheen(h1 - h0) As PointF
            For i As Integer = h0 To h1 : sheen(i - h0) = at(i, -0.5F) : Next
            Using pen As New Pen(Theme.Alpha(Theme.White, 46), Math.Max(1.2F, s.H * 0.16F))
                pen.StartCap = LineCap.Round : pen.EndCap = LineCap.Round
                g.DrawLines(pen, sheen)
            End Using
        End If
        ' Dry bristle tails past the leading end.
        For j As Integer = 0 To 4
            Dim k As Single = -0.72F + j * 0.36F
            Dim p = at(N, k)
            Dim ext As Single = s.H * (0.18F + 0.45F * Noise(s.Seed + 50, j))
            Using pen As New Pen(Theme.Alpha(clr, 200), Math.Max(0.8F, s.H * (0.04F + 0.04F * Noise(s.Seed + 60, j))))
                pen.StartCap = LineCap.Round : pen.EndCap = LineCap.Round
                g.DrawLine(pen, p, New PointF(p.X + tng(N).X * ext, p.Y + tng(N).Y * ext))
            End Using
        Next
    End Sub

    Private Shared Function HalfWidth(s As Swoosh, t As Single) As Single
        Dim prof As Double = 0.74 + 0.26 * Math.Sin(Math.PI * t)
        If t > 0.78 Then prof *= 1 - (t - 0.78) / 0.22 * 0.42
        prof += 0.05 * Math.Sin(t * 17 + s.Seed)
        Return CSng(s.H / 2 * prof)
    End Function

    Private Shared Function BezPt(s As Swoosh, t As Single) As PointF
        Dim u As Single = 1 - t
        Dim a As Single = u * u * u, b As Single = 3 * u * u * t, c As Single = 3 * u * t * t, d As Single = t * t * t
        Return New PointF(a * s.P0.X + b * s.P1.X + c * s.P2.X + d * s.P3.X,
                          a * s.P0.Y + b * s.P1.Y + c * s.P2.Y + d * s.P3.Y)
    End Function

    Private Shared Function BezTan(s As Swoosh, t As Single) As PointF
        Dim u As Single = 1 - t
        Dim x As Single = 3 * u * u * (s.P1.X - s.P0.X) + 6 * u * t * (s.P2.X - s.P1.X) + 3 * t * t * (s.P3.X - s.P2.X)
        Dim y As Single = 3 * u * u * (s.P1.Y - s.P0.Y) + 6 * u * t * (s.P2.Y - s.P1.Y) + 3 * t * t * (s.P3.Y - s.P2.Y)
        Dim l As Single = CSng(Math.Sqrt(x * x + y * y))
        If l < 0.0001F Then Return New PointF(1, 0)
        Return New PointF(x / l, y / l)
    End Function

    ' ── Splatter ─────────────────────────────────────────────────────────────
    Private Shared Function WobblyRing(c As PointF, r As Single, seed As Integer, n As Integer, amp As Single) As PointF()
        Dim pts(n - 1) As PointF
        For i As Integer = 0 To n - 1
            Dim a As Double = 2 * Math.PI * i / n + (Noise(seed, i) - 0.5) * 0.35
            Dim rr As Double = r * (1 - amp / 2 + amp * Noise(seed + 3, i))
            pts(i) = New PointF(CSng(c.X + Math.Cos(a) * rr), CSng(c.Y + Math.Sin(a) * rr))
        Next
        Return pts
    End Function

    Private Shared Sub DrawSplat(g As Graphics, d As Dab, clr As Color, s As Single)
        If s <= 0.02F Then Return
        Using br As New SolidBrush(clr)
            g.FillClosedCurve(br, WobblyRing(d.C, d.R * s, d.Seed, 7, 0.35F), FillMode.Winding, 0.6F)
            For i As Integer = 0 To 6
                Dim a As Double = Noise(d.Seed + 10, i) * 2 * Math.PI
                Dim dist As Double = d.R * (1.7 + Noise(d.Seed + 11, i) * 2.0) * s
                Dim rr As Single = CSng(d.R * (0.14 + 0.3 * Noise(d.Seed + 12, i)) * s)
                Dim x As Single = CSng(d.C.X + Math.Cos(a) * dist), y As Single = CSng(d.C.Y + Math.Sin(a) * dist)
                g.FillEllipse(br, x - rr, y - rr, rr * 2, rr * 2)
            Next
        End Using
    End Sub

    ' ── Flat brush (logo-tile glyph) ─────────────────────────────────────────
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
        End If

        ' Bristles, tipped in teal paint.
        Using bristles As New GraphicsPath()
            bristles.AddPolygon({New PointF(0, -5.5F), New PointF(2.5F, -7.5F), New PointF(26, -9.5F),
                                 New PointF(26, 9.5F), New PointF(2.5F, 7.5F), New PointF(0, 5.5F)})
            If isMono Then
                Using br As New SolidBrush(mono) : g.FillPath(br, bristles) : End Using
            Else
                Using br As New LinearGradientBrush(New RectangleF(0, -10, 27, 20), Teal, Bristle, LinearGradientMode.Horizontal)
                    g.FillPath(br, bristles)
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

    ' ── Helpers ──────────────────────────────────────────────────────────────
    Private Shared Function RoundRectF(r As RectangleF, radius As Single) As GraphicsPath
        Dim d As Single = radius * 2
        Dim p As New GraphicsPath()
        p.AddArc(r.X, r.Y, d, d, 180, 90)
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90)
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90)
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90)
        p.CloseFigure()
        Return p
    End Function

    Private Shared Function Clamp01(v As Double) As Double
        Return Math.Max(0.0, Math.Min(1.0, v))
    End Function

    ' Deterministic 0..1 noise, so the art looks hand-made but identical on every paint.
    Private Shared Function Noise(seed As Integer, i As Integer) As Single
        Dim v As Double = Math.Sin(seed * 12.9898 + i * 78.233) * 43758.5453
        Return CSng(v - Math.Floor(v))
    End Function
End Class
