Imports System.Drawing.Drawing2D
Imports MySql.Data.MySqlClient
Public Class LogIn
    Inherits System.Windows.Forms.Form

    ' ===== LAYOUT =====
    Private Const CardW As Integer = 900
    Private Const CardH As Integer = 520

    Private loginCard As Panel
    Private _fldUser As AppTextBox
    Private _fldPass As AppTextBox
    Private txtUser As TextBox              ' the fields' inner TextBoxes
    Private txtPass As TextBox
    Private _btnLogin As AppButton

    ' Fan deck: opening progress (0..1), the sway clock, per-strip hover lift.
    Private _fanP As Double
    Private ReadOnly _fanClock As Stopwatch = Stopwatch.StartNew()
    Private ReadOnly _lift(PaintArt.FanCount - 1) As Double
    Private _hoverStrip As Integer = -1
    Private _fanTimer As Timer
    Private _splitX As Integer
    ' The art is rendered once per animation frame into this bitmap; Paint
    ' (run again for each transparent label over it) only copies it.
    Private _artBmp As Bitmap
    Private _artDirty As Boolean = True
    Private _pageBmp As Bitmap

    Private Sub LogIn_Load(sender As Object, e As EventArgs) Handles MyBase.Load
        LiteralAmpersands.Install()
        Me.FormBorderStyle = FormBorderStyle.None
        Me.WindowState = FormWindowState.Maximized
        Me.DoubleBuffered = True
        Me.BackColor = Theme.PageBg

        AddHandler Me.Paint,
            Sub(s As Object, pe As PaintEventArgs)
                Dim g = pe.Graphics
                ' Faded abstract paint clusters on the page around the card:
                ' bottom left and top right, each in its own palette, plus small
                ' swatch chips and drops in the margins. Cached, since
                ' the page repaints whenever the card fades or the form resizes.
                Dim cs As Size = Me.ClientSize
                If cs.Width > 0 AndAlso cs.Height > 0 Then
                    If _pageBmp Is Nothing OrElse _pageBmp.Size <> cs Then
                        If _pageBmp IsNot Nothing Then _pageBmp.Dispose()
                        _pageBmp = New Bitmap(cs.Width, cs.Height, Imaging.PixelFormat.Format32bppPArgb)
                        Using pg = Graphics.FromImage(_pageBmp)
                            pg.Clear(Theme.PageBg)
                            PaintArt.DrawBackdrop(pg, New Rectangle(Point.Empty, cs), Theme.PageBg, 0.84)
                            If loginCard IsNot Nothing Then
                                PaintArt.DrawFloaters(pg, New Rectangle(Point.Empty, cs), loginCard.Bounds, Theme.PageBg, 0.55)
                            End If
                        End Using
                    End If
                    g.DrawImageUnscaled(_pageBmp, 0, 0)
                End If
                g.SmoothingMode = SmoothingMode.AntiAlias
                ' The card floats at Elev3, like a dialog.
                If loginCard IsNot Nothing Then Surface.Shadow(g, loginCard.Bounds, Theme.RadiusXl, 3)
            End Sub

        BuildLoginCard()

        ' The card fades in once; typing is possible as soon as it is there.
        AddHandler Me.Shown,
            Sub()
                Motion.Reveal(loginCard, Motion.Slow)
                txtUser.Focus()
                PaintIn()
            End Sub
        ' After a git pull the code can be newer than this laptop's database.
        AddHandler Me.Shown, Sub() SchemaCheck.WarnIfOutdated()
        ' Pictures that only this laptop has go into the database, so every
        ' laptop on the network can show them (background, quiet).
        AddHandler Me.Shown, Sub() SharedImages.UploadMissingInBackground()
        AddHandler Me.FormClosed, Sub() If _pageBmp IsNot Nothing Then _pageBmp.Dispose()
    End Sub

    ' ===== CARD SHELL (split panel) =====
    Private Sub BuildLoginCard()
        Dim splitX As Integer = CInt(CardW * 0.4)
        _splitX = splitX

        loginCard = New BufferedPanel With {
            .Size = New Size(CardW, CardH),
            .BackColor = Theme.Sidebar
        }
        CenterPanel(loginCard)
        Me.Controls.Add(loginCard)
        ' Rounded corners; the shadow is painted by the form behind it.
        Using cardPath = Surface.RoundRect(New Rectangle(0, 0, CardW, CardH), Theme.RadiusXl)
            loginCard.Region = New Region(cardPath)
        End Using

        AddHandler loginCard.Paint,
            Sub(s As Object, pe As PaintEventArgs)
                Dim g = pe.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Using c1 As New SolidBrush(Theme.Alpha(Theme.N0, 14))
                    g.FillEllipse(c1, -60, -60, 200, 200)
                End Using
                If _artBmp Is Nothing Then
                    _artBmp = New Bitmap(_splitX, CardH, Imaging.PixelFormat.Format32bppPArgb)
                    AddHandler loginCard.Disposed, Sub() _artBmp.Dispose()
                End If
                If _artDirty Then
                    Using ag = Graphics.FromImage(_artBmp)
                        ag.Clear(Theme.Clear)
                        PaintArt.DrawPanel(ag, _fanP, SwaySeconds(), _lift)
                    End Using
                    _artDirty = False
                End If
                g.DrawImageUnscaled(_artBmp, 0, 0)
            End Sub

        AddHandler Me.Resize,
            Sub()
                CenterPanel(loginCard)
                Me.Invalidate()
            End Sub

        BuildLeftPanel(splitX)

        ' The form side is its own white panel, so the fields (which paint
        ' their parent's colour behind their rounded corners) sit on white.
        Dim right As New Panel With {
            .Bounds = New Rectangle(splitX, 0, CardW - splitX, CardH),
            .BackColor = Theme.White
        }
        loginCard.Controls.Add(right)
        BuildRightPanel(right)

        ' ===== CLOSE BUTTON =====
        Dim btnClose = AppButton.IconOnly(Icons.Close, "Exit", ButtonVariant.Ghost,
                                          Sub() Application.Exit(), 32)
        btnClose.TabStop = False
        btnClose.Location = New Point(right.Width - 44, 12)
        right.Controls.Add(btnClose)
        btnClose.BringToFront()
    End Sub

    ' ===== LEFT PANEL (brand) =====
    Private Sub BuildLeftPanel(splitX As Integer)
        Dim pad As Integer = 40
        Dim curY As Integer = pad

        Dim logoTile As New Panel With {
            .Size = New Size(44, 44),
            .Location = New Point(pad, curY),
            .BackColor = Theme.Clear
        }
        ' The Paint Center logo, embedded in the exe (BrandLogo), so it shows
        ' whatever folder the program starts from. The teal brush tile is the
        ' fallback if it cannot load.
        AddHandler logoTile.Paint,
            Sub(s As Object, pe As PaintEventArgs)
                Dim g = pe.Graphics
                Surface.HighQuality(g)
                If BrandLogo.Draw(g, logoTile.ClientRectangle) Then Return
                Surface.Fill(g, logoTile.ClientRectangle, Theme.RadiusLg, PaintArt.Teal)
                PaintArt.DrawBrushGlyph(g, logoTile.ClientRectangle, Theme.White)
            End Sub
        loginCard.Controls.Add(logoTile)
        curY += 56

        ' Same name the receipts print (Admin > Store Settings; default
        ' "Paint Center").
        Dim storeName As String = StoreSettings.DEF_NAME
        Try
            storeName = StoreSettings.StoreName
        Catch
        End Try
        Dim lblStore As New Label With {
            .Text = storeName, .UseMnemonic = False,
            .AutoSize = False, .AutoEllipsis = True,
            .Size = New Size(splitX - pad * 2, 34),
            .Font = Theme.SemiboldBold(16),
            .ForeColor = Theme.White,
            .BackColor = Theme.Clear,
            .Location = New Point(pad, curY)
        }
        loginCard.Controls.Add(lblStore)
        curY += 36

        Dim lblSub As New Label With {
            .Text = "Point of sale, inventory, and procurement in one place.",
            .Font = Theme.Regular(9.5F),
            .ForeColor = Theme.SidebarText,
            .AutoSize = False,
            .Size = New Size(splitX - pad * 2, 40),
            .BackColor = Theme.Clear,
            .Location = New Point(pad, curY)
        }
        loginCard.Controls.Add(lblSub)

        ' Under the tagline: rotating sayings (SayingsCarousel), above the
        ' paint art that fills the lower part of the panel.
        Dim sayings As New SayingsCarousel With {
            .Bounds = New Rectangle(pad, PaintArt.SayingsTop, splitX - pad * 2, 134)
        }
        loginCard.Controls.Add(sayings)
    End Sub

    ' ===== RIGHT PANEL (form) =====
    Private Sub BuildRightPanel(host As Panel)
        Dim padL As Integer = 48
        Dim fieldW As Integer = host.Width - padL * 2
        Dim curY As Integer = 72

        Dim lblWelcome As New Label With {
            .Text = "Welcome back",
            .Font = Theme.SemiboldBold(17),
            .ForeColor = Theme.N900,
            .AutoSize = True,
            .BackColor = Theme.Clear,
            .Location = New Point(padL - 2, curY)
        }
        host.Controls.Add(lblWelcome)
        ' A short teal brush stroke under the heading echoes the left panel.
        AddHandler host.Paint,
            Sub(s As Object, pe As PaintEventArgs)
                Surface.HighQuality(pe.Graphics)
                ' A very faint paint cluster in the empty lower-right corner,
                ' below the form, so the white side carries the theme too.
                PaintArt.DrawCluster(pe.Graphics, New PointF(host.Width + 8, host.Height + 6),
                                     0.62F, True, False, 2, Theme.White, 0.8)
                PaintArt.DrawUnderline(pe.Graphics, New PointF(lblWelcome.Left + 3, lblWelcome.Bottom + 1), 76)
            End Sub
        curY += 42

        Dim lblWelcomeSub As New Label With {
            .Text = Fmt.Greeting() & ". Log in to continue to your dashboard.",
            .Font = Theme.Regular(9.5F),
            .ForeColor = Theme.N600,
            .AutoSize = True,
            .BackColor = Theme.Clear,
            .Location = New Point(padL, curY)
        }
        host.Controls.Add(lblWelcomeSub)
        curY += 40

        ' ===== USERNAME =====
        _fldUser = New AppTextBox With {
            .Label = "Username", .Placeholder = "e.g. jdelacruz", .Glyph = Icons.Contact,
            .Width = fieldW + 6, .Location = New Point(padL - 3, curY)
        }
        host.Controls.Add(_fldUser)
        txtUser = _fldUser.Field
        curY += _fldUser.Height + 8

        ' ===== PASSWORD (eye toggle is part of the field) =====
        _fldPass = New AppTextBox With {
            .Label = "Password", .Placeholder = "Enter your password", .Glyph = Icons.Lock,
            .IsPassword = True, .Width = fieldW + 6, .Location = New Point(padL - 3, curY)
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
        curY += _btnLogin.Height + 20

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

    ' ===== FAN DECK =====
    ' The fan opens once, then sways slowly (~30 fps repaint of the art area
    ' only); the strip under the mouse slides out. With motion off (Windows
    ' setting or PAINTPOS_MOTION=off) it is drawn open and still, and a
    ' hovered strip simply steps out.
    Private Sub PaintIn()
        If loginCard Is Nothing OrElse loginCard.IsDisposed Then Return
        Motion.Run(700,
            Sub(t)
                _fanP = t
                InvalidateArt()
            End Sub, ease:=Function(t) t, owner:=loginCard, key:="fan")

        AddHandler loginCard.MouseMove,
            Sub(s As Object, e As MouseEventArgs)
                SetHoverStrip(PaintArt.FanHit(e.Location, _fanP, SwaySeconds(), _lift))
            End Sub
        AddHandler loginCard.MouseLeave, Sub() SetHoverStrip(-1)

        If Not Motion.Enabled Then Return
        _fanTimer = New Timer With {.Interval = 33}
        AddHandler _fanTimer.Tick,
            Sub()
                If Not Me.Visible OrElse Me.WindowState = FormWindowState.Minimized Then Return
                For i As Integer = 0 To _lift.Length - 1
                    Dim target As Double = If(i = _hoverStrip, 1.0, 0.0)
                    _lift(i) += (target - _lift(i)) * 0.25
                    If Math.Abs(target - _lift(i)) < 0.01 Then _lift(i) = target
                Next
                InvalidateArt()
            End Sub
        _fanTimer.Start()
        AddHandler Me.FormClosed, Sub() _fanTimer.Dispose()
    End Sub

    Private Function SwaySeconds() As Double
        Return If(Motion.Enabled, _fanClock.Elapsed.TotalSeconds, 0.0)
    End Function

    Private Sub SetHoverStrip(i As Integer)
        If i = _hoverStrip Then Return
        _hoverStrip = i
        If _fanTimer Is Nothing Then
            For k As Integer = 0 To _lift.Length - 1
                _lift(k) = If(k = i, 1.0, 0.0)
            Next
            InvalidateArt()
        End If
    End Sub

    Private Sub InvalidateArt()
        If loginCard Is Nothing OrElse loginCard.IsDisposed Then Return
        _artDirty = True
        ' Children are left alone: nothing sits over the fan, and repainting
        ' the transparent sayings 30 times a second made the panel flicker.
        loginCard.Invalidate(PaintArt.ArtBounds(_splitX), False)
    End Sub

    ' ===== CENTER PANEL =====
    Private Sub CenterPanel(pnl As Panel)
        pnl.Left = (Me.ClientSize.Width - pnl.Width) \ 2
        pnl.Top = (Me.ClientSize.Height - pnl.Height) \ 2
    End Sub

    ' The card: double-buffered, so the fan's ~30 fps repaint composes off
    ' screen instead of clearing to the background first (flicker).
    Private Class BufferedPanel
        Inherits Panel
        Public Sub New()
            SetStyle(ControlStyles.AllPaintingInWmPaint Or ControlStyles.OptimizedDoubleBuffer Or
                     ControlStyles.UserPaint, True)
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