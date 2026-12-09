Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

' =============================================================================
'  PaymentMethodModal - add or edit a payment method with all its fields.
'
'  Replaces the single-line name-only prompt. A method affects both the till
'  and the accountant reports, so the form collects what decides how it
'  behaves: Name, Type (Cash / Reference / Cheque), Active, and an optional Note.
'  Cheque is offered only once migrations.sql section 17 has run.
'
'  Returns a filled Result on OK, or Nothing if cancelled. Name validation
'  stays with the caller, which owns the DB.
'
'  forRequest:=True is the cashier's version (Settings > Payment Methods >
'  Request New Method): no Active box - the admin decides that by approving -
'  and a required "why" that the admin reads before approving or rejecting.
' =============================================================================
Public Module PaymentMethodModal

    Private Const CARD_W As Integer = 460
    Private Const FIELD_H As Integer = 40

    Public Class Result
        Public Name As String = ""
        Public Type As String = "Reference"
        Public IsActive As Boolean = True
        Public Note As String = ""
        Public Reason As String = ""     ' forRequest only
    End Class

    ' Friend: ChequePromptModal draws with the same field, button and corners.
    Friend Function RoundedPath(rect As Rectangle, radius As Integer) As GraphicsPath
        Dim path As New GraphicsPath()
        Dim d As Integer = radius * 2
        path.AddArc(rect.X, rect.Y, d, d, 180, 90)
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90)
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90)
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90)
        path.CloseFigure()
        Return path
    End Function

    ' isEdit changes only the title. showTypeActive is False on an un-migrated
    ' database - then only the name is asked, like the old prompt.
    Public Function Prompt(isEdit As Boolean, showTypeActive As Boolean,
                           seed As Result, Optional forRequest As Boolean = False) As Result

        If seed Is Nothing Then seed = New Result()
        Dim out As Result = Nothing

        Dim title As String = If(forRequest, "Request a New Payment Method",
                                 If(isEdit, "Edit Payment Method", "Add Payment Method"))
        Dim dlg As New DialogShell(title, CARD_W, Tone.Brand, Icons.Card,
                                   If(forRequest, "An administrator approves it before it appears at the till", ""))
        Dim f As Form = dlg.Form
        Dim bw As Integer = dlg.BodyWidth

        Dim txtName As New AppTextBox With {.Label = "Name", .Location = New Point(0, 0), .Width = bw, .Text = seed.Name}
        dlg.Body.Controls.Add(txtName)
        Dim y As Integer = txtName.Bottom

        Dim rbCash As AppRadio = Nothing
        Dim rbRef As AppRadio = Nothing
        Dim rbCheque As AppRadio = Nothing
        Dim chkActive As AppCheckBox = Nothing
        Dim txtNote As AppTextBox = Nothing
        Dim txtReason As AppTextBox = Nothing

        If showTypeActive Then
            Dim lblType = DialogShell.FieldLabel("Type", 3, y)
            rbCash = New AppRadio With {
                .Text = "Cash  -  amount tendered, gives change",
                .Location = New Point(1, lblType.Bottom + Theme.S1), .Width = bw - 1}
            rbRef = New AppRadio With {
                .Text = "Reference  -  asks for a reference number",
                .Location = New Point(1, rbCash.Bottom + 2), .Width = bw - 1}
            dlg.Body.Controls.AddRange({lblType, rbCash, rbRef})
            Dim lastType As Control = rbRef
            If PaymentMethods.SupportsCheque() Then
                rbCheque = New AppRadio With {
                    .Text = "Cheque  -  asks for account name and check number",
                    .Location = New Point(1, rbRef.Bottom + 2), .Width = bw - 1}
                dlg.Body.Controls.Add(rbCheque)
                lastType = rbCheque
            End If
            rbCash.Checked = String.Equals(seed.Type, "Cash", StringComparison.OrdinalIgnoreCase)
            If rbCheque IsNot Nothing Then
                rbCheque.Checked = String.Equals(seed.Type, "Cheque", StringComparison.OrdinalIgnoreCase)
            End If
            rbRef.Checked = Not rbCash.Checked AndAlso Not (rbCheque IsNot Nothing AndAlso rbCheque.Checked)

            Dim noteTop As Integer
            If forRequest Then
                noteTop = lastType.Bottom + Theme.S3
            Else
                chkActive = New AppCheckBox With {
                    .Text = "Active  -  shown to the cashier at checkout",
                    .Location = New Point(1, lastType.Bottom + Theme.S2), .Width = bw - 1,
                    .Checked = seed.IsActive}
                dlg.Body.Controls.Add(chkActive)
                noteTop = chkActive.Bottom + Theme.S3
            End If

            txtNote = New AppTextBox With {
                .Label = If(forRequest, "Note for the till (optional, e.g. the GCash number)", "Note (optional)"),
                .Location = New Point(0, noteTop), .Width = bw, .Text = seed.Note}
            dlg.Body.Controls.Add(txtNote)
            y = txtNote.Bottom
        End If

        If forRequest Then
            txtReason = New AppTextBox With {
                .Label = "Why is it needed? *", .Location = New Point(0, y), .Width = bw,
                .Text = seed.Reason, .MaxLength = 255}
            dlg.Body.Controls.Add(txtReason)
            y = txtReason.Bottom
            AddHandler txtName.TextChanged, Sub() txtName.ErrorText = ""
            AddHandler txtReason.TextChanged, Sub() txtReason.ErrorText = ""
        End If

        dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
        Dim btnOk = dlg.AddButton(If(forRequest, "Send Request", "Save"), ButtonVariant.Primary)

        AddHandler btnOk.Click,
            Sub()
                Dim r As New Result With {.Name = txtName.Text.Trim()}
                If forRequest Then
                    ' Shown under the field it is about, not in a separate line.
                    If r.Name = "" OrElse r.Name.Length > 30 Then
                        txtName.ErrorText = "Enter a name of 1 to 30 characters."
                        txtName.Field.Focus()
                        Return
                    End If
                    If txtReason.Text.Trim() = "" Then
                        txtReason.ErrorText = "Say why it is needed - the administrator reads this."
                        txtReason.Field.Focus()
                        Return
                    End If
                    r.Reason = txtReason.Text.Trim()
                End If
                If showTypeActive Then
                    r.Type = If(rbCash IsNot Nothing AndAlso rbCash.Checked, "Cash",
                             If(rbCheque IsNot Nothing AndAlso rbCheque.Checked, "Cheque", "Reference"))
                    r.IsActive = chkActive Is Nothing OrElse chkActive.Checked
                    r.Note = If(txtNote Is Nothing, "", txtNote.Text.Trim())
                End If
                out = r
                f.Close()
            End Sub

        dlg.Finish(y)
        AddHandler f.Shown, Sub() txtName.Field.Focus()

        Try
            Dim owner As Form = Form.ActiveForm
            If owner Is Nothing OrElse owner Is f Then
                f.StartPosition = FormStartPosition.CenterScreen
                f.ShowDialog()
            Else
                f.ShowDialog(owner)
            End If
        Finally
            f.Dispose()
        End Try

        Return out
    End Function

    ' ── Field and button helpers still used by AdminApprovalModal ────────────
    ' (in the design-system style: N0 field, N400 border, Brand600 on focus).
    Friend Function MakeField(x As Integer, y As Integer, w As Integer, host As Form,
                              seedText As String) As TextBox
        Dim pnl As New Panel With {.Location = New Point(x, y), .Size = New Size(w, FIELD_H), .BackColor = Theme.N0}
        Dim txt As New TextBox With {
            .BorderStyle = BorderStyle.None, .Font = Theme.Regular(10.5F),
            .BackColor = Theme.N0, .ForeColor = Theme.N900, .Text = If(seedText, ""),
            .Location = New Point(12, (FIELD_H - 20) \ 2), .Width = w - 24
        }
        AddHandler pnl.Paint,
            Sub(s As Object, e As PaintEventArgs)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Dim rc As New Rectangle(0, 0, pnl.Width - 1, pnl.Height - 1)
                Using path As GraphicsPath = RoundedPath(rc, Theme.RadiusMd)
                    Using b As New SolidBrush(Theme.N0) : e.Graphics.FillPath(b, path) : End Using
                    Using pen As New Pen(If(txt.Focused, Theme.Brand600, Theme.N400), If(txt.Focused, 1.5F, 1.0F))
                        e.Graphics.DrawPath(pen, path)
                    End Using
                End Using
            End Sub
        AddHandler txt.GotFocus, Sub() pnl.Invalidate()
        AddHandler txt.LostFocus, Sub() pnl.Invalidate()
        pnl.Controls.Add(txt)
        host.Controls.Add(pnl)
        Return txt
    End Function

    Friend Function MakeButton(caption As String, isPrimary As Boolean, loc As Point, size As Size) As Button
        Dim b As New Button With {
            .Text = caption, .Size = size, .Location = loc, .FlatStyle = FlatStyle.Flat,
            .Font = Theme.Semibold(9.5F), .Cursor = Cursors.Hand,
            .BackColor = If(isPrimary, Theme.Brand600, Theme.N0),
            .ForeColor = If(isPrimary, Theme.White, Theme.N700)
        }
        b.FlatAppearance.BorderSize = 0
        Dim normalClr As Color = b.BackColor
        Dim hoverClr As Color = If(isPrimary, Theme.Brand700, Theme.N100)
        AddHandler b.Paint,
            Sub(s As Object, e As PaintEventArgs)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                g.PixelOffsetMode = PixelOffsetMode.HighQuality
                Using bg As New SolidBrush(Theme.N0) : g.FillBackground(bg, b.ClientRectangle) : End Using
                Dim rect = b.ClientRectangle : rect.Width -= 1 : rect.Height -= 1
                Using path As GraphicsPath = RoundedPath(rect, Theme.RadiusMd)
                    Using br As New SolidBrush(b.BackColor) : g.FillPath(br, path) : End Using
                    If Not isPrimary Then
                        Using pen As New Pen(Theme.N400, 1.0F) : g.DrawPath(pen, path) : End Using
                    End If
                End Using
                TextRenderer.DrawText(g, b.Text, b.Font, b.ClientRectangle, b.ForeColor,
                    TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End Sub
        AddHandler b.MouseEnter, Sub()
                                     Motion.FadeBack(b, hoverClr)
                                     b.Invalidate()
                                 End Sub
        AddHandler b.MouseLeave, Sub()
                                     Motion.FadeBack(b, normalClr)
                                     b.Invalidate()
                                 End Sub
        Return b
    End Function

End Module
