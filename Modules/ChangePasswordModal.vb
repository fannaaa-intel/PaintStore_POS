Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

' =============================================================================
'  ChangePasswordModal - every password change in the app goes through here:
'  the forced one at sign-in and the voluntary one in Settings on all five
'  dashboards. Since the email update it is two steps: prove it is you
'  (password + account email), then type the code emailed to you.
'
'  (Original notes on the forced change follow.)
'
'  WHY THIS EXISTS
'  ---------------
'  An admin handling a reset request issues a temporary password and reads it
'  out over the counter (AdminUserPanelBuilder.IssueResetPassword). That
'  password has been spoken aloud, so it must not stay valid: the same action
'  sets users.must_change_password = 1, and this dialog is what clears it.
'
'  The login screen shows this once the password has been verified but BEFORE
'  the session is established and a dashboard opens, so a temporary password
'  cannot be used to reach any part of the app.
'
'  NOT DISMISSABLE
'  ---------------
'  Escape does not close it and there is no quiet way out. The only two exits
'  are setting a new password or abandoning the sign-in, because "later" would
'  leave the spoken-aloud password working - exactly what the flag exists to
'  prevent.
'
'  SCHEMA TOLERANCE
'  ----------------
'  Like the rest of the approval feature this is inert on an un-migrated
'  database: AccountRequests.MustChangePassword returns False when the column
'  is absent, so LogIn never reaches this dialog and behaviour is unchanged.
' =============================================================================
Public Module ChangePasswordModal

    ' Same frame as AppModal: white card, Elev3 rounded corners, a scrim
    ' over the app, a footer band with the buttons.
    Private ReadOnly CardBg As Color = Theme.White
    Private ReadOnly ErrClr As Color = Theme.DangerText
    Private ReadOnly OkClr As Color = Theme.SuccessText

    Private Const CARD_W As Integer = 460
    Private Const PAD As Integer = 28

    ' =========================================================================
    '  FORCED - shown by LogIn when must_change_password is set.
    '
    '  Returns True when a new password was set and stored; False when the user
    '  gave up, in which case the caller must abandon the sign-in.
    ' =========================================================================
    Public Function Prompt(userId As Integer, fullName As String) As Boolean
        Return Run(userId, fullName, forced:=True)
    End Function

    ' =========================================================================
    '  VOLUNTARY - Settings > My Account > Change Password, on every dashboard.
    '
    '  Returns True when the password was changed.
    ' =========================================================================
    Public Function PromptVoluntary(userId As Integer, fullName As String) As Boolean
        Return Run(userId, fullName, forced:=False)
    End Function

    ' =========================================================================
    '  TWO-STEP FLOW
    '
    '  Step 1  Prove who you are: current password (voluntary only - the forced
    '          dialog follows a sign-in that just checked it) AND the email on
    '          the account. A code is emailed there.
    '  Step 2  Type the code, then the new password twice.
    '
    '  Someone who knows the password but not the mailbox cannot get past step
    '  2, so a leaked password is no longer enough to take an account over.
    '
    '  FALLBACKS
    '  - Database without the email column / code table: the original one-step
    '    change, so an un-migrated database keeps working.
    '  - Forced change on an account with no email on file: one-step as well.
    '    The admin just handed over a temporary password in person, and
    '    refusing here would lock the person out of their own first sign-in.
    '  - Voluntary change with no email on file: refused, with the fix spelled
    '    out, because skipping the code there would defeat the whole point.
    ' =========================================================================
    Private Function Run(userId As Integer, fullName As String, forced As Boolean) As Boolean
        Dim twoStep As Boolean = AccountRequests.HasEmailColumn() AndAlso PasswordOtp.HasOtpTable()
        If Not twoStep Then Return ShowSingleStep(userId, fullName, forced)

        Dim email As String = AccountRequests.GetEmail(userId)
        If email = "" Then
            If forced Then Return ShowSingleStep(userId, fullName, forced)
            AppModal.Show("Your account has no email address yet, so a verification " &
                          "code cannot be sent." & vbCrLf & vbCrLf &
                          "Ask the administrator to add your email in User Management " &
                          "(Edit user), then try again.",
                          "Change Password", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return False
        End If

        If Not ShowVerifyStep(userId, fullName, email, forced) Then Return False
        Return ShowCodeStep(userId, fullName, email, forced)
    End Function

    ' ── STEP 1: current password + email ─────────────────────────────────────
    Private Function ShowVerifyStep(userId As Integer, fullName As String,
                                    email As String, forced As Boolean) As Boolean
        Dim passed As Boolean = False
        Dim f As Form = NewCard()

        Dim intro As String = If(forced,
            NameFor(fullName) & " was issued by an administrator, so it has to be replaced. " &
            "Type the email on your account and we will send you a 6-digit code.",
            "Step 1 of 2. Confirm it is you: type your current password and the email " &
            "on your account. We will send a 6-digit code to that email.")
        Dim y As Integer = AddHeader(f, If(forced, "Choose a new password", "Change your password"), intro,
                                     stepIndex:=0)

        Dim txtCurrent As TextBox = Nothing
        If Not forced Then
            y = AddLabel(f, "Current password", y + 14)
            txtCurrent = MakeField(PAD, y + 4, CARD_W - PAD * 2, f)
            y = txtCurrent.Parent.Bottom
        End If

        y = AddLabel(f, "Email on your account", y + 12)
        Dim txtEmail As TextBox = MakeField(PAD, y + 4, CARD_W - PAD * 2, f, masked:=False)
        y = txtEmail.Parent.Bottom

        Dim lblErr As Label = AddError(f, y + 8)
        Dim btnSend As Button = Nothing, btnCancel As Button = Nothing
        FinishCard(f, lblErr.Bottom + 10, "Send code", If(forced, "Sign out", "Cancel"), btnSend, btnCancel)

        AddHandler btnCancel.Click, Sub() f.Close()
        AddHandler btnSend.Click,
            Sub()
                lblErr.Text = ""
                If Not forced AndAlso
                   Not AccountRequests.VerifyCurrentPassword(userId, txtCurrent.Text) Then
                    lblErr.Text = "That is not your current password."
                    txtCurrent.Focus() : txtCurrent.SelectAll()
                    Return
                End If
                ' The typed address must match the one on file. Saying which
                ' address IS on file would hand it to whoever is at the till.
                If Not String.Equals(txtEmail.Text.Trim(), email, StringComparison.OrdinalIgnoreCase) Then
                    lblErr.Text = "That is not the email on this account."
                    txtEmail.Focus() : txtEmail.SelectAll()
                    Return
                End If

                CType(btnSend, AppButton).IsLoading = True
                Dim err As String = SendCode(f, userId, fullName, email)
                CType(btnSend, AppButton).IsLoading = False
                If err <> "" Then
                    lblErr.Text = err
                    Return
                End If
                passed = True
                f.Close()
            End Sub

        f.AcceptButton = btnSend
        AddHandler f.Shown, Sub() If forced Then txtEmail.Focus() Else txtCurrent.Focus()
        ShowCard(f, dismissable:=Not forced)
        Return passed
    End Function

    ' ── STEP 2: code + new password ──────────────────────────────────────────
    Private Function ShowCodeStep(userId As Integer, fullName As String,
                                  email As String, forced As Boolean) As Boolean
        Dim succeeded As Boolean = False
        Dim f As Form = NewCard()

        Dim y As Integer = AddHeader(f, "Enter the code",
            "Step 2 of 2. We sent a 6-digit code to " & PasswordOtp.MaskEmail(email) &
            ". It expires in " & PasswordOtp.CodeMinutes.ToString() & " minutes. " &
            "Check Spam if it is not in the inbox.", stepIndex:=1)

        y = AddLabel(f, "6-digit code", y + 14)
        Dim txtCode As TextBox = MakeField(PAD, y + 4, CARD_W - PAD * 2, f, masked:=False)
        txtCode.MaxLength = 6

        ' Resend sits beside the code label, where the eye already is when the
        ' email does not arrive. Disabled for a minute after each send so an
        ' impatient double-click does not fire off a pile of emails.
        Dim lnkResend As New LinkLabel With {
            .Text = "Resend code",
            .Font = Theme.Semibold(8.5F),
            .AutoSize = True,
            .LinkBehavior = LinkBehavior.HoverUnderline,
            .LinkColor = Theme.Brand700,
            .ActiveLinkColor = Theme.Brand800,
            .DisabledLinkColor = Theme.N500,
            .BackColor = Theme.Clear
        }
        f.Controls.Add(lnkResend)
        lnkResend.Location = New Point(CARD_W - PAD - lnkResend.PreferredWidth, y)
        y = txtCode.Parent.Bottom

        y = AddLabel(f, "New password", y + 12)
        Dim txtNew As TextBox = MakeField(PAD, y + 4, CARD_W - PAD * 2, f)
        y = AddLabel(f, "Confirm new password", txtNew.Parent.Bottom + 12)
        Dim txtConfirm As TextBox = MakeField(PAD, y + 4, CARD_W - PAD * 2, f)

        Dim lblErr As Label = AddError(f, txtConfirm.Parent.Bottom + 8)
        Dim btnSave As Button = Nothing, btnCancel As Button = Nothing
        FinishCard(f, lblErr.Bottom + 10, "Set password", If(forced, "Sign out", "Cancel"), btnSave, btnCancel)

        Dim cooldown As New Timer With {.Interval = 1000}
        Dim secondsLeft As Integer = PasswordOtp.ResendSeconds
        Dim startCooldown As Action =
            Sub()
                secondsLeft = PasswordOtp.ResendSeconds
                lnkResend.Enabled = False
                lnkResend.Text = "Resend in " & secondsLeft.ToString() & "s"
                cooldown.Start()
            End Sub
        AddHandler cooldown.Tick,
            Sub()
                secondsLeft -= 1
                If secondsLeft <= 0 Then
                    cooldown.Stop()
                    lnkResend.Enabled = True
                    lnkResend.Text = "Resend code"
                Else
                    lnkResend.Text = "Resend in " & secondsLeft.ToString() & "s"
                End If
                lnkResend.Left = CARD_W - PAD - lnkResend.PreferredWidth
            End Sub
        startCooldown()

        AddHandler lnkResend.LinkClicked,
            Sub()
                Dim err As String = SendCode(f, userId, fullName, email)
                lblErr.ForeColor = If(err = "", OkClr, ErrClr)
                lblErr.Text = If(err = "", "A new code was sent. Earlier codes no longer work.", err)
                If err = "" Then startCooldown()
                txtCode.Focus()
            End Sub

        AddHandler btnCancel.Click, Sub() f.Close()
        AddHandler btnSave.Click,
            Sub()
                lblErr.ForeColor = ErrClr
                lblErr.Text = ""

                ' Check the password rules before spending a code attempt on it.
                Dim pw As String = txtNew.Text
                Dim err As String = AccountRequests.ValidatePassword(pw)
                If err = "" AndAlso pw <> txtConfirm.Text Then err = "Passwords do not match."
                If err = "" AndAlso AccountRequests.VerifyCurrentPassword(userId, pw) Then
                    err = "The new password must be different from the current one."
                End If
                If err <> "" Then
                    lblErr.Text = err
                    txtNew.Focus() : txtNew.SelectAll()
                    Return
                End If

                Dim codeErr As String = PasswordOtp.Verify(userId, txtCode.Text)
                If codeErr <> "" Then
                    lblErr.Text = codeErr
                    txtCode.Focus() : txtCode.SelectAll()
                    Return
                End If

                Dim dbErr As String = AccountRequests.SetPassword(userId, pw)
                If dbErr <> "" Then
                    lblErr.Text = dbErr
                    Return
                End If
                succeeded = True
                f.Close()
            End Sub

        f.AcceptButton = btnSave
        AddHandler f.Shown, Sub() txtCode.Focus()
        AddHandler f.FormClosed, Sub() cooldown.Dispose()
        ShowCard(f, dismissable:=Not forced)

        If succeeded AndAlso Not forced Then
            ActivityLog.Record("PASSWORD_CHANGE", "user", userId, "Changed own password (email verified)")
        End If
        Return succeeded
    End Function

    ' Sends a code with a wait cursor - the SMTP round trip takes a second or two.
    Private Function SendCode(f As Form, userId As Integer, fullName As String, email As String) As String
        Dim old As Cursor = f.Cursor
        f.Cursor = Cursors.WaitCursor
        f.UseWaitCursor = True
        Application.DoEvents()
        Try
            Return PasswordOtp.Issue(userId, fullName, email)
        Finally
            f.UseWaitCursor = False
            f.Cursor = old
        End Try
    End Function

    ' ── ONE-STEP (the original dialog, used by the fallbacks above) ──────────
    Private Function ShowSingleStep(userId As Integer, fullName As String, forced As Boolean) As Boolean
        Dim succeeded As Boolean = False
        Dim f As Form = NewCard()

        Dim y As Integer = AddHeader(f,
            If(forced, "Choose a new password", "Change your password"),
            If(forced,
               NameFor(fullName) & " was issued by an administrator, so it has to be " &
               "replaced before you can continue.",
               "Enter your current password, then choose a new one. You stay " &
               "signed in afterwards."))

        Dim txtCurrent As TextBox = Nothing
        If Not forced Then
            y = AddLabel(f, "Current password", y + 14)
            txtCurrent = MakeField(PAD, y + 4, CARD_W - PAD * 2, f)
            y = txtCurrent.Parent.Bottom + 2
        End If
        y = AddLabel(f, "New password", y + 14)
        Dim txtNew As TextBox = MakeField(PAD, y + 4, CARD_W - PAD * 2, f)
        y = AddLabel(f, "Confirm new password", txtNew.Parent.Bottom + 12)
        Dim txtConfirm As TextBox = MakeField(PAD, y + 4, CARD_W - PAD * 2, f)

        Dim lblErr As Label = AddError(f, txtConfirm.Parent.Bottom + 8)
        Dim btnSave As Button = Nothing, btnCancel As Button = Nothing
        FinishCard(f, lblErr.Bottom + 10, "Set password", If(forced, "Sign out", "Cancel"), btnSave, btnCancel)

        AddHandler btnCancel.Click, Sub() f.Close()
        AddHandler btnSave.Click,
            Sub()
                Dim pw As String = txtNew.Text
                If Not forced Then
                    If Not AccountRequests.VerifyCurrentPassword(userId, txtCurrent.Text) Then
                        lblErr.Text = "That is not your current password."
                        txtCurrent.Focus() : txtCurrent.SelectAll()
                        Return
                    End If
                    If pw = txtCurrent.Text Then
                        lblErr.Text = "The new password must be different from the current one."
                        txtNew.Focus() : txtNew.SelectAll()
                        Return
                    End If
                End If
                Dim err As String = AccountRequests.ValidatePassword(pw)
                If err = "" AndAlso pw <> txtConfirm.Text Then err = "Passwords do not match."
                If err <> "" Then
                    lblErr.Text = err
                    txtNew.Focus() : txtNew.SelectAll()
                    Return
                End If
                Dim dbErr As String = AccountRequests.SetPassword(userId, pw)
                If dbErr <> "" Then
                    lblErr.Text = dbErr
                    Return
                End If
                succeeded = True
                f.Close()
            End Sub

        f.AcceptButton = btnSave
        AddHandler f.Shown, Sub() If forced Then txtNew.Focus() Else txtCurrent.Focus()
        ShowCard(f, dismissable:=Not forced)

        If succeeded AndAlso Not forced Then
            ActivityLog.Record("PASSWORD_CHANGE", "user", userId, "Changed own password")
        End If
        Return succeeded
    End Function

    ' ── CARD BUILDING BLOCKS (shared by all three dialogs) ───────────────────
    Private Function NameFor(fullName As String) As String
        ' Names the account: a shared till may have had someone else's name in
        ' the username box a moment ago.
        Return If(String.IsNullOrWhiteSpace(fullName),
                  "Your password", fullName.Trim() & "’s password")
    End Function

    Private Function NewCard() As Form
        Return New Form With {
            .FormBorderStyle = FormBorderStyle.None,
            .StartPosition = FormStartPosition.CenterParent,
            .BackColor = CardBg,
            .ShowInTaskbar = False,
            .Width = CARD_W,
            .KeyPreview = True
        }
    End Function

    ' Optional stepper (two-step flow), title + wrapped intro. Returns the y
    ' below the intro.
    Private Function AddHeader(f As Form, title As String, intro As String,
                               Optional stepIndex As Integer = -1) As Integer
        Dim top As Integer = PAD
        If stepIndex >= 0 Then
            Dim st As New Stepper With {
                .Location = New Point(PAD - 4, PAD - 10),
                .Width = CARD_W - PAD * 2 + 8,
                .Steps = {"Verify it's you", "Code & new password"}
            }
            st.SetCurrent(stepIndex)
            f.Controls.Add(st)
            top = st.Bottom + 6
        End If
        Dim lblTitle As New Label With {
            .Text = title,
            .Font = Theme.SemiboldBold(13.0F),
            .ForeColor = Theme.N900,
            .AutoSize = False,
            .Location = New Point(PAD - 1, top),
            .Size = New Size(CARD_W - PAD * 2, 28),
            .BackColor = Theme.Clear
        }
        Dim bodyFont As Font = Theme.Regular(9.5F)
        Dim measured As Size = TextRenderer.MeasureText(
            intro, bodyFont, New Size(CARD_W - PAD * 2, 0),
            TextFormatFlags.WordBreak Or TextFormatFlags.TextBoxControl)
        Dim lblBody As New Label With {
            .Text = intro,
            .Font = bodyFont,
            .ForeColor = Theme.N600,
            .AutoSize = False,
            .UseMnemonic = False,
            .Location = New Point(PAD, lblTitle.Bottom + 4),
            .Size = New Size(CARD_W - PAD * 2, Math.Max(20, measured.Height + 4)),
            .BackColor = Theme.Clear
        }
        f.Controls.AddRange({lblTitle, lblBody})
        Return lblBody.Bottom
    End Function

    ' A field caption at y (the same style as AppTextBox labels). Returns its bottom.
    Private Function AddLabel(f As Form, text As String, y As Integer) As Integer
        Dim lbl As New Label With {
            .Text = text,
            .Font = Theme.Semibold(8.5F),
            .ForeColor = Theme.N700,
            .AutoSize = True,
            .Location = New Point(PAD, y),
            .BackColor = Theme.Clear
        }
        f.Controls.Add(lbl)
        Return lbl.Bottom
    End Function

    ' Fixed two-line height so the card never resizes as the message changes.
    Private Function AddError(f As Form, y As Integer) As Label
        Dim lblErr As New Label With {
            .Text = "",
            .Font = Theme.Regular(9.0F),
            .ForeColor = ErrClr,
            .AutoSize = False,
            .Location = New Point(PAD, y),
            .Size = New Size(CARD_W - PAD * 2, 32),
            .BackColor = Theme.Clear
        }
        f.Controls.Add(lblErr)
        Return lblErr
    End Function

    ' Footer band with the buttons, rounded corners and final height.
    Private Sub FinishCard(f As Form, dividerY As Integer, okText As String, cancelText As String,
                           ByRef btnOk As Button, ByRef btnCancel As Button)
        Dim footerH As Integer = Theme.S4 * 2 + Theme.ControlH
        Dim cardH As Integer = dividerY + footerH

        Dim ok = AppButton.Create(okText, ButtonVariant.Primary)
        Dim cancel = AppButton.Create(cancelText, ButtonVariant.Secondary)
        ok.AlwaysShowFocus = True
        cancel.AlwaysShowFocus = True
        ok.Width = Math.Max(ok.Width, 130)
        ok.Location = New Point(CARD_W - PAD - ok.Width, dividerY + (footerH - ok.Height) \ 2)
        cancel.Location = New Point(ok.Left - Theme.S2 - cancel.Width, ok.Top)
        ok.SurfaceColor = Theme.N25
        cancel.SurfaceColor = Theme.N25
        f.Controls.AddRange({ok, cancel})
        btnOk = ok
        btnCancel = cancel
        f.Height = cardH

        Dim drawOutline As Boolean = Not ModalFrame.RoundCorners(f)
        AddHandler f.Paint,
            Sub(s As Object, e As PaintEventArgs)
                Dim g = e.Graphics
                Using br As New SolidBrush(Theme.N25)
                    g.FillRectangle(br, 0, dividerY, f.Width, f.Height - dividerY)
                End Using
                Using pen As New Pen(Theme.N200, 1.0F)
                    g.DrawLine(pen, 0, dividerY, f.Width, dividerY)
                End Using
                If drawOutline Then ModalFrame.DrawOutline(g, f, dwmRounded:=False)
            End Sub
        ModalFrame.Attach(f)
    End Sub

    ' Forced dialogs ignore Escape - "later" would leave a spoken-aloud
    ' temporary password working, which is exactly what the flag prevents.
    Private Sub ShowCard(f As Form, dismissable As Boolean)
        AddHandler f.KeyDown,
            Sub(s As Object, e As KeyEventArgs)
                If e.KeyCode <> Keys.Escape Then Return
                e.Handled = True
                If dismissable Then f.Close()
            End Sub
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
    End Sub

    ' An AppTextBox (masked fields get the eye toggle). Returns its inner
    ' TextBox; the field itself is the TextBox's Parent, so callers stack by
    ' .Parent.Bottom. masked:=False gives a plain field (email, code).
    Private Function MakeField(x As Integer, y As Integer, w As Integer, host As Form,
                               Optional masked As Boolean = True) As TextBox
        Dim fld As New AppTextBox With {
            .Location = New Point(x - 3, y),
            .Width = w + 6,
            .IsPassword = masked
        }
        host.Controls.Add(fld)
        ' The field reserves a message row below the box; this dialog has its
        ' own error line, so the next caption sits closer.
        fld.Height = Theme.ControlH + 4
        Return fld.Field
    End Function

End Module
