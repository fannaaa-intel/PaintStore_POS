Imports System.ComponentModel
Imports System.Drawing
Imports System.Windows.Forms

' =============================================================================
'  DialogShell  —  the AppModal look for a custom dialog that has its own
'  fields (discount, pick a sale, add item...). Same recipe as AppModal: tone
'  icon chip + H2 title (+ optional subtitle), a white body, a footer band with
'  right-aligned buttons (Secondary then Primary), RadiusXl corners and the
'  scrim behind it (ModalFrame).
'
'      Dim d As New DialogShell("Apply Discount", 380, Tone.Brand, Icons.Tag)
'      d.Body.Controls.Add(...)                 ' body coordinates start at 0,0
'      Dim ok = d.AddButton("Apply", ButtonVariant.Primary)
'      d.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
'      d.Finish(bodyHeight)                     ' sizes it, rounds it, adds the scrim
'      d.Form.ShowDialog()
'
'  Buttons keep whatever DialogResult or Click handler the caller gives, so
'  the dialog's logic is unchanged. The first Primary button becomes the
'  AcceptButton unless danger:=True was passed to AddButton (destructive
'  actions are never on Enter); a Cancel result becomes the CancelButton.
' =============================================================================
<DesignerCategory("Code")>
Public Class DialogShell

    Private Const ChipSize As Integer = 36

    Private ReadOnly _form As Form
    Private ReadOnly _body As Panel
    Private ReadOnly _buttons As New List(Of AppButton)
    Private ReadOnly _width As Integer
    Private _footerTop As Integer
    Private _dwm As Boolean

    Public Sub New(title As String, width As Integer, Optional tone As Tone = Tone.Brand,
                   Optional glyph As String = Nothing, Optional subtitle As String = "")
        _width = width
        If String.IsNullOrEmpty(glyph) Then glyph = Icons.Info
        _form = New Form With {
            .FormBorderStyle = FormBorderStyle.None,
            .StartPosition = FormStartPosition.CenterParent,
            .BackColor = Theme.N0, .ShowInTaskbar = False,
            .Width = width, .KeyPreview = True,
            .Font = Theme.FontBody, .Text = title}

        Dim pad As Integer = ModalFrame.Pad
        Dim titleX As Integer = pad + ChipSize + Theme.S3
        Dim titleW As Integer = width - titleX - pad
        Dim hasSub As Boolean = Not String.IsNullOrEmpty(subtitle)
        Dim th As Integer = If(hasSub, 20, ChipSize)
        Dim lblTitle As New Label With {
            .Text = title, .Font = Theme.FontH2, .ForeColor = Theme.N900, .AutoSize = False,
            .Location = New Point(titleX, pad + If(hasSub, -1, 0)), .Size = New Size(titleW, th),
            .BackColor = Theme.Clear, .UseMnemonic = False, .AutoEllipsis = True,
            .TextAlign = If(hasSub, ContentAlignment.BottomLeft, ContentAlignment.MiddleLeft)}
        _form.Controls.Add(lblTitle)
        If hasSub Then
            _form.Controls.Add(New Label With {
                .Text = subtitle, .Font = Theme.FontSmall, .ForeColor = Theme.N500, .AutoSize = False,
                .Location = New Point(titleX, lblTitle.Bottom + 1), .Size = New Size(titleW, 18),
                .BackColor = Theme.Clear, .UseMnemonic = False, .AutoEllipsis = True,
                .TextAlign = ContentAlignment.TopLeft})
        End If

        _body = New Panel With {
            .BackColor = Theme.N0,
            .Location = New Point(pad, pad + ChipSize + Theme.S4),
            .Width = width - pad * 2}
        _form.Controls.Add(_body)

        AddHandler _form.Paint,
            Sub(s As Object, e As PaintEventArgs)
                Dim g = e.Graphics
                ModalFrame.DrawChip(g, pad, pad, tone, glyph, ChipSize)
                Using br As New SolidBrush(Theme.N25)
                    g.FillRectangle(br, 0, _footerTop, _form.ClientSize.Width, _form.ClientSize.Height - _footerTop)
                End Using
                Using pen As New Pen(Theme.N150, 1.0F)
                    g.DrawLine(pen, 0, _footerTop, _form.ClientSize.Width, _footerTop)
                End Using
                ModalFrame.DrawOutline(g, _form, _dwm)
            End Sub
    End Sub

    Public ReadOnly Property Form As Form
        Get
            Return _form
        End Get
    End Property

    ''' <summary>The content area; place controls from (0, 0), width = BodyWidth.</summary>
    Public ReadOnly Property Body As Panel
        Get
            Return _body
        End Get
    End Property

    Public ReadOnly Property BodyWidth As Integer
        Get
            Return _body.Width
        End Get
    End Property

    ''' <summary>Adds a footer button. Buttons are laid out left to right in the order added.</summary>
    Public Function AddButton(text As String, Optional kind As ButtonVariant = ButtonVariant.Secondary,
                              Optional result As DialogResult = DialogResult.None,
                              Optional onClick As EventHandler = Nothing) As AppButton
        Dim b = AppButton.Create(text, kind, "", onClick)
        b.DialogResult = result
        b.AlwaysShowFocus = True
        _buttons.Add(b)
        If result = DialogResult.Cancel AndAlso _form.CancelButton Is Nothing Then _form.CancelButton = b
        If kind = ButtonVariant.Primary AndAlso _form.AcceptButton Is Nothing Then _form.AcceptButton = b
        Return b
    End Function

    ''' <summary>
    ''' An X at the top right (and Esc) that closes the form. A dialog that must
    ''' ask first does so in its own FormClosing, so X, Esc and Alt+F4 all agree.
    ''' </summary>
    Public Function AddCloseButton(Optional tooltip As String = "Close (Esc)") As AppButton
        Dim b = AppButton.IconOnly(Icons.Close, tooltip, ButtonVariant.Ghost, Sub() _form.Close())
        b.TabStop = False
        b.SurfaceColor = Theme.N0
        b.Location = New Point(_width - b.Width - Theme.S4, ModalFrame.Pad + (ChipSize - b.Height) \ 2)
        ' The title and subtitle stop short of the X.
        For Each c As Control In _form.Controls
            If TypeOf c Is Label Then c.Width = Math.Min(c.Width, b.Left - Theme.S2 - c.Left)
        Next
        _form.Controls.Add(b)
        b.BringToFront()
        AddHandler _form.KeyDown,
            Sub(s As Object, e As KeyEventArgs)
                If e.KeyCode <> Keys.Escape Then Return
                e.SuppressKeyPress = True
                _form.Close()
            End Sub
        Return b
    End Function

    ''' <summary>Sizes the body and the form, lays out the footer, rounds the corners and adds the scrim.</summary>
    Public Sub Finish(bodyHeight As Integer)
        For Each b In _buttons
            b.Width = Math.Max(96, b.PreferredWidth())
            b.SurfaceColor = Theme.N25
            _form.Controls.Add(b)
        Next
        Relayout(bodyHeight)
        _dwm = ModalFrame.RoundCorners(_form, Theme.RadiusXl)
        ModalFrame.Attach(_form)
    End Sub

    ''' <summary>Changes the body height after Finish (fields shown or hidden); the footer follows.</summary>
    Public Sub Relayout(bodyHeight As Integer)
        _body.Height = bodyHeight
        _footerTop = _body.Bottom + Theme.S5
        Dim btnTop As Integer = _footerTop + Theme.S4
        Dim x As Integer = _width - ModalFrame.Pad
        For i As Integer = _buttons.Count - 1 To 0 Step -1
            Dim b = _buttons(i)
            x -= b.Width
            b.Location = New Point(x, btnTop)
            x -= Theme.S2
        Next
        Dim h As Integer = btnTop + Theme.ControlH + Theme.S4
        If _form.Height <> h Then
            ' Keep the dialog centred on the same point as it grows or shrinks.
            If _form.Visible Then _form.Top -= (h - _form.Height) \ 2
            _form.Height = h
            If _form.IsHandleCreated AndAlso Not _dwm Then ModalFrame.RoundCorners(_form, Theme.RadiusXl)
        End If
        _form.Invalidate()
    End Sub

    ''' <summary>A small caption label for a field (Small Semibold N700).</summary>
    Public Shared Function FieldLabel(text As String, x As Integer, y As Integer, Optional width As Integer = 0) As Label
        Dim l As New Label With {
            .Text = text, .Font = Theme.Semibold(8.5F), .ForeColor = Theme.N700,
            .BackColor = Theme.Clear, .Location = New Point(x, y), .UseMnemonic = False}
        If width > 0 Then
            l.AutoSize = False
            l.Size = New Size(width, 18)
        Else
            l.AutoSize = True
        End If
        Return l
    End Function

    ''' <summary>
    ''' A field frame like AppTextBox's (N0 fill, N400 border, Brand600 when the
    ''' inner control has focus) for a ComboBox, DateTimePicker or plain TextBox a
    ''' dialog keeps. The inner control is centred vertically; its X is kept.
    ''' </summary>
    Public Shared Function FieldHost(inner As Control, x As Integer, y As Integer, w As Integer,
                                     Optional h As Integer = 0) As Panel
        If h <= 0 Then h = Theme.ControlH
        Dim host As New Panel With {.Location = New Point(x, y), .Size = New Size(w, h), .BackColor = Theme.N0}
        If TypeOf inner Is TextBox OrElse TypeOf inner Is ComboBox Then inner.BackColor = Theme.N0
        inner.ForeColor = Theme.N900
        AddHandler host.Paint,
            Sub(sender As Object, ev As PaintEventArgs)
                Dim g = ev.Graphics
                g.Clear(Motion.BackOf(If(host.Parent, CType(host, Control))))
                Surface.HighQuality(g)
                Dim rc As New Rectangle(0, 0, host.Width - 1, host.Height - 1)
                Dim focused As Boolean = inner.ContainsFocus
                Surface.Fill(g, rc, Theme.RadiusMd, If(inner.Enabled, Theme.N0, Theme.DisabledFill))
                Surface.Stroke(g, rc, Theme.RadiusMd, If(focused, Theme.Brand600, Theme.N400), If(focused, 1.5F, 1.0F))
            End Sub
        AddHandler inner.GotFocus, Sub() host.Invalidate()
        AddHandler inner.LostFocus, Sub() host.Invalidate()
        AddHandler inner.Enter, Sub() host.Invalidate()
        AddHandler inner.Leave, Sub() host.Invalidate()
        host.Controls.Add(inner)
        inner.Top = Math.Max(1, (h - inner.Height) \ 2)
        Return host
    End Function
End Class
