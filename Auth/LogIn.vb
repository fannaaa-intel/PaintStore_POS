Imports MySql.Data.MySqlClient
Public Class LogIn
    Inherits System.Windows.Forms.Form

    ' ===== LAYOUT =====
    ' A full-window, two-column page: LoginCanvas (the paint artwork) on the
    ' left, the form on white on the right.
    Private Const FormW As Integer = 376             ' fields and button
    Private Const RightMin As Integer = 470          ' narrowest right column

    Private _canvas As LoginCanvas
    Private _right As Panel
    Private _form As Panel                           ' centred in _right
    Private _clock As Label
    Private _btnClose As AppButton

    Private _fldUser As AppTextBox
    Private _fldPass As AppTextBox
    Private txtUser As TextBox              ' the fields' inner TextBoxes
    Private txtPass As TextBox
    Private _btnLogin As AppButton

    ' The stroke under "Welcome back": painted in once, then it takes the
    ' colour of the last ink drop that landed on the left.
    Private _lineAt As PointF
    Private _lineP As Double
    Private _lineClr As Color = PaintArt.Teal
    Private _lineFrom As Color = PaintArt.Teal
    Private _lineTo As Color = PaintArt.Teal

    Private Sub LogIn_Load(sender As Object, e As EventArgs) Handles MyBase.Load
        LiteralAmpersands.Install()
        Me.FormBorderStyle = FormBorderStyle.None
        Me.WindowState = FormWindowState.Maximized
        Me.DoubleBuffered = True
        Me.BackColor = Theme.White

        BuildColumns()
        LayoutColumns()
        AddHandler Me.Resize, Sub() LayoutColumns()

        ' Typing is possible at once; the artwork never holds the form back.
        AddHandler Me.Shown,
            Sub()
                txtUser.Focus()
                _canvas.Start()
                Motion.Run(700, Sub(t) SetLine(t, _lineClr), owner:=_form, key:="line")
                ' From here on, moving between the fields lets a drop fall.
                AddHandler txtUser.GotFocus, Sub() _canvas.Nudge()
                AddHandler txtPass.GotFocus, Sub() _canvas.Nudge()
            End Sub
        ' After a git pull the code can be newer than this laptop's database.
        AddHandler Me.Shown, Sub() SchemaCheck.WarnIfOutdated()
        ' Pictures that only this laptop has go into the database, so every
        ' laptop on the network can show them (background, quiet).
        AddHandler Me.Shown, Sub() SharedImages.UploadMissingInBackground()
    End Sub

    ' ===== COLUMNS =====
    Private Sub BuildColumns()
        ' Same name the receipts print (Admin > Store Settings; default
        ' "Paint Center").
        Dim storeName As String = StoreSettings.DEF_NAME
        Try
            storeName = StoreSettings.StoreName
        Catch
        End Try
        _canvas = New LoginCanvas With {.StoreName = storeName}
        ' The stroke under "Welcome back" blends with the can and the headline:
        ' same colour, same progress, same frame.
        AddHandler _canvas.ColorSpreading,
            Sub(clr As Color, progress As Double)
                If clr <> _lineTo Then
                    _lineFrom = _lineClr
                    _lineTo = clr
                End If
                SetLine(_lineP, Theme.Mix(_lineFrom, _lineTo, progress))
            End Sub
        Me.Controls.Add(_canvas)

        _right = New Panel With {.BackColor = Theme.White}
        Me.Controls.Add(_right)
        ' Faint paint strokes in the empty lower-right corner, sized to stay
        ' clear of the centred date and time.
        AddHandler _right.Paint,
            Sub(s As Object, pe As PaintEventArgs)
                Dim scale As Single = Math.Min(0.72F, (_right.Width / 2.0F - 112) / 345.0F)
                If scale < 0.2F Then Return
                PaintArt.DrawCluster(pe.Graphics, New PointF(_right.Width + 8, _right.Height + 6),
                                     scale, True, False, 0, Theme.White, 0.72)
            End Sub
        AddHandler _right.Resize, Sub() _right.Invalidate()
        _form = New BufferedPanel With {.BackColor = Theme.White}
        _right.Controls.Add(_form)
        BuildForm(_form)

        ' Date and time, bottom of the form column.
        _clock = New Label With {
            .Font = Theme.Regular(9), .ForeColor = Theme.N600, .BackColor = Theme.Clear,
            .AutoSize = False, .Height = 20, .TextAlign = ContentAlignment.MiddleCenter
        }
        _right.Controls.Add(_clock)
        Dim tick As New Timer With {.Interval = 1000}
        Dim showTime As Action =
            Sub()
                Dim s As String = DateTime.Now.ToString("dddd, MMMM d") & "   ·   " & DateTime.Now.ToString("h:mm tt")
                If _clock.Text <> s Then _clock.Text = s
            End Sub
        showTime()
        AddHandler tick.Tick, Sub() showTime()
        tick.Start()
        AddHandler Me.FormClosed, Sub() tick.Dispose()

        _btnClose = AppButton.IconOnly(Icons.Close, "Exit", ButtonVariant.Ghost,
                                       Sub() Application.Exit(), 32)
        _btnClose.TabStop = False
        _right.Controls.Add(_btnClose)
    End Sub

    ' Left column about 56% of the window; the form column never gets narrower
    ' than RightMin.
    Private Sub LayoutColumns()
        If _right Is Nothing OrElse Me.ClientSize.Width < 200 OrElse Me.ClientSize.Height < 200 Then Return
        Dim w As Integer = Me.ClientSize.Width, h As Integer = Me.ClientSize.Height
        Dim split As Integer = Math.Max(0, Math.Min(CInt(w * 0.56), w - RightMin))
        _canvas.Bounds = New Rectangle(0, 0, split, h)
        _right.Bounds = New Rectangle(split, 0, w - split, h)
        ' A touch above the middle, where the eye expects it.
        _form.Location = New Point((_right.Width - _form.Width) \ 2, Math.Max(48, (h - _form.Height) \ 2 - 14))
        ' Centred under the button and the "No account?" line.
        _clock.SetBounds(_form.Left, h - 44, _form.Width, 20)
        _btnClose.Location = New Point(_right.Width - 48, 16)
    End Sub

    Private Sub SetLine(p As Double, clr As Color)
        _lineP = p
        _lineClr = clr
        If _form Is Nothing OrElse _form.IsDisposed Then Return
        _form.Invalidate(New Rectangle(CInt(_lineAt.X) - 2, CInt(_lineAt.Y) - 2, 110, 12), False)
    End Sub

    ' ===== FORM =====
    Private Sub BuildForm(host As Panel)
        ' The fields draw a 3 px focus glow outside their box, so the form
        ' panel is that much wider on each side.
        Dim padL As Integer = 4
        Dim fieldW As Integer = FormW
        host.Width = FormW + padL * 2
        Dim curY As Integer = 0

        Dim lblWelcome As New Label With {
            .Text = "Welcome back",
            .Font = Theme.SemiboldBold(24),
            .ForeColor = Theme.N900,
            .AutoSize = True,
            .BackColor = Theme.White,
            .Location = New Point(padL - 6, curY)
        }
        host.Controls.Add(lblWelcome)
        _lineAt = New PointF(padL, lblWelcome.Top + lblWelcome.PreferredHeight + 3)
        AddHandler host.Paint,
            Sub(s As Object, pe As PaintEventArgs)
                If _lineP <= 0.02 Then Return
                Surface.HighQuality(pe.Graphics)
                PaintArt.DrawUnderline(pe.Graphics, _lineAt, CSng(88 * _lineP), _lineClr)
            End Sub
        curY = CInt(_lineAt.Y) + 18

        Dim lblWelcomeSub As New Label With {
            .Text = Fmt.Greeting() & ". Log in to continue to your dashboard.",
            .Font = Theme.Regular(10),
            .ForeColor = Theme.N600,
            .AutoSize = True,
            .BackColor = Theme.White,
            .Location = New Point(padL - 3, curY)
        }
        host.Controls.Add(lblWelcomeSub)
        curY += 44

        ' ===== USERNAME =====
        _fldUser = New AppTextBox With {
            .Label = "Username", .Placeholder = "e.g. jdelacruz", .Glyph = Icons.Contact, .FieldHeight = 44,
            .Width = fieldW + 6, .Location = New Point(padL - 3, curY)
        }
        host.Controls.Add(_fldUser)
        txtUser = _fldUser.Field
        curY += _fldUser.Height + 8

        ' ===== PASSWORD (eye toggle is part of the field) =====
        _fldPass = New AppTextBox With {
            .Label = "Password", .Placeholder = "Enter your password", .Glyph = Icons.Lock,
            .FieldHeight = 44, .IsPassword = True, .Width = fieldW + 6, .Location = New Point(padL - 3, curY)
        }
        host.Controls.Add(_fldPass)
        txtPass = _fldPass.Field

        ' ===== FORGOT (right end of the Password label row) =====
        Dim lnkForgot As New LinkLabel With {
            .Text = "Forgot password?",
            .Font = Theme.Semibold(8.5F),
            .AutoSize = True,
            .BackColor = Theme.White,
            .LinkBehavior = LinkBehavior.HoverUnderline,
            .LinkColor = Theme.Brand700,
            .ActiveLinkColor = Theme.Brand800
        }
        host.Controls.Add(lnkForgot)
        ' Kept inside the 18 px label row so it never covers the field's border.
        lnkForgot.AutoSize = False
        lnkForgot.Size = New Size(lnkForgot.PreferredWidth, 18)
        lnkForgot.Location = New Point(padL + fieldW - lnkForgot.Width, curY)
        lnkForgot.BringToFront()
        AddHandler lnkForgot.LinkClicked, Sub() ShowForgotPassword()
        curY += _fldPass.Height + 14

        ' Inline errors clear as soon as the person types again.
        AddHandler txtUser.TextChanged, Sub() _fldUser.ErrorText = ""
        AddHandler txtPass.TextChanged, Sub() _fldPass.ErrorText = ""

        ' Caps Lock warning under the password: the commonest reason a correct
        ' password "fails", and each failure counts toward the lockout.
        Dim updateCaps As Action =
            Sub() _fldPass.Helper = If(txtPass.Focused AndAlso Control.IsKeyLocked(Keys.CapsLock),
                                       "Caps Lock is on", "")
        AddHandler txtPass.GotFocus, Sub() updateCaps()
        AddHandler txtPass.Leave, Sub() _fldPass.Helper = ""
        AddHandler txtPass.KeyUp, Sub() updateCaps()

        ' ===== LOG IN BUTTON (spinner while signing in) =====
        _btnLogin = AppButton.Create("Log In", ButtonVariant.Primary, "", AddressOf HandleLogin, AppButtonSize.Lg)
        _btnLogin.Width = fieldW
        _btnLogin.Location = New Point(padL, curY)
        _btnLogin.LoadingText = "Logging in..."
        host.Controls.Add(_btnLogin)

        ' Enter submits the form from either field instead of forcing a click.
        Me.AcceptButton = _btnLogin
        curY += _btnLogin.Height + 22

        ' ===== NO SELF SIGN-UP =====
        ' Accounts are created only by an administrator, who also records the
        ' person's email. Say so here, so nobody hunts for a sign-up link.
        Dim lblNoAccount As New Label With {
            .Text = "No account? Ask your administrator to create one.",
            .Font = Theme.Regular(9),
            .ForeColor = Theme.N600,
            .AutoSize = True,
            .BackColor = Theme.Clear
        }
        host.Controls.Add(lblNoAccount)
        lblNoAccount.Location = New Point(padL + (fieldW - lblNoAccount.PreferredWidth) \ 2, curY)
        host.Height = curY + 24

        _fldUser.TabIndex = 0
        _fldPass.TabIndex = 1
        _btnLogin.TabIndex = 2
        lnkForgot.TabIndex = 3
    End Sub

    ' ===== LOGIN LOGIC ===== (unchanged from original)
    Private Sub HandleLogin(sender As Object, e As EventArgs)
        ' Guard against a second submit while the first is still in flight — the
        ' Enter key repeats happily and each press opened its own connection.
        If _btnLogin IsNot Nothing AndAlso _btnLogin.IsLoading Then Return

        Dim username = txtUser.Text.Trim()
        ' The password is deliberately NOT trimmed: leading/trailing spaces are
        ' legal characters, and trimming here rejected passwords that SignUp had
        ' hashed untrimmed.
        Dim password = txtPass.Text
        If username.Equals("e.g. jdelacruz", StringComparison.OrdinalIgnoreCase) Then username = ""
        If password = "Enter your password" Then password = ""

        If username = "" OrElse password = "" Then
            ' Said under the empty field(s) rather than in a pop-up.
            If username = "" Then _fldUser.ErrorText = "Enter your username."
            If password = "" Then _fldPass.ErrorText = "Enter your password."
            ' Put the caret where the missing value belongs.
            If username = "" Then txtUser.Focus() Else txtPass.Focus()
            Return
        End If

        ' Refuse while this username is in its cooling-off period. Checked before
        ' the connection is opened so a locked-out attacker cannot even make the
        ' app do work, and before any per-account message so it leaks nothing
        ' about whether the username is real.
        If LoginThrottle.IsLockedOut(username) Then
            Dim wait = LoginThrottle.LockoutRemaining(username)
            Dim mins As Integer = CInt(Math.Ceiling(wait.TotalMinutes))
            AppModal.Show("Too many failed log-in attempts." & vbCrLf &
                        "Please wait " & mins.ToString() & " minute" & If(mins = 1, "", "s") & " and try again.",
                        "Temporarily Locked", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            txtPass.Text = ""
            Return
        End If

        SetBusy(True)
        Try
            Using cn = Db.GetConnection()
                cn.Open()
                ' status only exists once migrations.sql section 6 is applied.
                ' Selecting it unconditionally would break every login on an
                ' un-migrated database, so it is added to the projection only
                ' when the column is actually there.
                Dim hasStatus As Boolean = AccountRequests.HasApprovalColumns()
                Dim sql = "SELECT u.user_id, u.full_name, u.username, u.password_hash, u.is_active, " &
                      If(hasStatus, "u.status, ", "") &
                      "r.role_name " &
                      "FROM users u JOIN roles r ON u.role_id = r.role_id " &
                      "WHERE u.username = @u LIMIT 1"
                Using cmd As New MySqlCommand(sql, cn)
                    cmd.Parameters.AddWithValue("@u", username)
                    Using rdr = cmd.ExecuteReader()
                        If Not rdr.Read() Then
                            ' Counted like any other failure: if only real usernames
                            ' were throttled, the lockout itself would reveal which
                            ' names exist.
                            ShowLoginFailed(username)
                            Return
                        End If

                        Dim isActive = Convert.ToBoolean(rdr("is_active"))
                        Dim storedHash = rdr("password_hash").ToString()

                        ' Self sign-up was removed: accounts are made by an admin.
                        ' Rows left by the old sign-up screen (Pending / Rejected)
                        ' were never approved accounts, so they are refused with
                        ' the same wording as a bad password - nobody can tell
                        ' the username exists.
                        If hasStatus Then
                            Dim status As String = If(IsDBNull(rdr("status")), "Approved", rdr("status").ToString())
                            If Not String.Equals(status, "Approved", StringComparison.OrdinalIgnoreCase) Then
                                ShowLoginFailed(username)
                                Return
                            End If
                        End If

                        If Not isActive Then
                            AppModal.Show("This account is disabled. Contact your administrator.",
                                        "Login Failed", MessageBoxButtons.OK, MessageBoxIcon.Error)
                            Return
                        End If

                        If Not PasswordHelper.VerifyPassword(password, storedHash) Then
                            ShowLoginFailed(username)
                            Return
                        End If

                        ' Cleared so an earlier run of typos does not count against
                        ' the next genuine mistake.
                        LoginThrottle.RecordSuccess(username)

                        ' success — remember who is logged in
                        Session.CurrentUserId = Convert.ToInt32(rdr("user_id"))
                        Session.CurrentFullName = rdr("full_name").ToString()
                        Session.CurrentUsername = rdr("username").ToString()
                        Session.CurrentRole = rdr("role_name").ToString()
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not reach the database: " & ErrorLog.ForUser(ex), "Login Error",
                        MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        Finally
            ' Runs on every exit path, including the early Returns above, so the
            ' form can never be left stuck on "Logging in...".
            SetBusy(False)
        End Try

        ' A password an admin issued over the counter has been spoken aloud, so
        ' it is replaced before the session goes anywhere. This sits AFTER the
        ' Try block on purpose: the reader and connection are closed by now, and
        ' SetBusy(False) has already run in the Finally, so the dialog does not
        ' appear over a form still reading "Logging in...".
        '
        ' Nothing has been routed yet either - Session was populated, but no
        ' dashboard exists - so declining leaves the user on the login screen
        ' with the temporary password still requiring a change next time.
        If AccountRequests.MustChangePassword(Session.CurrentUserId) Then
            If Not ChangePasswordModal.Prompt(Session.CurrentUserId, Session.CurrentFullName) Then
                Session.Clear()
                txtPass.Text = ""
                txtUser.Focus()
                Return
            End If
            ActivityLog.Record("PASSWORD_CHANGE", "user", Session.CurrentUserId,
                               "Set own password after admin reset")
        End If

        ActivityLog.Record("LOGIN")
        RouteByRole(Session.CurrentRole)
    End Sub

    ' One place that reports a failed sign-in, so every rejection path counts
    ' toward the lockout and they all read identically to the person trying.
    Private Sub ShowLoginFailed(username As String)
        Dim nowLocked As Boolean = LoginThrottle.RecordFailure(username)
        If nowLocked Then
            AppModal.Show("Too many failed log-in attempts." & vbCrLf &
                        "This account is locked for a few minutes.",
                        "Temporarily Locked", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Else
            Dim left As Integer = LoginThrottle.AttemptsLeft(username)
            Dim warn As String = ""
            ' Only warn near the end: a count shown from the first typo is noise,
            ' and it tells an attacker exactly how much room they have left.
            If left <= 2 Then
                warn = " " & left.ToString() & " attempt" & If(left = 1, "", "s") &
                       " left before this account is locked."
            End If
            ' Inline, under the password, so the person can retype at once.
            txtPass.Text = ""
            _fldPass.ErrorText = "Invalid credentials." & warn
            txtPass.Focus()
            Return
        End If
        txtPass.Text = ""
    End Sub

    ' Visual busy state for the sign-in round trip.
    Private Sub SetBusy(busy As Boolean)
        ' The button shows a spinner and "Logging in..." and ignores clicks.
        If _btnLogin IsNot Nothing Then _btnLogin.IsLoading = busy
        Me.Cursor = If(busy, Cursors.WaitCursor, Cursors.Default)
        ' Repaint before the blocking database call starts.
        If busy Then Application.DoEvents()
    End Sub

    ' ===== ROLE ROUTING ===== (CHANGE THIS IF ADMIN IS ON DEVELOPMENT)
    Private Sub RouteByRole(role As String)
        Dim dash As Form
        Select Case role
            Case "Admin" : dash = New ADMIN_STAFF()
            Case "Cashier" : dash = New POS_STAFF()
            Case "Inventory" : dash = New INVENTORY_STAFF()
            Case "Procurement" : dash = New PROCUREMENT_STAFF()
            Case "Accountant" : dash = New ACCOUNTANT_STAFF()
            Case Else
                AppModal.Show("Unknown role: " & role, "Login",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning)
                Return
        End Select

        ' Hide BEFORE Show: a dashboard's Load can open a modal and wait there
        ' (the cashier's Start of Shift), and Show() does not return until it
        ' closes - hiding afterwards left this screen up behind the dashboard.
        Me.Hide()
        Try
            dash.Show()
        Catch
            ' Never leave the app with no window on screen.
            Me.Show()
            Throw
        End Try
    End Sub

    ' =========================================================================
    '  FORGOT PASSWORD
    '
    '  Files a request the admin can act on in Admin > User Management >
    '  Password Requests, rather than the old dead-end notice.
    '
    '  The confirmation is deliberately identical whether or not the username
    '  exists. Saying "no such user" would turn this box into a way to test
    '  which usernames are real.
    ' =========================================================================
    Private Sub ShowForgotPassword()
        If Not AccountRequests.HasResetTable() Then
            ' Un-migrated database - keep the previous behaviour rather than
            ' promising a request that cannot be recorded.
            AppModal.Show("Please contact your administrator.", "Forgot Password",
                          MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If

        ' Same frame as every other dialog (AppModal.Prompt); a blank username
        ' is refused under the field.
        Dim u As String = AppModal.Prompt(
            "Enter your username. We will notify your administrator, who will issue a new password.",
            "Reset your password", "", placeholder:="Your username", okText:="Send request",
            requiredMessage:="Please enter your username.")
        If u Is Nothing Then Return
        AccountRequests.FileResetRequest(u.Trim())
        AppModal.Show(
            "If that username belongs to an account, your administrator " &
            "has been notified." & vbCrLf & vbCrLf &
            "They will issue you a new password.",
            "Request Sent", MessageBoxButtons.OK, MessageBoxIcon.Information)
    End Sub

    ' Double-buffered, so the stroke under "Welcome back" changes colour
    ' without clearing to white between frames (flicker).
    Private Class BufferedPanel
        Inherits Panel
        Public Sub New()
            DoubleBuffered = True
        End Sub
    End Class

    Private Sub InitializeComponent()
        Me.SuspendLayout()
        '
        'LogIn
        '
        Me.ClientSize = New System.Drawing.Size(284, 261)
        Me.Name = "LogIn"
        Me.ResumeLayout(False)

    End Sub

End Class