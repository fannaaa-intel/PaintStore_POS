Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

' =============================================================================
'  AppModal  —  every message, question and one-line prompt in the app.
'
'  Signatures are unchanged (≈385 call sites): Show(text, caption, buttons,
'  icon) and Prompt(message, caption, defaultValue).
'
'  Look (docs/DESIGN_SYSTEM.md §6 AppModal): header = icon chip in the tone
'  colour + H2 title; body in N700; footer with right-aligned buttons,
'  Secondary then Primary. RadiusXl card on a fading scrim.
'
'  Keys: Enter = the primary (non-destructive) button, Esc = cancel.
'
'  Confirm(..., danger:=True) is for destructive actions: danger icon and
'  button, Cancel focused by default, and Enter only confirms once Tab has
'  moved focus to the danger button.
' =============================================================================
Public Module AppModal

    Private Const DefaultCaption As String = "Rainbow Paint Center"

    Private ReadOnly Property CardW As Integer
        Get
            Return Theme.Dense(440, 420)
        End Get
    End Property

    Private ReadOnly Property Pad As Integer
        Get
            Return ModalFrame.Pad
        End Get
    End Property

    Private Const ChipSize As Integer = 36

    ' ── The frame shared by Show / Confirm / Prompt ──────────────────────────
    Private Class Frame
        Public Form As Form
        Public BodyTop As Integer
        Public FooterTop As Integer
        Public DwmRounded As Boolean
    End Class

    Private Function BuildFrame(caption As String, tone As Tone, glyph As String) As Frame
        Dim fr As New Frame
        Dim f As New Form With {
            .FormBorderStyle = FormBorderStyle.None,
            .StartPosition = FormStartPosition.CenterParent,
            .BackColor = Theme.N0,
            .ShowInTaskbar = False,
            .Width = CardW,
            .KeyPreview = True,
            .Font = Theme.FontBody,
            .Text = caption
        }
        fr.Form = f

        Dim titleX As Integer = Pad + ChipSize + Theme.S3
        Dim titleW As Integer = CardW - titleX - Pad
        Dim titleFont As Font = Theme.FontH2
        Dim th As Integer = TextRenderer.MeasureText(caption, titleFont, New Size(titleW, 0),
                                                     TextFormatFlags.WordBreak Or TextFormatFlags.NoPrefix).Height
        th = Math.Min(Math.Max(th, 22), 46)   ' long titles wrap to two lines, never more
        Dim titleTop As Integer = Pad + Math.Max(0, (ChipSize - th) \ 2)
        Dim lblTitle As New Label With {
            .Text = caption, .Font = titleFont, .ForeColor = Theme.N900, .AutoSize = False,
            .Location = New Point(titleX, titleTop), .Size = New Size(titleW, th),
            .BackColor = Theme.Clear, .UseMnemonic = False, .AutoEllipsis = True,
            .TextAlign = ContentAlignment.MiddleLeft
        }
        f.Controls.Add(lblTitle)
        fr.BodyTop = Math.Max(Pad + ChipSize, lblTitle.Bottom) + Theme.S3

        AddHandler f.Paint,
            Sub(s As Object, e As PaintEventArgs)
                Dim g = e.Graphics
                ModalFrame.DrawChip(g, Pad, Pad, tone, glyph, ChipSize)
                ' Footer band: a hairline and a faint wash under the buttons.
                Using br As New SolidBrush(Theme.N25)
                    g.FillRectangle(br, 0, fr.FooterTop, f.ClientSize.Width, f.ClientSize.Height - fr.FooterTop)
                End Using
                Using pen As New Pen(Theme.N150, 1.0F)
                    g.DrawLine(pen, 0, fr.FooterTop, f.ClientSize.Width, fr.FooterTop)
                End Using
                ModalFrame.DrawOutline(g, f, fr.DwmRounded)
            End Sub
        Return fr
    End Function

    Private Function BodyLabel(text As String, top As Integer) As Label
        Dim bodyFont As Font = Theme.FontBody
        Dim textW As Integer = CardW - Pad * 2
        Dim measured As Size = TextRenderer.MeasureText(
            If(text, ""), bodyFont, New Size(textW, 0),
            TextFormatFlags.WordBreak Or TextFormatFlags.TextBoxControl Or TextFormatFlags.NoPrefix)
        Return New Label With {
            .Text = text, .Font = bodyFont, .ForeColor = Theme.N700, .AutoSize = False,
            .Location = New Point(Pad, top), .Size = New Size(textW, Math.Max(20, measured.Height + 4)),
            .BackColor = Theme.Clear, .UseMnemonic = False
        }
    End Function

    ' Lays out the footer buttons right-aligned and sizes the form.
    Private Sub FinishFrame(fr As Frame, contentBottom As Integer, buttons As List(Of AppButton))
        Dim f As Form = fr.Form
        fr.FooterTop = contentBottom + Theme.S5
        Dim btnTop As Integer = fr.FooterTop + Theme.S4
        Dim x As Integer = CardW - Pad
        For i As Integer = buttons.Count - 1 To 0 Step -1
            Dim b = buttons(i)
            b.Width = Math.Max(96, b.PreferredWidth())
            x -= b.Width
            b.Location = New Point(x, btnTop)
            b.SurfaceColor = Theme.N25
            f.Controls.Add(b)
            x -= Theme.S2
        Next
        f.Height = btnTop + Theme.ControlH + Theme.S4
        fr.DwmRounded = ModalFrame.RoundCorners(f, Theme.RadiusXl)
        ModalFrame.Attach(f)
    End Sub

    Private Function MakeButton(text As String, result As DialogResult, kind As ButtonVariant) As AppButton
        Dim b = AppButton.Create(text, kind)
        b.DialogResult = result
        b.AlwaysShowFocus = True   ' the ring shows where Enter will go
        Return b
    End Function

    Private Function ShowFrame(f As Form) As DialogResult
        Try
            Dim owner As Form = Form.ActiveForm
            If owner Is Nothing OrElse owner Is f Then
                f.StartPosition = FormStartPosition.CenterScreen
                Return f.ShowDialog()
            End If
            Return f.ShowDialog(owner)
        Finally
            f.Dispose()
        End Try
    End Function

    ' =====================================================================
    '  Show  —  message or question (unchanged signature).
    ' =====================================================================
    Public Function Show(text As String,
                         Optional caption As String = "",
                         Optional buttons As MessageBoxButtons = MessageBoxButtons.OK,
                         Optional icon As MessageBoxIcon = MessageBoxIcon.None) As DialogResult

        If String.IsNullOrEmpty(caption) Then caption = DefaultCaption
        Dim look = ModalFrame.ToneOf(icon)
        Dim fr = BuildFrame(caption, look.tone, look.glyph)
        Dim f As Form = fr.Form
        Dim body = BodyLabel(text, fr.BodyTop)
        f.Controls.Add(body)

        Dim specs As New List(Of (txt As String, result As DialogResult, primary As Boolean))
        Select Case buttons
            Case MessageBoxButtons.OKCancel
                specs.Add(("Cancel", DialogResult.Cancel, False))
                specs.Add(("OK", DialogResult.OK, True))
            Case MessageBoxButtons.YesNo
                specs.Add(("No", DialogResult.No, False))
                specs.Add(("Yes", DialogResult.Yes, True))
            Case MessageBoxButtons.YesNoCancel
                specs.Add(("Cancel", DialogResult.Cancel, False))
                specs.Add(("No", DialogResult.No, False))
                specs.Add(("Yes", DialogResult.Yes, True))
            Case MessageBoxButtons.RetryCancel
                specs.Add(("Cancel", DialogResult.Cancel, False))
                specs.Add(("Retry", DialogResult.Retry, True))
            Case MessageBoxButtons.AbortRetryIgnore
                specs.Add(("Abort", DialogResult.Abort, False))
                specs.Add(("Ignore", DialogResult.Ignore, False))
                specs.Add(("Retry", DialogResult.Retry, True))
            Case Else
                specs.Add(("OK", DialogResult.OK, True))
        End Select

        Dim list As New List(Of AppButton)
        Dim primaryBtn As AppButton = Nothing
        For Each sp In specs
            Dim b = MakeButton(sp.txt, sp.result, If(sp.primary, ButtonVariant.Primary, ButtonVariant.Secondary))
            list.Add(b)
            If sp.primary Then primaryBtn = b
        Next
        FinishFrame(fr, body.Bottom, list)

        If primaryBtn IsNot Nothing Then f.AcceptButton = primaryBtn
        Dim escResult As DialogResult = If(buttons = MessageBoxButtons.OK, DialogResult.OK, DialogResult.Cancel)
        If buttons = MessageBoxButtons.YesNo Then escResult = DialogResult.No
        AddHandler f.KeyDown,
            Sub(s As Object, e As KeyEventArgs)
                If e.KeyCode = Keys.Escape Then
                    f.DialogResult = escResult
                    f.Close()
                End If
            End Sub
        AddHandler f.Shown, Sub() If primaryBtn IsNot Nothing Then primaryBtn.Focus()

        Return ShowFrame(f)
    End Function

    ' =====================================================================
    '  Confirm  —  a yes/no decision. danger:=True for destructive actions.
    '  Returns True only when the confirm button was chosen.
    ' =====================================================================
    Public Function Confirm(text As String,
                            Optional caption As String = "",
                            Optional confirmText As String = "Confirm",
                            Optional danger As Boolean = True,
                            Optional cancelText As String = "Cancel") As Boolean

        If String.IsNullOrEmpty(caption) Then caption = If(danger, "Are you sure?", DefaultCaption)
        Dim fr = BuildFrame(caption, If(danger, Tone.Danger, Tone.Info), If(danger, Icons.Warning, Icons.Info))
        Dim f As Form = fr.Form
        Dim body = BodyLabel(text, fr.BodyTop)
        f.Controls.Add(body)

        Dim cancelBtn = MakeButton(cancelText, DialogResult.Cancel, ButtonVariant.Secondary)
        Dim okBtn = MakeButton(confirmText, DialogResult.OK, If(danger, ButtonVariant.Danger, ButtonVariant.Primary))
        FinishFrame(fr, body.Bottom, New List(Of AppButton) From {cancelBtn, okBtn})

        f.CancelButton = cancelBtn
        If danger Then
            ' No AcceptButton: Enter presses whichever button has focus, and
            ' focus starts on Cancel, so a stray Enter never confirms.
            f.AcceptButton = Nothing
            AddHandler f.Shown, Sub()
                                    cancelBtn.Focus()
                                End Sub
        Else
            f.AcceptButton = okBtn
            AddHandler f.Shown, Sub() okBtn.Focus()
        End If

        Return ShowFrame(f) = DialogResult.OK
    End Function

    ' =====================================================================
    '  Prompt  —  single-line text input (the first three parameters are the
    '  original signature). Returns the entered text, or Nothing if the user
    '  cancels/closes. With requiredMessage, OK on a blank field shows that
    '  message under the field instead of closing.
    ' =====================================================================
    Public Function Prompt(message As String,
                           Optional caption As String = "",
                           Optional defaultValue As String = "",
                           Optional placeholder As String = "",
                           Optional okText As String = "OK",
                           Optional requiredMessage As String = Nothing) As String

        If String.IsNullOrEmpty(caption) Then caption = DefaultCaption
        Dim fr = BuildFrame(caption, Tone.Brand, Icons.Edit)
        Dim f As Form = fr.Form
        Dim body = BodyLabel(message, fr.BodyTop)
        f.Controls.Add(body)

        Dim field As New AppTextBox With {
            .Location = New Point(Pad - 3, body.Bottom + Theme.S2),
            .Width = CardW - Pad * 2 + 6,
            .Text = defaultValue,
            .Placeholder = placeholder
        }
        f.Controls.Add(field)
        AddHandler field.TextChanged, Sub() field.ErrorText = ""

        Dim cancelBtn = MakeButton("Cancel", DialogResult.Cancel, ButtonVariant.Secondary)
        Dim okBtn = MakeButton(okText, DialogResult.OK, ButtonVariant.Primary)
        ' The field reserves a helper line; the footer starts right under it.
        FinishFrame(fr, field.Bottom - Theme.S4, New List(Of AppButton) From {cancelBtn, okBtn})

        f.AcceptButton = okBtn
        f.CancelButton = cancelBtn
        AddHandler f.Shown,
            Sub()
                field.Field.Focus()
                field.Field.SelectAll()
            End Sub

        Dim text As String = Nothing
        AddHandler f.FormClosing,
            Sub(s As Object, ce As FormClosingEventArgs)
                If f.DialogResult = DialogResult.OK AndAlso requiredMessage IsNot Nothing AndAlso
                   field.Text.Trim() = "" Then
                    field.ErrorText = requiredMessage
                    field.Field.Focus()
                    ce.Cancel = True
                    Return
                End If
                text = field.Text
            End Sub
        Dim result = ShowFrame(f)
        Return If(result = DialogResult.OK, text, Nothing)
    End Function

End Module
