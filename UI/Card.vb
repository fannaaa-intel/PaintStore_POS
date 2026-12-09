Imports System.ComponentModel
Imports System.Drawing
Imports System.Windows.Forms

' =============================================================================
'  Card  —  N0 fill, RadiusLg, Elev1 shadow, N200 hairline. A clickable card
'  lifts to Elev2 on hover (Motion.Base) and settles back on leave.
'
'  The shadow is painted inside the control's bounds, so the card shape is
'  inset by Card.Inset on each side; Padding already includes it, so docked
'  children land inside the white shape.
' =============================================================================
<DesignerCategory("Code")>
Public Class Card
    Inherits Panel

    Private _radius As Integer = Theme.RadiusLg
    Private _clickable As Boolean
    Private _selected As Boolean
    Private _lift As Double            ' 0 = rest, 1 = hovered (animated)
    Private _title As String = ""
    Private _subtitle As String = ""
    Private _hoverWatch As Timer

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw, True)
        DoubleBuffered = True
        BackColor = Theme.PageBg
        ApplyPadding()
    End Sub

    ''' <summary>Space kept round the shape for the shadow (Elev2 reach).</summary>
    Public Shared ReadOnly Property Inset As Integer
        Get
            Return Theme.Elev1.Spread + 2
        End Get
    End Property

    Public ReadOnly Property Shape As Rectangle
        Get
            Dim r As New Rectangle(Inset, Inset - 2, Width - Inset * 2 - 1, Height - Inset * 2 - 1)
            ' Lifted: the card rises 1 px while its shadow grows.
            r.Offset(0, -CInt(Math.Round(_lift)))
            Return r
        End Get
    End Property

    ''' <summary>Height of the painted title strip (0 when no title).</summary>
    Public ReadOnly Property HeaderHeight As Integer
        Get
            If _title = "" Then Return 0
            Return If(_subtitle = "", Theme.Dense(48, 42), Theme.Dense(60, 52))
        End Get
    End Property

    Public Property Title As String
        Get
            Return _title
        End Get
        Set(value As String)
            _title = If(value, "")
            ApplyPadding()
            Invalidate()
        End Set
    End Property

    Public Property Subtitle As String
        Get
            Return _subtitle
        End Get
        Set(value As String)
            _subtitle = If(value, "")
            ApplyPadding()
            Invalidate()
        End Set
    End Property

    <DefaultValue(Theme.RadiusLg)>
    Public Property Radius As Integer
        Get
            Return _radius
        End Get
        Set(value As Integer)
            _radius = value
            Invalidate()
        End Set
    End Property

    ''' <summary>Hand cursor and a hover lift (Elev1 -> Elev2).</summary>
    <DefaultValue(False)>
    Public Property Clickable As Boolean
        Get
            Return _clickable
        End Get
        Set(value As Boolean)
            _clickable = value
            Cursor = If(value, Cursors.Hand, Cursors.Default)
        End Set
    End Property

    ''' <summary>Selected state for cards that act as filters (Brand600 outline).</summary>
    <DefaultValue(False)>
    Public Property Selected As Boolean
        Get
            Return _selected
        End Get
        Set(value As Boolean)
            _selected = value
            Invalidate()
        End Set
    End Property

    Private Sub ApplyPadding()
        Dim p As Integer = Theme.CardPad
        Padding = New Padding(Inset + p, Inset - 2 + HeaderHeight + If(HeaderHeight > 0, 0, p), Inset + p, Inset + p)
    End Sub

    ' ── Hover lift ───────────────────────────────────────────────────────────
    ' MouseLeave also fires when the pointer moves onto a child label, so the
    ' card checks where the pointer really is instead.
    Protected Overrides Sub OnMouseEnter(e As EventArgs)
        MyBase.OnMouseEnter(e)
        If _clickable Then SetHover(True)
    End Sub

    Protected Overrides Sub OnControlAdded(e As ControlEventArgs)
        MyBase.OnControlAdded(e)
        HookChild(e.Control)
    End Sub

    Private Sub HookChild(c As Control)
        AddHandler c.MouseEnter, Sub() If _clickable Then SetHover(True)
        If _clickable AndAlso c.Cursor = Cursors.Default Then c.Cursor = Cursors.Hand
        ' Clicking anywhere on a clickable card clicks the card.
        AddHandler c.Click, Sub(s, ev) If _clickable Then OnClick(ev)
        For Each child As Control In c.Controls
            HookChild(child)
        Next
    End Sub

    Private Sub SetHover(on_ As Boolean)
        If on_ Then
            If _hoverWatch Is Nothing Then
                _hoverWatch = New Timer With {.Interval = 60}
                AddHandler _hoverWatch.Tick, Sub()
                                                 If IsDisposed Then Return
                                                 Dim inside = ClientRectangle.Contains(PointToClient(Cursor.Position))
                                                 If Not inside Then SetHover(False)
                                             End Sub
            End If
            _hoverWatch.Start()
            AnimateLift(1.0)
        Else
            If _hoverWatch IsNot Nothing Then _hoverWatch.Stop()
            AnimateLift(0.0)
        End If
    End Sub

    Private Sub AnimateLift(target As Double)
        If Math.Abs(_lift - target) < 0.001 Then Return
        Dim from As Double = _lift
        Motion.Run(Motion.Base, Sub(t)
                                    _lift = Motion.Lerp(from, target, t)
                                    Invalidate(False)
                                End Sub, owner:=Me, key:="lift")
    End Sub

    ' ── Paint ────────────────────────────────────────────────────────────────
    Protected Overrides Sub OnPaintBackground(e As PaintEventArgs)
        Using br As New SolidBrush(Motion.BackOf(If(Parent, CType(Me, Control))))
            e.Graphics.FillRectangle(br, ClientRectangle)
        End Using
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        Surface.HighQuality(g)
        Dim s As Rectangle = Shape
        If s.Width <= 0 OrElse s.Height <= 0 Then Return
        Surface.Shadow(g, s, _radius, 1.0 + _lift)
        Surface.Fill(g, s, _radius, Theme.N0)
        If _selected Then
            Surface.Stroke(g, s, _radius, Theme.Brand600, 2.0F)
        Else
            Surface.Stroke(g, s, _radius, Theme.Mix(Theme.N200, Theme.N300, _lift))
        End If

        If _title <> "" Then
            Dim pad As Integer = Theme.CardPad
            Dim top As Integer = s.Y + Theme.Dense(14, 12)
            TextRenderer.DrawText(g, _title, Theme.FontH2,
                New Rectangle(s.X + pad, top, s.Width - pad * 2, 22), Theme.N900, Surface.TextLeft)
            If _subtitle <> "" Then
                TextRenderer.DrawText(g, _subtitle, Theme.FontSmall,
                    New Rectangle(s.X + pad, top + 22, s.Width - pad * 2, 18), Theme.N500, Surface.TextLeft)
            End If
        End If
        MyBase.OnPaint(e)
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing AndAlso _hoverWatch IsNot Nothing Then _hoverWatch.Dispose()
        MyBase.Dispose(disposing)
    End Sub
End Class

' =============================================================================
'  KpiCard  —  icon chip, caption, big figure, trend or footnote.
'  The figure counts up from 0 the first time the card is shown, and the
'  trend arrow fades in after it. Later value changes count from the old
'  figure. Fully painted (no child labels), so the count-up is one repaint.
' =============================================================================
<DesignerCategory("Code")>
Public Class KpiCard
    Inherits Card

    Private _caption As String = ""
    Private _value As Decimal
    Private _shown As Decimal
    Private _formatter As Func(Of Decimal, String) = Function(v) v.ToString("N0")
    Private _glyph As String = ""
    Private _tone As Tone = Tone.Brand
    Private _trend As Double?
    Private _footnote As String = ""
    Private _trendAlpha As Double = 1.0
    Private _started As Boolean
    Private _displayText As String

    Public Sub New()
        Height = Theme.KpiH + Inset * 2
    End Sub

    ''' <summary>
    ''' Text shown instead of the formatted Value (Nothing = use Value). For
    ''' figures that are not a plain number, such as "3 of 5".
    ''' </summary>
    Public Property DisplayText As String
        Get
            Return _displayText
        End Get
        Set(value As String)
            _displayText = value
            Invalidate()
        End Set
    End Property

    Public Property Caption As String
        Get
            Return _caption
        End Get
        Set(value As String)
            _caption = If(value, "")
            Invalidate()
        End Set
    End Property

    Public Property Formatter As Func(Of Decimal, String)
        Get
            Return _formatter
        End Get
        Set(value As Func(Of Decimal, String))
            _formatter = If(value, Function(v) v.ToString("N0"))
            Invalidate()
        End Set
    End Property

    Public Property Glyph As String
        Get
            Return _glyph
        End Get
        Set(value As String)
            _glyph = If(value, "")
            Invalidate()
        End Set
    End Property

    Public Property ChipTone As Tone
        Get
            Return _tone
        End Get
        Set(value As Tone)
            _tone = value
            Invalidate()
        End Set
    End Property

    ''' <summary>Percentage change; positive is drawn as up/success.</summary>
    Public Property Trend As Double?
        Get
            Return _trend
        End Get
        Set(value As Double?)
            _trend = value
            Invalidate()
        End Set
    End Property

    Public Property Footnote As String
        Get
            Return _footnote
        End Get
        Set(value As String)
            _footnote = If(value, "")
            Invalidate()
        End Set
    End Property

    Public Property Value As Decimal
        Get
            Return _value
        End Get
        Set(v As Decimal)
            Dim from As Decimal = If(_started, _shown, 0D)
            _value = v
            If IsHandleCreated AndAlso Visible Then
                StartCount(from)
            Else
                _shown = If(_started, v, 0D)
            End If
            Invalidate()
        End Set
    End Property

    Protected Overrides Sub OnHandleCreated(e As EventArgs)
        MyBase.OnHandleCreated(e)
        If Not _started Then BeginInvoke(New MethodInvoker(Sub() If Not IsDisposed Then StartCount(0D)))
    End Sub

    Private Sub StartCount(from As Decimal)
        _started = True
        Dim target As Decimal = _value
        If from = 0D Then _trendAlpha = 0
        Motion.Run(Motion.CountUpMs,
            Sub(t)
                _shown = from + (target - from) * CDec(t)
                Invalidate()
            End Sub,
            Sub()
                _shown = target
                ' Trend arrow fades in after the figure lands.
                Motion.Run(Motion.Base, Sub(t2)
                                            _trendAlpha = t2
                                            Invalidate()
                                        End Sub, owner:=Me, key:="trend")
            End Sub,
            owner:=Me, key:="count")
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        MyBase.OnPaint(e)
        Dim g = e.Graphics
        Dim s As Rectangle = Shape
        Dim pad As Integer = Theme.CardPad
        Dim c = StatusBadge.Colors(_tone)
        Dim x As Integer = s.X + pad
        Dim y As Integer = s.Y + Theme.Dense(16, 10)

        Dim chip As Integer = Theme.Dense(32, 26)
        If _glyph <> "" Then
            Dim chipRect As New Rectangle(x, y, chip, chip)
            Surface.Fill(g, chipRect, Theme.RadiusMd, c.bg)
            Icons.Draw(g, _glyph, chipRect, c.solid, 16)
        End If
        Dim capX As Integer = If(_glyph <> "", x + chip + Theme.S3, x)
        TextRenderer.DrawText(g, _caption, Theme.FontSmall,
            New Rectangle(capX, y, s.Right - pad - capX, chip), Theme.N600, Surface.TextLeft)

        ' The figure, shrunk to fit the card width.
        Dim text As String = If(_displayText, _formatter(_shown))
        Dim f As Font = Theme.FontDisplayKpi
        Dim avail As Integer = s.Width - pad * 2
        Dim size As Single = f.Size
        While size > 11 AndAlso TextRenderer.MeasureText(text, f).Width > avail
            size -= 1
            f = Theme.WithSize(Theme.FontDisplayKpi, size)
        End While
        ' Figure and footnote share what is left under the chip row; the
        ' figure shrinks rather than collide with the footnote.
        Dim footH As Integer = If(_trend.HasValue OrElse _footnote <> "", 18, 0)
        Dim valueTop As Integer = y + chip + Theme.Dense(6, 2)
        Dim room As Integer = s.Bottom - Theme.Dense(10, 6) - footH - valueTop
        While size > 11 AndAlso f.Height > room
            size -= 1
            f = Theme.WithSize(Theme.FontDisplayKpi, size)
        End While
        Dim valueH As Integer = f.Height
        TextRenderer.DrawText(g, text, f, New Rectangle(x - 2, valueTop, avail + 2, valueH), Theme.N900, Surface.TextLeft)

        Dim footTop As Integer = valueTop + valueH
        Dim fx As Integer = x
        If _trend.HasValue Then
            Dim up As Boolean = _trend.Value >= 0
            Dim clr As Color = Theme.Alpha(If(up, Theme.SuccessText, Theme.DangerText), CInt(255 * _trendAlpha))
            Icons.DrawAlpha(g, If(up, Icons.TrendUp, Icons.TrendDown), New RectangleF(fx, footTop, 14, 16), clr, 12)
            fx += 16
            Dim pct As String = (If(up, "+", "") & _trend.Value.ToString("0.0") & "%")
            Surface.TextAlpha(g, pct, Theme.FontBodyStrong, New RectangleF(fx, footTop, 70, 16), clr)
            fx += TextRenderer.MeasureText(pct, Theme.FontBodyStrong).Width + 2
        End If
        If _footnote <> "" Then
            TextRenderer.DrawText(g, _footnote, Theme.FontSmall,
                New Rectangle(fx, footTop, s.Right - pad - fx, 16), Theme.N500, Surface.TextLeft)
        End If
    End Sub

    ' ── For existing KPI labels ──────────────────────────────────────────────
    ''' <summary>
    ''' Counts an existing label up from 0 to target (dashboards built before
    ''' KpiCard). The final text is exactly format(target).
    ''' </summary>
    Public Shared Sub CountUp(lbl As Control, target As Decimal, format As Func(Of Decimal, String))
        If lbl Is Nothing Then Return
        If Not Motion.Enabled OrElse target = 0D Then
            lbl.Text = format(target)
            Return
        End If
        lbl.Text = format(0D)
        Motion.Run(Motion.CountUpMs, Sub(t) lbl.Text = format(If(t >= 1.0, target, Decimal.Round(target * CDec(t), 2))),
                   owner:=lbl, key:="count")
    End Sub
End Class
