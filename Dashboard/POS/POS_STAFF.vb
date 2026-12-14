Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports MySql.Data.MySqlClient

Public Class POS_STAFF

    Private MainContainer As Panel
    Private _chrome As ShellChrome          ' sidebar + top bar (UI/ShellChrome.vb)
    Private _btnSettings As Button          ' pinned above Logout

    ' ── Shift reference ─────────────────────────────────────────────────────────
    Private shiftStartTime As DateTime
    ' The cashier closed Start of Shift without counting: no shift, so this
    ' screen never opens and they return to the log-in screen.
    Private _shiftDeclined As Boolean = False

    ' NOTE: Nav, the nav buttons and InitializeComponent live in
    '       POS_STAFF.Designer.vb. The buttons stay (their Click handlers below
    '       do the work) but are hidden: ShellChrome draws the menu and presses
    '       them. The designer's Settings button is not in the cashier menu;
    '       the pinned _btnSettings is.

    ' =========================================================================
    '  KEYBOARD SHORTCUTS
    '
    '  ProcessCmdKey rather than KeyPreview/KeyDown: function keys reach this
    '  override before any focused control gets a chance to swallow them, so a
    '  shortcut works even while the cashier is typing in the search box.
    '
    '  The POS screen had no shortcuts at all -- every checkout needed the
    '  mouse, which is the slowest part of serving a queue.
    '
    '    F2  discount      F3  search      F6/F8  void a cart item (Admin)
    '    F9  pay           Esc clear search
    '  (F4 hold, F5 retrieve and F7 reprint were removed Dec 2026; F4/F5/F7
    '  now fall through to normal handling and do nothing on this screen.)
    '
    '  Ctrl+1..5 open the menu items (ShellChrome).
    ' =========================================================================
    Protected Overrides Function ProcessCmdKey(ByRef msg As Message, keyData As Keys) As Boolean
        If TransactionPanelBuilder.HandleShortcut(keyData) Then Return True
        Return MyBase.ProcessCmdKey(msg, keyData)
    End Function

    Private Sub POS_STAFF_Load(sender As Object, e As EventArgs) Handles MyBase.Load

        Me.SetStyle(ControlStyles.AllPaintingInWmPaint Or
                    ControlStyles.OptimizedDoubleBuffer Or
                    ControlStyles.ResizeRedraw Or
                    ControlStyles.UserPaint, True)
        Me.DoubleBuffered = True

        ' ── MAIN CONTAINER ──────────────────────────────────────────────────────
        MainContainer = New Panel With {
            .Dock = DockStyle.Fill,
            .BackColor = Theme.White,
            .Padding = New Padding(0)
        }
        Me.Controls.Add(MainContainer)

        ' ── SETTINGS ────────────────────────────────────────────────────────────
        ' Settings holds My Account (with Change Password) and My Activity for
        ' everyone, plus role-specific tabs (see SettingsPanelBuilder).
        _btnSettings = New Button With {.Name = "settings", .Text = "Settings"}
        AddHandler _btnSettings.Click,
            Sub()
                HomePanelBuilder.StopTimer()
                SetActive(_btnSettings)
                MainContainer.SuspendLayout()
                ScreenHost.Clear(MainContainer)
                SettingsPanelBuilder.LoadSettings(MainContainer)
                MainContainer.ResumeLayout()
                MainContainer.Refresh()
            End Sub

        ' ── SIDEBAR + TOP BAR ───────────────────────────────────────────────────
        ' The designer field "Reports" is the Cash Drawer screen.
        _chrome = ShellChrome.Install(Me, Nav, MainContainer, "Point of Sale",
            {New NavEntry(home, "Dashboard", Icons.Home, "Overview"),
             New NavEntry(transaction, "New Transaction", Icons.Cart, "Selling"),
             New NavEntry(sales, "Sales History", Icons.History, "Selling"),
             New NavEntry(returns, "Returns", Icons.Returns, "Selling"),
             New NavEntry(Reports, "Cash Drawer", Icons.Calculator, "Cash")},
            New NavEntry(_btnSettings, "Settings", Icons.Settings),
            New NavEntry(logout, "Log out", Icons.SignOut))

        SetActive(home)

        ' ── OPEN THE SHIFT ──────────────────────────────────────────────────────
        ' Automatic: the cashier signing in IS the start of their shift, so there
        ' is nothing to confirm. Must run before the first panel loads -- the
        ' Cash Drawer reads Session.ShiftId and silently discards counts if it
        ' is still zero.
        EnsureShiftOpen()
        If _shiftDeclined Then
            ' Stay unseen until Shown, which signs out: a form must not close
            ' itself from inside its own Load.
            Me.Opacity = 0
            Return
        End If

        ' ── LOAD HOME ───────────────────────────────────────────────────────────
        shiftStartTime = ShiftStartedAt()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        HomePanelBuilder.LoadHome(MainContainer, shiftStartTime)
        MainContainer.ResumeLayout()
    End Sub

    Private Sub SetActive(btn As Button)
        _chrome.SetActive(btn)
    End Sub


    ' ===========================================================================
    ' SHIFT BOOTSTRAP
    '
    ' Make sure this cashier has an open shift, and load their quota.
    '
    ' This used to live inside CloseShiftOverlay, i.e. behind the Continue button
    ' of the Start Shift overlay. That overlay's only caller was removed at some
    ' point, so ShowStartShiftOverlay became dead code -- and the shift INSERT
    ' went with it. The result: no cashier could ever open a shift, the shifts
    ' table stayed empty, and every cash-drawer count was silently discarded
    ' because SaveDenomCount returns immediately when there is no shift id.
    '
    ' Opening a shift is a data concern, not a UI one, so it runs on form load
    ' regardless of whether any overlay is shown.
    ' ===========================================================================
    Private Sub EnsureShiftOpen()
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                ' Reuse the cashier's open shift if there is one. Starting a new
                ' shift unconditionally meant logging out and back in orphaned the
                ' previous shift: it stayed Open forever, its cash was never
                ' reconciled, and the Cash screen (which takes the most recent
                ' open shift) silently stopped reporting against it.
                Session.ShiftId = 0
                Using cmd As New MySqlCommand(
                    "SELECT shift_id FROM shifts " &
                    "WHERE user_id=@uid AND status='Open' AND ended_at IS NULL " &
                    "ORDER BY started_at DESC LIMIT 1", conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    Dim existing = cmd.ExecuteScalar()
                    If existing IsNot Nothing AndAlso Not IsDBNull(existing) Then
                        Session.ShiftId = CInt(existing)
                    End If
                End Using

                If Session.ShiftId = 0 Then
                    ' INITIAL CASH: what is physically in the drawer before the
                    ' first sale. The Cash Drawer adds it to "expected", so a
                    ' till started with change in it no longer reads over by
                    ' exactly that amount when counted.
                    ' The cashier COUNTS the drawer and it is compared with
                    ' what the last shift on this register left, so cash
                    ' taken before the shift cannot be hidden by simply
                    ' declaring a smaller opening amount.
                    Dim last = LastDrawerHandover(conn)
                    Dim opening As OpeningCashModal.Result = OpeningCashModal.Show(last.left, last.info)
                    If opening Is Nothing Then
                        _shiftDeclined = True
                        Return
                    End If
                    Dim openingCash As Decimal = opening.Counted
                    Dim diff As Decimal? = If(last.left.HasValue, openingCash - last.left.Value, CType(Nothing, Decimal?))
                    Dim hasCheck As Boolean = HasOpeningCheckColumns(conn)

                    Using cmd As New MySqlCommand(
                        "INSERT INTO shifts (user_id, register_no, opening_float, started_at, status" &
                        If(hasCheck, ", expected_opening, opening_variance", "") & ") " &
                        "VALUES (@uid, '01', @float, NOW(), 'Open'" &
                        If(hasCheck, ", @exp, @var", "") & ")", conn)
                        cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                        cmd.Parameters.AddWithValue("@float", openingCash)
                        If hasCheck Then
                            cmd.Parameters.AddWithValue("@exp", If(last.left.HasValue, CObj(last.left.Value), DBNull.Value))
                            cmd.Parameters.AddWithValue("@var", If(diff.HasValue, CObj(diff.Value), DBNull.Value))
                        End If
                        cmd.ExecuteNonQuery()
                    End Using
                    Using cmd As New MySqlCommand("SELECT LAST_INSERT_ID()", conn)
                        Session.ShiftId = CInt(cmd.ExecuteScalar())
                    End Using
                    ' Opening a drawer starts a period of cash accountability;
                    ' the close is logged, so the open belongs in the trail too.
                    ' The count can never be below what the last shift left (the
                    ' window refuses it), so any difference is cash ADDED -- noted
                    ' here so the admin can see where the extra came from.
                    ActivityLog.Record("SHIFT_OPEN", "shift", Session.ShiftId,
                                       "Register 01, initial cash " & ChrW(8369) &
                                       openingCash.ToString("N2") &
                                       If(diff.HasValue AndAlso diff.Value > 0D,
                                          " (last shift left " & ChrW(8369) & last.left.Value.ToString("N2") &
                                          ", added " & ChrW(8369) & diff.Value.ToString("N2") & ")", ""))
                End If
                ' Load quota for this user
                Using cmd As New MySqlCommand(
                    "SELECT sales_quota FROM users WHERE user_id=@uid", conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    Dim result = cmd.ExecuteScalar()
                    Session.UserQuota = If(result IsNot Nothing, CDec(result), 0D)
                End Using
            End Using
        Catch ex As Exception
            ' Without a shift, sales and drawer counts have nothing to attach to
            ' and are silently dropped. That is exactly the failure this whole
            ' fix is about, so it must not be swallowed again.
            ErrorLog.Write("EnsureShiftOpen DB error", ex)
            AppModal.Show("Could not open a cash shift:" & Environment.NewLine & Environment.NewLine & ErrorLog.ForUser(ex) & Environment.NewLine & Environment.NewLine &
                          "Sales and drawer counts cannot be recorded until this is fixed.",
                          "Shift Not Opened", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' What the last CLOSED shift on this register counted into the drawer --
    ' i.e. what the next cashier should find. Also notes when another shift on
    ' the register is still open, since then the drawer is mid-shift.
    Private Function LastDrawerHandover(conn As MySqlConnection) As (left As Decimal?, info As String)
        Dim leftCash As Decimal? = Nothing
        Dim info As String = ""
        Using cmd As New MySqlCommand(
            "SELECT s.counted_cash, s.ended_at, u.full_name FROM shifts s " &
            "JOIN users u ON u.user_id = s.user_id " &
            "WHERE s.register_no = '01' AND s.status = 'Closed' AND s.counted_cash IS NOT NULL " &
            "ORDER BY s.ended_at DESC, s.shift_id DESC LIMIT 1", conn)
            Using rdr = cmd.ExecuteReader()
                If rdr.Read() Then
                    leftCash = Convert.ToDecimal(rdr("counted_cash"))
                    info = "closed by " & rdr("full_name").ToString() &
                           If(IsDBNull(rdr("ended_at")), "",
                              ", " & Convert.ToDateTime(rdr("ended_at")).ToString("MMM d, h:mm tt"))
                End If
            End Using
        End Using
        Using cmd As New MySqlCommand(
            "SELECT u.full_name FROM shifts s JOIN users u ON u.user_id = s.user_id " &
            "WHERE s.register_no = '01' AND s.status = 'Open' AND s.user_id <> @uid " &
            "ORDER BY s.started_at DESC LIMIT 1", conn)
            cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
            Dim other = cmd.ExecuteScalar()
            If other IsNot Nothing AndAlso Not IsDBNull(other) Then
                info &= If(info = "", "", "; ") & "note: " & other.ToString() & " still has an open shift"
            End If
        End Using
        Return (leftCash, info)
    End Function

    ' migrations.sql section 21. Without it the check still runs and is logged;
    ' only the columns on the shift row are skipped.
    Private Function HasOpeningCheckColumns(conn As MySqlConnection) As Boolean
        Try
            Using cmd As New MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() " &
                "AND table_name = 'shifts' AND column_name = 'opening_variance'", conn)
                Return Convert.ToInt32(cmd.ExecuteScalar()) > 0
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("POS_STAFF.HasOpeningCheckColumns", swallowed)
            Return False
        End Try
    End Function

    ' When the cashier signs back in to a shift that is still open, the shift
    ' began earlier than this login. The dashboard's Shift Start and Shift Hours
    ' use the real start, matching the Cash Drawer's "Opened" time.
    Private Function ShiftStartedAt() As DateTime
        If Session.ShiftId = 0 Then Return DateTime.Now
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand("SELECT started_at FROM shifts WHERE shift_id=@id", conn)
                    cmd.Parameters.AddWithValue("@id", Session.ShiftId)
                    Dim v = cmd.ExecuteScalar()
                    If v IsNot Nothing AndAlso Not IsDBNull(v) Then Return Convert.ToDateTime(v)
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.WarnUser("POS_STAFF.ShiftStartedAt", swallowed)
        End Try
        Return DateTime.Now
    End Function

    ' ===========================================================================
    ' BUTTON CLICK HANDLERS
    ' ===========================================================================
    Private Sub home_Click(sender As Object, e As EventArgs) Handles home.Click
        SetActive(home)
        HomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)   ' safe — burger is on Form, not MainContainer
        HomePanelBuilder.LoadHome(MainContainer, shiftStartTime)
        MainContainer.ResumeLayout()
    End Sub

    Private Sub transaction_Click(sender As Object, e As EventArgs) Handles transaction.Click
        SetActive(transaction)
        HomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        TransactionPanelBuilder.LoadTransaction(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub sales_Click(sender As Object, e As EventArgs) Handles sales.Click
        SetActive(sales)
        HomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        SalesPanelBuilder.LoadSales(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub returns_Click(sender As Object, e As EventArgs) Handles returns.Click
        SetActive(returns)
        HomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ReturnsPanelBuilder.LoadReturns(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub Reports_Click(sender As Object, e As EventArgs) Handles Reports.Click
        SetActive(Reports)
        HomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        CashPanelBuilder.LoadCash(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' True once a cash count has been recorded against the shift.
    Private Function ShiftHasBeenCounted(shiftId As Integer) As Boolean
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT counted_cash FROM shifts WHERE shift_id=@sid", conn)
                    cmd.Parameters.AddWithValue("@sid", shiftId)
                    Dim o = cmd.ExecuteScalar()
                    Return o IsNot Nothing AndAlso Not IsDBNull(o)
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("POS_STAFF.ShiftHasBeenCounted", swallowed)
            ' Unreachable database: don't add a scary warning on top of it.
            Return True
        End Try
    End Function

    Private Sub logout_Click(sender As Object, e As EventArgs) Handles logout.Click
        ' Logging out ends the shift. If it was never counted on the Cash screen
        ' it closes with no counted/expected/variance figures, so say that plainly
        ' instead of discarding the reconciliation silently.
        Dim msg As String = "Are you sure you want to log out?"
        If Session.ShiftId > 0 AndAlso Not ShiftHasBeenCounted(Session.ShiftId) Then
            msg &= Environment.NewLine & Environment.NewLine &
                   "Your drawer has not been counted yet. Logging out now closes " &
                   "this shift without a cash count or variance on record." &
                   Environment.NewLine & Environment.NewLine &
                   "Use CASH > Close Drawer first if you want it reconciled."
        End If

        If AppModal.Show(msg, "Logout",
                         MessageBoxButtons.YesNo, MessageBoxIcon.Warning) <> DialogResult.Yes Then
            Return
        End If

        ActivityLog.Record("LOGOUT")
        EndSessionAndShowLogin()
    End Sub

    ' A hard close -- Alt+F4, the taskbar, Windows shutting down -- bypasses both
    ' logout paths. Without this the shift stays Open with no ended_at, so the
    ' next sign-in reopens it and its cash is never reconciled.
    Private Sub POS_STAFF_FormClosing(sender As Object, e As FormClosingEventArgs) _
            Handles MyBase.FormClosing
        ' Logout has already closed the shift and cleared the session by the time
        ' it calls Me.Close(); ShiftId = 0 is what tells us this is a hard exit.
        If Session.ShiftId <= 0 Then Return

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "UPDATE shifts SET ended_at=NOW(), status='Closed' " &
                    "WHERE shift_id=@sid AND status='Open'", conn)
                    cmd.Parameters.AddWithValue("@sid", Session.ShiftId)
                    cmd.ExecuteNonQuery()
                End Using
            End Using
            ActivityLog.Record("SHIFT_CLOSED_ON_EXIT")
        Catch ex As Exception
            ' Nothing useful can be shown while the form is tearing down.
            ErrorLog.Write("exit shift close error", ex)
        End Try

        Session.ShiftId = 0
    End Sub

    ' Close the shift, drop the till's Shared state and the signed-in identity,
    ' then hand back to the login screen.
    '
    ' Both ways out of the POS come through here -- the sidebar Logout button and
    ' the "Shift Ended" overlay. The overlay used to just open LogIn and close the
    ' form, leaving the shift Open, nothing in the activity log, and the previous
    ' cashier's session and cart live for whoever signed in next.
    Private Sub EndSessionAndShowLogin()
        If Session.ShiftId > 0 Then
            Try
                Using conn = Db.GetConnection()
                    conn.Open()
                    ' AND status='Open' protects a shift that was already closed
                    ' properly from the Cash screen: without it, logging out wiped
                    ' the counted/expected/variance figures recorded there.
                    Using cmd As New MySqlCommand(
                        "UPDATE shifts SET ended_at=NOW(), status='Closed' " &
                        "WHERE shift_id=@sid AND status='Open'", conn)
                        cmd.Parameters.AddWithValue("@sid", Session.ShiftId)
                        cmd.ExecuteNonQuery()
                    End Using
                End Using
            Catch ex As Exception
                ErrorLog.Write("logout shift close error", ex)
            End Try
            Session.ShiftId = 0
        End If

        ' Panel builders keep their working data in Shared fields, which outlive
        ' this form. Clear the till state too, or the next cashier inherits the
        ' previous one's cart and can reprint their receipt and refund slip.
        TransactionPanelBuilder.ResetForNewSession()
        ReturnsPanelBuilder.ResetForNewSession()
        ' Cash was missing from this list: its shift id, denomination counts and
        ' reconciliation figures are Shared too, and survived into the next
        ' cashier's session along with label references to disposed controls.
        CashPanelBuilder.ResetForNewSession()

        ' Drop the signed-in identity before returning to the login screen, so
        ' nothing done afterwards is attributed to the user who just left.
        Session.Clear()

        Dim loginForm As New LogIn()
        loginForm.Show()
        Me.Close()
    End Sub

    ' Locks the screen after a few idle minutes (see IdleLock.vb).
    Private Sub AttachIdleLock(sender As Object, e As EventArgs) Handles MyBase.Shown
        If _shiftDeclined Then
            ActivityLog.Record("LOGOUT", "user", Session.CurrentUserId,
                               "Closed Start of Shift without counting the drawer")
            EndSessionAndShowLogin()
            Return
        End If
        IdleLock.Attach(Me, AddressOf SignOutFromLock)
    End Sub

    ' An Admin signed this user out from the lock screen: no "are you sure".
    Private Sub SignOutFromLock()
        ActivityLog.Record("LOGOUT")
        EndSessionAndShowLogin()
    End Sub

End Class
