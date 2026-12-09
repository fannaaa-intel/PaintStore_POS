Imports System.ComponentModel
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

Public Enum ButtonVariant
    Primary
    Secondary
    Ghost
    Danger
    DangerGhost
End Enum

Public Enum AppButtonSize
    Sm
    Md
    Lg
    PosPay      ' POS payment row: Theme.PosPayH, 12 pt
    PosAction   ' POS action row: Theme.PosActionH, 11 pt
End Enum

' =============================================================================
'  AppButton  —  the one button (docs/DESIGN_SYSTEM.md §6 AppButton).
'
'  Inherits Button, so AcceptButton/CancelButton, DialogResult, PerformClick
'  and ScreenHost.MakeNavButton keep working, and it can sit on a designer
'  surface. Owner-painted with normal / hover / pressed / focused / disabled.
'  Hover and press fade over Motion.Fast instead of snapping.
'
'      Dim b = AppButton.Create("Pay", ButtonVariant.Primary, Icons.Card, AddressOf Pay)
'      b.KeyHint = "F9"
'      b.IsLoading = True   ' spinner, clicks ignored, width kept
' =============================================================================
<DesignerCategory("Code")>
Public Class AppButton
    Inherits Button

    Private _variant As ButtonVariant = ButtonVariant.Primary
    Private _size As AppButtonSize = AppButtonSize.Md
    Private _glyph As String = ""
    Private _keyHint As String = ""
    Private _loading As Boolean
    Private _loadingText As String = ""
    Private _radius As Integer = Theme.RadiusMd
    Private _surfaceColor As Color = Color.Empty

    ' 0..1, animated
    Private _hot As Double
    Private _down As Double
    Private _isHover As Boolean

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw Or
                 ControlStyles.SupportsTransparentBackColor, True)
        FlatStyle = FlatStyle.Flat
        FlatAppearance.BorderSize = 0
        Font = Theme.FontBodyStrong
        Cursor = Cursors.Hand
        Height = Theme.ControlH
        Width = 100
        UseVisualStyleBackColor = False
    End Sub

    ''' <summary>A button sized to its content (minimum 88 px wide).</summary>
    Public Shared Function Create(text As String, Optional kind As ButtonVariant = ButtonVariant.Primary,
                                  Optional glyph As String = "", Optional onClick As EventHandler = Nothing,
                                  Optional size As AppButtonSize = AppButtonSize.Md) As AppButton
        Dim b As New AppButton With {.Text = text, .Kind = kind, .Glyph = glyph, .ButtonSize = size}
        b.Width = b.PreferredWidth()
        If onClick IsNot Nothing Then AddHandler b.Click, onClick
        Return b
    End Function

    ''' <summary>A square icon-only button. Tooltip text is required.</summary>
    Public Shared Function IconOnly(glyph As String, tooltip As String,
                                    Optional kind As ButtonVariant = ButtonVariant.Ghost,
                                    Optional onClick As EventHandler = Nothing,
                                    Optional px As Integer = 32) As AppButton
        Dim b As New AppButton With {.Kind = kind, .Glyph = glyph, .AccessibleName = tooltip}
        b.Size = New Size(px, px)
        Tips.Set(b, tooltip)
        If onClick IsNot Nothing Then AddHandler b.Click, onClick
        Return b
    End Function

    ' ── Properties ───────────────────────────────────────────────────────────
    <DefaultValue(ButtonVariant.Primary)>
    Public Property Kind As ButtonVariant
        Get
            Return _variant
        End Get
        Set(value As ButtonVariant)
            _variant = value
            Invalidate()
        End Set
    End Property

    <DefaultValue(AppButtonSize.Md)>
    Public Property ButtonSize As AppButtonSize
        Get
            Return _size
        End Get
        Set(value As AppButtonSize)
            _size = value
            Select Case value
                Case AppButtonSize.Sm : Height = Theme.ButtonSmH
                Case AppButtonSize.Lg : Height = Theme.ButtonLgH
                Case AppButtonSize.PosPay : Height = Theme.PosPayH
                Case AppButtonSize.PosAction : Height = Theme.PosActionH
                Case Else : Height = Theme.ControlH
            End Select
            Select Case value
                Case AppButtonSize.PosPay : Font = Theme.Semibold(12.0F)
                Case AppButtonSize.Lg, AppButtonSize.PosAction : Font = Theme.Semibold(11.0F)
                Case Else : Font = Theme.FontBodyStrong
            End Select
            Invalidate()
        End Set
    End Property

    ''' <summary>Leading icon (an Icons.* glyph).</summary>
    <DefaultValue("")>
    Public Property Glyph As String
        Get
            Return _glyph
        End Get
        Set(value As String)
            _glyph = If(value, "")
            Invalidate()
        End Set
    End Property

    ''' <summary>Right-aligned key cap, e.g. "F9".</summary>
    <DefaultValue("")>
    Public Property KeyHint As String
        Get
            Return _keyHint
        End Get
        Set(value As String)
            _keyHint = If(value, "")
            Invalidate()
        End Set
    End Property

    <DefaultValue(Theme.RadiusMd)>
    Public Property Radius As Integer
        Get
            Return _radius
        End Get
        Set(value As Integer)
            _radius = value
            Invalidate()
        End Set
    End Property

    ''' <summary>The colour behind the button (defaults to the parent's).</summary>
    Public Property SurfaceColor As Color
        Get
            Return _surfaceColor
        End Get
        Set(value As Color)
            _surfaceColor = value
            Invalidate()
        End Set
    End Property

    ''' <summary>Spinner instead of the label; clicks are ignored; width kept.</summary>
    <DefaultValue(False)>
    Public Property IsLoading As Boolean
        Get
            Return _loading
        End Get
        Set(value As Boolean)
            If _loading = value Then Return
            _loading = value
            If value Then
                Motion.Ticker(Me, 16)
            Else
                Motion.StopTicker(Me)
            End If
            Cursor = If(value OrElse Not Enabled, Cursors.Default, Cursors.Hand)
            Invalidate()
            ' Writes run synchronously right after this is set: paint the
            ' spinner now so the cashier sees the button respond.
            If IsHandleCreated Then Update()
        End Set
    End Property

    ''' <summary>Draw the focus ring whenever focused (dialog buttons), not
    ''' only after the keyboard has been used.</summary>
    <DefaultValue(False)>
    Public Property AlwaysShowFocus As Boolean

    <DefaultValue("")>
    Public Property LoadingText As String
        Get
            Return _loadingText
        End Get
        Set(value As String)
            _loadingText = If(value, "")
            Invalidate()
        End Set
    End Property

    Public Function PreferredWidth() As Integer
        Dim w As Integer = Theme.S4 * 2
        If _glyph <> "" Then w += If(IsPos(), 22, 16) + If(Text <> "", Theme.S2, 0)
        If Text <> "" Then w += Surface.TextWidth(Text, Font)
        If _keyHint <> "" Then w += KeyCapWidth() + Theme.S2
        Return Math.Max(If(Text = "", Height, 88), w)
    End Function

    ''' <summary>Width for a short label (pager numbers, chips): no 88 px minimum.</summary>
    Public Function CompactWidth() As Integer
        Return Math.Max(Height, Surface.TextWidth(Text, Font) + Theme.S2 * 2 + If(_glyph <> "", 24, 0))
    End Function

    ' ── Interaction ──────────────────────────────────────────────────────────
    Private Sub AnimateHot(target As Double)
        Dim from As Double = _hot
        Motion.Run(Motion.Fast, Sub(t)
                                    _hot = Motion.Lerp(from, target, t)
                                    Invalidate()
                                End Sub, owner:=Me, key:="hot")
    End Sub

    Private Sub AnimateDown(target As Double)
        Dim from As Double = _down
        Motion.Run(If(target > 0, 70, Motion.Fast), Sub(t)
                                                        _down = Motion.Lerp(from, target, t)
                                                        Invalidate()
                                                    End Sub, owner:=Me, key:="down")
    End Sub

    Protected Overrides Sub OnMouseEnter(e As EventArgs)
        MyBase.OnMouseEnter(e)
        _isHover = True
        If Enabled AndAlso Not _loading Then AnimateHot(1.0)
    End Sub

    Protected Overrides Sub OnMouseLeave(e As EventArgs)
        MyBase.OnMouseLeave(e)
        _isHover = False
        AnimateHot(0.0)
        If _down > 0 Then AnimateDown(0.0)
    End Sub

    Protected Overrides Sub OnMouseDown(mevent As MouseEventArgs)
        MyBase.OnMouseDown(mevent)
        If mevent.Button = MouseButtons.Left AndAlso Enabled AndAlso Not _loading Then AnimateDown(1.0)
    End Sub

    Protected Overrides Sub OnMouseUp(mevent As MouseEventArgs)
        MyBase.OnMouseUp(mevent)
        AnimateDown(0.0)
    End Sub

    Protected Overrides Sub OnClick(e As EventArgs)
        If _loading Then Return
        MyBase.OnClick(e)
    End Sub

    Protected Overrides Sub OnEnabledChanged(e As EventArgs)
        MyBase.OnEnabledChanged(e)
        Cursor = If(Enabled AndAlso Not _loading, Cursors.Hand, Cursors.Default)
        If Not Enabled Then
            Motion.Cancel(Me, "hot")
            Motion.Cancel(Me, "down")
            _hot = 0 : _down = 0
        End If
        Invalidate()
    End Sub

    Protected Overrides Sub OnGotFocus(e As EventArgs)
        MyBase.OnGotFocus(e)
        Invalidate()
    End Sub

    Protected Overrides Sub OnLostFocus(e As EventArgs)
        MyBase.OnLostFocus(e)
        Invalidate()
    End Sub

    ' ── Colours ──────────────────────────────────────────────────────────────
    Private Function Palette() As (fill As Color, hover As Color, pressed As Color, text As Color, border As Color)
        Dim surfaceClr As Color = BehindColor()
        Select Case _variant
            Case ButtonVariant.Secondary
                Return (Theme.N0, Theme.N75, Theme.N150, Theme.N700, Theme.N350)
            Case ButtonVariant.Ghost
                Return (surfaceClr, Theme.Mix(surfaceClr, Theme.N900, 0.05), Theme.Mix(surfaceClr, Theme.N900, 0.1),
                        Theme.Brand700, Color.Empty)
            Case ButtonVariant.Danger
                Return (Theme.Danger, Theme.DangerHover, Theme.DangerPressed, Theme.White, Color.Empty)
            Case ButtonVariant.DangerGhost
                Return (surfaceClr, Theme.DangerBg, Theme.Mix(Theme.DangerBg, Theme.Danger, 0.15),
                        Theme.DangerText, Color.Empty)
            Case Else
                Return (Theme.Brand600, Theme.Brand700, Theme.Brand800, Theme.White, Color.Empty)
        End Select
    End Function

    Private Function BehindColor() As Color
        If _surfaceColor <> Color.Empty Then Return _surfaceColor
        Return Motion.BackOf(If(Parent, CType(Me, Control)))
    End Function

    ' ── Paint ────────────────────────────────────────────────────────────────
    Protected Overrides Sub OnPaintBackground(pevent As PaintEventArgs)
        ' Painted in OnPaint (no flicker from a separate background pass).
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        Using br As New SolidBrush(BehindColor())
            g.FillRectangle(br, ClientRectangle)
        End Using
        Surface.HighQuality(g)

        Dim focused As Boolean = Focused AndAlso (ShowFocusCues OrElse AlwaysShowFocus) AndAlso Enabled
        Dim shape As New Rectangle(0, 0, Width - 1, Height - 1)
        If focused Then shape.Inflate(-3, -3)

        Dim p = Palette()
        Dim fill As Color, textClr As Color = p.text, border As Color = p.border
        If Not Enabled Then
            fill = If(_variant = ButtonVariant.Ghost OrElse _variant = ButtonVariant.DangerGhost,
                      p.fill, Theme.DisabledFill)
            textClr = Theme.DisabledText
            border = If(_variant = ButtonVariant.Secondary, Theme.DisabledBorder, Color.Empty)
        Else
            fill = Theme.Mix(Theme.Mix(p.fill, p.hover, _hot), p.pressed, _down)
            If _variant = ButtonVariant.Secondary Then border = Theme.Mix(p.border, Theme.N500, _hot)
        End If

        Surface.Fill(g, shape, _radius, fill)
        If border <> Color.Empty Then Surface.Stroke(g, shape, _radius, border)
        If focused Then Surface.FocusRing(g, shape, _radius)

        Dim content As Rectangle = shape
        content.Inflate(-If(shape.Width < 64, Theme.S1, Theme.S3), 0)

        ' Key cap on the right.
        If _keyHint <> "" AndAlso Not _loading Then
            Dim kw As Integer = KeyCapWidth()
            Dim kh As Integer = Math.Min(If(IsPos(), 24, 18), shape.Height - 8)
            Dim kr As New Rectangle(content.Right - kw, shape.Y + (shape.Height - kh) \ 2, kw, kh)
            Dim capClr As Color = Theme.Alpha(textClr, If(IsPos(), 191, 153))   ' 75% / 60%
            Surface.Stroke(g, kr, Theme.RadiusSm - 2, capClr)
            Surface.TextAlpha(g, _keyHint, KeyCapFont(), New RectangleF(kr.X, kr.Y, kr.Width, kr.Height),
                              capClr, StringAlignment.Center)
            content.Width -= kw + Theme.S2
        End If

        If _loading Then
            Dim label As String = _loadingText
            Dim sp As Integer = Math.Min(16, shape.Height - 12)
            Dim lw As Integer = Surface.TextWidth(label, Font)
            Dim total As Integer = sp + If(lw > 0, Theme.S2 + lw, 0)
            Dim x0 As Integer = shape.X + (shape.Width - total) \ 2
            Spinner.DrawArc(g, New Rectangle(x0, shape.Y + (shape.Height - sp) \ 2, sp, sp), textClr, 2.0F)
            If lw > 0 Then
                TextRenderer.DrawText(g, label, Font,
                    New Rectangle(x0 + sp + Theme.S2, shape.Y, lw + 2, shape.Height), textClr, Surface.TextLeft)
            End If
            Return
        End If

        ' Icon + label, centred together.
        Dim hasText As Boolean = Not String.IsNullOrEmpty(Text)
        Dim iconPx As Integer = If(_size = AppButtonSize.PosPay, 22, If(_size = AppButtonSize.Lg OrElse _size = AppButtonSize.PosAction, 20, 16))
        Dim tw As Integer = If(hasText, TextRenderer.MeasureText(g, Text, Font, Drawing.Size.Empty, Surface.TextMeasure).Width, 0)
        Dim gap As Integer = If(_glyph <> "" AndAlso hasText, Theme.S2, 0)
        Dim iw As Integer = If(_glyph <> "", iconPx, 0)
        Dim totalW As Integer = Math.Min(content.Width, iw + gap + tw)
        Dim x As Integer = content.X + (content.Width - totalW) \ 2
        If _glyph <> "" Then
            Icons.Draw(g, _glyph, New Rectangle(x, shape.Y, iw, shape.Height), textClr, iconPx)
            x += iw + gap
        End If
        If hasText Then
            TextRenderer.DrawText(g, Text, Font, New Rectangle(x, shape.Y, content.Right - x, shape.Height),
                                  textClr, Surface.TextLeft)
        End If
    End Sub

    Private Function KeyCapWidth() As Integer
        Return Surface.TextWidth(_keyHint, KeyCapFont()) + If(IsPos(), 12, 6)
    End Function

    ' POS sizes get a larger, semibold key cap so the F-key reads from arm's length.
    Private Function IsPos() As Boolean
        Return _size = AppButtonSize.PosPay OrElse _size = AppButtonSize.PosAction
    End Function

    Private Function KeyCapFont() As Font
        Return If(IsPos(), Theme.Semibold(9.0F), Theme.FontTiny)
    End Function

    Protected Overrides Sub OnTextChanged(e As EventArgs)
        MyBase.OnTextChanged(e)
        Invalidate()
    End Sub

End Class

' =============================================================================
'  Tips  —  one shared ToolTip for icon-only buttons and the collapsed rail.
' =============================================================================
Public NotInheritable Class Tips
    Private Sub New()
    End Sub

    Private Shared _tip As ToolTip

    Public Shared ReadOnly Property Instance As ToolTip
        Get
            If _tip Is Nothing Then
                _tip = New ToolTip With {.InitialDelay = 400, .ReshowDelay = 100, .AutoPopDelay = 8000, .ShowAlways = True}
            End If
            Return _tip
        End Get
    End Property

    Public Shared Sub [Set](c As Control, text As String)
        If c Is Nothing Then Return
        Instance.SetToolTip(c, text)
    End Sub
End Class
