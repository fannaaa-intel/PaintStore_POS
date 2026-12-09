Imports System.Drawing
Imports System.Windows.Forms

' =============================================================================
'  AdminApprovalModal - "an Admin has to OK this, and you have to say why".
'
'  A cashier voiding their own completed sale is the classic way cash goes
'  missing: ring it up, keep the money, void it, and the stock comes back.
'  So a void now needs a written reason AND an Admin typing their own
'  username and password at the till. Both end up in the activity log.
' =============================================================================
Public Module AdminApprovalModal

    Public Class Result
        Public Reason As String = ""
        Public AdminId As Integer
        Public AdminName As String = ""
    End Class

    Private Const MinReason As Integer = 5

    ' Returns Nothing when cancelled.
    Public Function Show(title As String, intro As String, actionLabel As String) As Result
        Dim out As Result = Nothing

        ' Danger tone: this dialog guards voids and other money-moving overrides.
        Dim dlg As New DialogShell(title, 440, Tone.Danger, Icons.Lock)
        Dim f As Form = dlg.Form
        Dim bw As Integer = dlg.BodyWidth

        Dim lblIntro As New Label With {
            .Text = intro, .Font = Theme.FontBody, .ForeColor = Theme.N600,
            .AutoSize = False, .Size = New Size(bw, 40), .Location = New Point(0, 0),
            .BackColor = Theme.Clear, .UseMnemonic = False}
        Dim txtReason As New AppTextBox With {
            .Label = "Reason (required)", .Location = New Point(0, lblIntro.Bottom + Theme.S2), .Width = bw, .MaxLength = 200}
        Dim txtUser As New AppTextBox With {
            .Label = "Admin username", .Location = New Point(0, txtReason.Bottom + Theme.S1), .Width = bw, .MaxLength = 50}
        Dim txtPass As New AppTextBox With {
            .Label = "Admin password", .Location = New Point(0, txtUser.Bottom + Theme.S1), .Width = bw, .IsPassword = True}
        Dim lblErr As New Label With {
            .Text = "", .Font = Theme.FontBody, .ForeColor = Theme.Danger,
            .AutoSize = False, .Size = New Size(bw, 36), .Location = New Point(0, txtPass.Bottom + Theme.S1),
            .BackColor = Theme.Clear, .UseMnemonic = False}
        dlg.Body.Controls.AddRange({lblIntro, txtReason, txtUser, txtPass, lblErr})

        dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
        Dim btnOk As AppButton = dlg.AddButton(actionLabel, ButtonVariant.Primary)

        AddHandler btnOk.Click,
            Sub()
                Dim reason As String = txtReason.Text.Trim()
                If reason.Length < MinReason Then
                    lblErr.Text = "Type a short reason (at least " & MinReason & " letters)."
                    txtReason.Focus()
                    Return
                End If
                If txtUser.Text.Trim() = "" OrElse txtPass.Text = "" Then
                    lblErr.Text = "An Admin must type their username and password."
                    If txtUser.Text.Trim() = "" Then txtUser.Focus() Else txtPass.Focus()
                    Return
                End If

                f.Cursor = Cursors.WaitCursor
                btnOk.Enabled = False
                Dim chk = Credentials.Check(txtUser.Text, txtPass.Text, "Admin")
                btnOk.Enabled = True
                f.Cursor = Cursors.Default
                If Not chk.Ok Then
                    lblErr.Text = chk.Message
                    txtPass.Text = ""
                    txtPass.Focus()
                    ActivityLog.Record("APPROVAL_DENIED", "user", Nothing,
                                       title & " - admin check failed for '" & txtUser.Text.Trim() & "'")
                    Return
                End If
                out = New Result With {.Reason = reason, .AdminId = chk.UserId, .AdminName = chk.FullName}
                f.Close()
            End Sub

        dlg.Finish(lblErr.Bottom)
        AddHandler f.Shown, Sub() txtReason.Focus()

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

End Module
