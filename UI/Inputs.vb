Imports System.ComponentModel
Imports System.Drawing
Imports System.Runtime.InteropServices
Imports System.Windows.Forms

' =============================================================================
'  Inputs  —  AppTextBox, AppCheckBox, AppRadio, AppNumeric, and the select /
'  date fields (built on FilterFields' painted face + borderless popup).
'
'  Inputs are data-entry fields, so they do NOT animate: focus, hover and
'  error states change instantly (owner rule: no motion on data entry).
' =============================================================================

' -----------------------------------------------------------------------------
'  AppTextBox  —  label / 36 px field / helper or error line.
'      Dim t As New AppTextBox With {.Label = "Username", .Placeholder = "e.g. maria"}
'      t.ErrorText = "Enter your username."    ' red border + icon + message
'      t.IsPassword = True                     ' adds the show/hide eye
' -----------------------------------------------------------------------------
<DesignerCategory("Code")>
Public Class AppTextBox
    Inherits Panel

    <DllImport("user32.dll", CharSet:=CharSet.Unicode)>
    Private Shared Function SendMessage(hWnd As IntPtr, msg As Integer, wParam As IntPtr, lParam As String) As IntPtr
    End Function
    Private Const EM_SETCUEBANNER As Integer = &H1501

    Private ReadOnly _box As TextBox
    Private ReadOnly _eye As AppButton
    Private _label As String = ""
    Private _helper As String = ""
    Private _error As String = ""
    Private _placeholder As String = ""
    Private _glyph As String = ""
    Private _password As Boolean
    Private _revealed As Boolean
    Private _hot As Boolean
    Private _fieldH As Integer = Theme.ControlH

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw, True)
        DoubleBuffered = True
        BackColor = Theme.N0
        _box = New TextBox With {.BorderStyle = BorderStyle.None, .Font = Theme.Regular(10.0F),
                                 .ForeColor = Theme.N900, .BackColor = Theme.N0}
        _eye = AppButton.IconOnly(Icons.Eye, "Show password", ButtonVariant.Ghost, Nothing, 28)
        _eye.TabStop = False
        _eye.Visible = False
        AddHandler _eye.Click, Sub() Revealed = Not _revealed
        Controls.Add(_box)
        Controls.Add(_eye)
        AddHandler _box.GotFocus, Sub() Invalidate()
        AddHandler _box.LostFocus, Sub() Invalidate()
        AddHandler _box.MouseEnter, Sub() SetHot(True)
        AddHandler _box.MouseLeave, Sub() SetHot(False)
        AddHandler _box.TextChanged, Sub(s, e) OnTextChanged(e)
        AddHandler _box.HandleCreated, Sub() ApplyCue()
        Width = 240
        FitHeight()
    End Sub

    ''' <summary>The inner TextBox (for KeyDown, MaxLength, SelectAll...).</summary>
    Public ReadOnly Property Field As TextBox
        Get
            Return _box
        End Get
    End Property

    <Browsable(True), EditorBrowsable(EditorBrowsableState.Always),
     DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)>
    Public Overrides Property Text As String
        Get
            Return _box.Text
        End Get
        Set(value As String)
            _box.Text = value
        End Set
    End Property

    Public Property Label As String
        Get
            Return _label
        End Get
        Set(value As String)
            _label = If(value, "")
            FitHeight()
        End Set
    End Property

    Public Property Helper As String
        Get
            Return _helper
        End Get
        Set(value As String)
            _helper = If(value, "")
            Invalidate()
        End Set
    End Property

    ''' <summary>Non-empty = error state (Danger border, icon, message).</summary>
    Public Property ErrorText As String
        Get
            Return _error
        End Get
        Set(value As String)
            _error = If(value, "")
            AccessibleDescription = _error
            Invalidate()
        End Set
    End Property

    Public Property Placeholder As String
        Get
            Return _placeholder
        End Get
        Set(value As String)
            _placeholder = If(value, "")
            ApplyCue()
        End Set
    End Property

    ''' <summary>Leading icon (e.g. Icons.Search).</summary>
    Public Property Glyph As String
        Get
            Return _glyph
        End Get
        Set(value As String)
            _glyph = If(value, "")
            LayoutField()
        End Set
    End Property

    Public Property IsPassword As Boolean
        Get
            Return _password
        End Get
        Set(value As Boolean)
            _password = value
            _box.UseSystemPasswordChar = value AndAlso Not _revealed
            _eye.Visible = value
            LayoutField()
        End Set
    End Property

    Public Property Revealed As Boolean
        Get
            Return _revealed
        End Get
        Set(value As Boolean)
            _revealed = value
            _box.UseSystemPasswordChar = _password AndAlso Not value
            _eye.Glyph = If(value, Icons.EyeOff, Icons.Eye)
            Tips.Set(_eye, If(value, "Hide password", "Show password"))
        End Set
    End Property

    ''' <summary>Height of the input box itself (Theme.ControlH unless a page needs a taller one).</summary>
    Public Property FieldHeight As Integer
        Get
            Return _fieldH
        End Get
        Set(value As Integer)
            _fieldH = value
            FitHeight()
        End Set
    End Property

    Public Property MaxLength As Integer
        Get
            Return _box.MaxLength
        End Get
        Set(value As Integer)
            _box.MaxLength = value
        End Set
    End Property

    Public Property [ReadOnly] As Boolean
        Get
            Return _box.ReadOnly
        End Get
        Set(value As Boolean)
            _box.ReadOnly = value
            _box.BackColor = If(value, Theme.N50, Theme.N0)
            Invalidate()
        End Set
    End Property

    Public Shadows Sub Focus()
        _box.Focus()
    End Sub

    Private Sub ApplyCue()
        If _box.IsHandleCreated Then SendMessage(_box.Handle, EM_SETCUEBANNER, New IntPtr(1), _placeholder)
    End Sub

    Private Sub SetHot(v As Boolean)
        If _hot = v Then Return
        _hot = v
        Invalidate()
    End Sub

    Protected Overrides Sub OnMouseEnter(e As EventArgs)
        MyBase.OnMouseEnter(e)
        SetHot(True)
    End Sub

    Protected Overrides Sub OnMouseLeave(e As EventArgs)
        MyBase.OnMouseLeave(e)
        SetHot(ClientRectangle.Contains(PointToClient(Cursor.Position)))
    End Sub

    Protected Overrides Sub OnClick(e As EventArgs)
        MyBase.OnClick(e)
        _box.Focus()
    End Sub

    ' ── Layout ───────────────────────────────────────────────────────────────
    Private ReadOnly Property LabelH As Integer
        Get
            Return If(_label = "", 0, 20)
        End Get
    End Property

    Private Const MessageH As Integer = 20

    Private ReadOnly Property FieldRect As Rectangle
        Get
            Return New Rectangle(3, LabelH, Width - 7, _fieldH)
        End Get
    End Property

    Private Sub FitHeight()
        Height = LabelH + _fieldH + MessageH
        LayoutField()
        Invalidate()
    End Sub

    Protected Overrides Sub OnResize(eventargs As EventArgs)
        MyBase.OnResize(eventargs)
        LayoutField()
    End Sub

    Private Sub LayoutField()
        Dim fr As Rectangle = FieldRect
        Dim left As Integer = fr.X + Theme.S3 + If(_glyph <> "", 22, 0)
        Dim right As Integer = fr.Right - Theme.S2 - If(_password, 30, 0)
        _box.Location = New Point(left, fr.Y + (fr.Height - _box.PreferredHeight) \ 2 + 1)
        _box.Width = Math.Max(20, right - left)
        _eye.Location = New Point(fr.Right - 32, fr.Y + (fr.Height - 28) \ 2)
        Invalidate()
    End Sub

    ' ── Paint ────────────────────────────────────────────────────────────────
    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.Clear(Motion.BackOf(If(Parent, CType(Me, Control))))
        Surface.HighQuality(g)
        If _label <> "" Then
            TextRenderer.DrawText(g, _label, Theme.Semibold(8.5F), New Rectangle(3, 0, Width - 6, 18),
                                  If(Enabled, Theme.N700, Theme.DisabledText), Surface.TextLeft)
        End If

        Dim fr As Rectangle = FieldRect
        Dim focused As Boolean = _box.Focused
        Dim hasError As Boolean = _error <> ""
        Dim fill As Color = If(Not Enabled, Theme.DisabledFill, _box.BackColor)
        If focused AndAlso Not hasError Then
            Dim glow As Rectangle = fr
            glow.Inflate(2, 2)
            Surface.Stroke(g, glow, Theme.RadiusMd + 2, Theme.FocusGlow, 3.0F)
        End If
        Surface.Fill(g, fr, Theme.RadiusMd, fill)
        Dim border As Color
        If Not Enabled Then
            border = Theme.DisabledBorder
        ElseIf hasError Then
            border = Theme.Danger
        ElseIf focused Then
            border = Theme.Brand600
        ElseIf _hot Then
            border = Theme.N500
        Else
            border = Theme.N400
        End If
        Surface.Stroke(g, fr, Theme.RadiusMd, border, If(focused OrElse hasError, 1.5F, 1.0F))

        If _glyph <> "" Then
            Icons.Draw(g, _glyph, New Rectangle(fr.X + Theme.S3 - 2, fr.Y, 20, fr.Height), Theme.N500, 14)
        End If

        Dim msgRect As New Rectangle(3, fr.Bottom + 2, Width - 6, MessageH - 2)
        If hasError Then
            Icons.Draw(g, Icons.ErrorBadge, New Rectangle(msgRect.X, msgRect.Y, 14, msgRect.Height), Theme.DangerText, 12)
            TextRenderer.DrawText(g, _error, Theme.FontSmall,
                New Rectangle(msgRect.X + 18, msgRect.Y, msgRect.Width - 18, msgRect.Height), Theme.DangerText, Surface.TextLeft)
        ElseIf _helper <> "" Then
            TextRenderer.DrawText(g, _helper, Theme.FontSmall, msgRect, Theme.N500, Surface.TextLeft)
        End If
    End Sub

    Protected Overrides Sub OnEnabledChanged(e As EventArgs)
        MyBase.OnEnabledChanged(e)
        _box.BackColor = If(Enabled, Theme.N0, Theme.DisabledFill)
        Invalidate()
    End Sub
End Class

' -----------------------------------------------------------------------------
'  AppCheckBox / AppRadio  —  16 px box, RadiusSm, Brand600 when checked.
' -----------------------------------------------------------------------------
<DesignerCategory("Code")>
Public Class AppCheckBox
    Inherits CheckBox

    Private _hot As Boolean

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw, True)
        Font = Theme.FontBody
        ForeColor = Theme.N800
        Cursor = Cursors.Hand
        AutoSize = False
        Height = 24
    End Sub

    Protected Overrides Sub OnMouseEnter(eventargs As EventArgs)
        MyBase.OnMouseEnter(eventargs)
        _hot = True
        Invalidate()
    End Sub

    Protected Overrides Sub OnMouseLeave(eventargs As EventArgs)
        MyBase.OnMouseLeave(eventargs)
        _hot = False
        Invalidate()
    End Sub

    Protected Overrides Sub OnPaint(pevent As PaintEventArgs)
        Dim g = pevent.Graphics
        Using br As New SolidBrush(Motion.BackOf(If(Parent, CType(Me, Control))))
            g.FillRectangle(br, ClientRectangle)
        End Using
        Surface.HighQuality(g)
        Dim box As New Rectangle(2, (Height - 16) \ 2, 16, 16)
        Dim on_ As Boolean = CheckState <> CheckState.Unchecked
        If Not Enabled Then
            Surface.Fill(g, box, Theme.RadiusSm - 2, If(on_, Theme.N300, Theme.DisabledFill))
            Surface.Stroke(g, box, Theme.RadiusSm - 2, Theme.DisabledBorder)
        ElseIf on_ Then
            Surface.Fill(g, box, Theme.RadiusSm - 2, If(_hot, Theme.Brand700, Theme.Brand600))
        Else
            Surface.Fill(g, box, Theme.RadiusSm - 2, Theme.N0)
            Surface.Stroke(g, box, Theme.RadiusSm - 2, If(_hot, Theme.N500, Theme.N400), 1.2F)
        End If
        If CheckState = CheckState.Checked Then
            Icons.Draw(g, Icons.Check, box, Theme.White, 11)
        ElseIf CheckState = CheckState.Indeterminate Then
            Using pen As New Pen(Theme.White, 2.0F)
                g.DrawLine(pen, box.X + 4, box.Y + 8, box.Right - 4, box.Y + 8)
            End Using
        End If
        If Focused AndAlso ShowFocusCues Then Surface.FocusRing(g, box, Theme.RadiusSm - 2)
        TextRenderer.DrawText(g, Text, Font, New Rectangle(box.Right + Theme.S2, 0, Width - box.Right - Theme.S2, Height),
                              If(Enabled, ForeColor, Theme.DisabledText), Surface.TextLeft)
    End Sub
End Class

<DesignerCategory("Code")>
Public Class AppRadio
    Inherits RadioButton

    Private _hot As Boolean

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw, True)
        Font = Theme.FontBody
        ForeColor = Theme.N800
        Cursor = Cursors.Hand
        AutoSize = False
        Height = 24
    End Sub

    Protected Overrides Sub OnMouseEnter(eventargs As EventArgs)
        MyBase.OnMouseEnter(eventargs)
        _hot = True
        Invalidate()
    End Sub

    Protected Overrides Sub OnMouseLeave(eventargs As EventArgs)
        MyBase.OnMouseLeave(eventargs)
        _hot = False
        Invalidate()
    End Sub

    Protected Overrides Sub OnPaint(pevent As PaintEventArgs)
        Dim g = pevent.Graphics
        Using br As New SolidBrush(Motion.BackOf(If(Parent, CType(Me, Control))))
            g.FillRectangle(br, ClientRectangle)
        End Using
        Surface.HighQuality(g)
        Dim box As New Rectangle(2, (Height - 16) \ 2, 16, 16)
        Dim ring As Color = If(Not Enabled, Theme.DisabledBorder, If(Checked, Theme.Brand600, If(_hot, Theme.N500, Theme.N400)))
        Using br As New SolidBrush(If(Enabled, Theme.N0, Theme.DisabledFill)), pen As New Pen(ring, If(Checked, 1.6F, 1.2F))
            g.FillEllipse(br, box)
            g.DrawEllipse(pen, box)
        End Using
        If Checked Then
            Using dot As New SolidBrush(If(Enabled, Theme.Brand600, Theme.N300))
                g.FillEllipse(dot, box.X + 4, box.Y + 4, 8, 8)
            End Using
        End If
        If Focused AndAlso ShowFocusCues Then Surface.FocusRing(g, box, 8)
        TextRenderer.DrawText(g, Text, Font, New Rectangle(box.Right + Theme.S2, 0, Width - box.Right - Theme.S2, Height),
                              If(Enabled, ForeColor, Theme.DisabledText), Surface.TextLeft)
    End Sub
End Class

' -----------------------------------------------------------------------------
'  AppNumeric  —  field plus −/+ steppers; arrow keys and the mouse wheel
'  step too. Minimum/Maximum are only enforced when the screen sets them.
' -----------------------------------------------------------------------------
<DesignerCategory("Code")>
Public Class AppNumeric
    Inherits Panel

    Private ReadOnly _box As TextBox
    Private ReadOnly _minus As AppButton
    Private ReadOnly _plus As AppButton
    Private _value As Decimal
    Private _decimals As Integer
    Private _updating As Boolean

    Public Property Minimum As Decimal? = Nothing
    Public Property Maximum As Decimal? = Nothing
    Public Property [Step] As Decimal = 1D

    Public Event ValueChanged As EventHandler

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw, True)
        BackColor = Theme.N0
        Size = New Size(140, Theme.ControlH)
        _box = New TextBox With {.BorderStyle = BorderStyle.None, .Font = Theme.Regular(10.0F),
                                 .TextAlign = HorizontalAlignment.Center, .ForeColor = Theme.N900, .BackColor = Theme.N0}
        _minus = AppButton.IconOnly(Icons.Minus, "Decrease", ButtonVariant.Ghost, Sub() Nudge(-1), Theme.ControlH - 6)
        _plus = AppButton.IconOnly(Icons.Add, "Increase", ButtonVariant.Ghost, Sub() Nudge(1), Theme.ControlH - 6)
        _minus.TabStop = False
        _plus.TabStop = False
        Controls.AddRange({_box, _minus, _plus})
        AddHandler _box.KeyDown, AddressOf BoxKeyDown
        AddHandler _box.Leave, Sub() Commit()
        AddHandler _box.GotFocus, Sub() Invalidate()
        AddHandler _box.LostFocus, Sub() Invalidate()
        AddHandler _box.MouseWheel, Sub(s, e) Nudge(If(e.Delta > 0, 1, -1))
        Show_()
        OnResize(EventArgs.Empty)
    End Sub

    Public ReadOnly Property Field As TextBox
        Get
            Return _box
        End Get
    End Property

    Public Property DecimalPlaces As Integer
        Get
            Return _decimals
        End Get
        Set(value As Integer)
            _decimals = Math.Max(0, value)
            Show_()
        End Set
    End Property

    Public Property Value As Decimal
        Get
            Return _value
        End Get
        Set(v As Decimal)
            v = Clamp(v)
            Dim changed As Boolean = v <> _value
            _value = v
            Show_()
            If changed Then RaiseEvent ValueChanged(Me, EventArgs.Empty)
        End Set
    End Property

    Private Function Clamp(v As Decimal) As Decimal
        If Minimum.HasValue AndAlso v < Minimum.Value Then v = Minimum.Value
        If Maximum.HasValue AndAlso v > Maximum.Value Then v = Maximum.Value
        Return Decimal.Round(v, _decimals)
    End Function

    Private Sub Show_()
        _updating = True
        _box.Text = _value.ToString("N" & _decimals)
        _updating = False
        _minus.Enabled = Not Minimum.HasValue OrElse _value > Minimum.Value
        _plus.Enabled = Not Maximum.HasValue OrElse _value < Maximum.Value
    End Sub

    Private Sub Commit()
        Dim d As Decimal
        If Decimal.TryParse(_box.Text.Replace(",", ""), d) Then Value = d Else Show_()
    End Sub

    Private Sub Nudge(direction As Integer)
        Commit()
        Value = _value + [Step] * direction
    End Sub

    Private Sub BoxKeyDown(sender As Object, e As KeyEventArgs)
        Select Case e.KeyCode
            Case Keys.Up
                Nudge(1)
                e.Handled = True
            Case Keys.Down
                Nudge(-1)
                e.Handled = True
            Case Keys.Enter
                Commit()
        End Select
    End Sub

    Protected Overrides Sub OnResize(eventargs As EventArgs)
        MyBase.OnResize(eventargs)
        If _box Is Nothing Then Return   ' sized in the constructor before the parts exist
        Dim b As Integer = Height - 6
        _minus.Bounds = New Rectangle(3, 3, b, b)
        _plus.Bounds = New Rectangle(Width - 3 - b, 3, b, b)
        _box.Width = Math.Max(20, Width - b * 2 - 16)
        _box.Location = New Point(b + 8, (Height - _box.PreferredHeight) \ 2 + 1)
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        Using br As New SolidBrush(Motion.BackOf(If(Parent, CType(Me, Control))))
            g.FillRectangle(br, ClientRectangle)
        End Using
        Surface.HighQuality(g)
        Dim r As New Rectangle(0, 0, Width - 1, Height - 1)
        Surface.Fill(g, r, Theme.RadiusMd, Theme.N0)
        Surface.Stroke(g, r, Theme.RadiusMd, If(_box.Focused, Theme.Brand600, Theme.N400), If(_box.Focused, 1.5F, 1.0F))
    End Sub
End Class

' -----------------------------------------------------------------------------
'  AppSelect / AppDatePicker  —  the FilterFields painted fields under the
'  design-system names, so new screens use one API.
' -----------------------------------------------------------------------------
Public NotInheritable Class AppSelect
    Private Sub New()
    End Sub

    Public Shared Function Create(items As List(Of String), width As Integer, selected As Integer,
                                  onPick As Action(Of Integer)) As Panel
        Return FilterFields.MakeSelectField(items, width, selected, onPick)
    End Function
End Class

Public NotInheritable Class AppDatePicker
    Private Sub New()
    End Sub

    Public Shared Function Create(width As Integer, value As Date, onPick As Action(Of Date),
                                  ByRef setter As Action(Of Date)) As Panel
        Return FilterFields.MakeDateField(width, value, onPick, setter)
    End Function
End Class
