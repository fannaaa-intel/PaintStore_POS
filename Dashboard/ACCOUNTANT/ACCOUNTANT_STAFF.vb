Imports System.Drawing
Imports System.Drawing.Drawing2D


Public Class ACCOUNTANT_STAFF

    Private MainContainer As Panel
    Private _chrome As ShellChrome          ' sidebar + top bar (UI/ShellChrome.vb)
    Private _btnSettings As Button          ' pinned above Logout

    ' NOTE: Nav, home, incomeExpenses, payables, salesHistory, ledger, reports,
    '       logout and InitializeComponent live in ACCOUNTANT_STAFF.Designer.vb.
    '       The buttons stay (their Click handlers below do the work) but are
    '       hidden: ShellChrome draws the menu and presses them.

    Private Sub ACCOUNTANT_STAFF_Load(sender As Object, e As EventArgs) Handles MyBase.Load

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
                SetActive(_btnSettings)
                MainContainer.SuspendLayout()
                ScreenHost.Clear(MainContainer)
                SettingsPanelBuilder.LoadSettings(MainContainer)
                MainContainer.ResumeLayout()
                MainContainer.Refresh()
            End Sub

        ' ── SIDEBAR + TOP BAR ───────────────────────────────────────────────────
        _chrome = ShellChrome.Install(Me, Nav, MainContainer, "Accounting",
            {New NavEntry(home, "Dashboard", Icons.Home, "Overview"),
             New NavEntry(incomeExpenses, "Income & Expenses", Icons.Bank, "Money"),
             New NavEntry(payables, "Payables", Icons.Card, "Money"),
             New NavEntry(salesHistory, "Sales History", Icons.History, "Records"),
             New NavEntry(ledger, "Ledger", Icons.Library, "Records"),
             New NavEntry(reports, "Reports", Icons.Page, "Records")},
            New NavEntry(_btnSettings, "Settings", Icons.Settings),
            New NavEntry(logout, "Log out", Icons.SignOut))

        SetActive(home)

        ' ── LOAD HOME ───────────────────────────────────────────────────────────
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AccountantDashPanelBuilder.LoadDash(MainContainer)
        MainContainer.ResumeLayout()
    End Sub

    Private Sub SetActive(btn As Button)
        _chrome.SetActive(btn)
    End Sub

    ' ===========================================================================
    ' BUTTON CLICK HANDLERS
    ' ===========================================================================
    Private Sub home_Click(sender As Object, e As EventArgs) Handles home.Click
        SetActive(home)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AccountantDashPanelBuilder.LoadDash(MainContainer)
        MainContainer.ResumeLayout()
    End Sub

    Private Sub incomeExpenses_Click(sender As Object, e As EventArgs) Handles incomeExpenses.Click
        SetActive(incomeExpenses)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AccountantIncomePanelBuilder.LoadIncome(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub payables_Click(sender As Object, e As EventArgs) Handles payables.Click
        SetActive(payables)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AccountantPayablesPanelBuilder.LoadPayables(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub salesHistory_Click(sender As Object, e As EventArgs) Handles salesHistory.Click
        SetActive(salesHistory)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AccountantSalesHistoryPanelBuilder.LoadSalesHistory(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub ledger_Click(sender As Object, e As EventArgs) Handles ledger.Click
        SetActive(ledger)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AccountantLedgerPanelBuilder.LoadLedger(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Opener for the Dashboard's "Waiting on you" tile: the Ledger, straight
    ' on Deleted entries.
    Public Sub OpenDeletedEntries()
        SetActive(ledger)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AccountantLedgerPanelBuilder.LoadLedger(MainContainer, showDeleted:=True)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub reports_Click(sender As Object, e As EventArgs) Handles reports.Click
        SetActive(reports)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AccountantReportsPanelBuilder.LoadReports(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub logout_Click(sender As Object, e As EventArgs) Handles logout.Click
        If AppModal.Show("Are you sure you want to log out?", "Logout",
                         MessageBoxButtons.YesNo, MessageBoxIcon.Warning) <> DialogResult.Yes Then
            Return
        End If
        ActivityLog.Record("LOGOUT")
        ' Drop the signed-in identity before returning to the login screen, so
        ' nothing done afterwards is attributed to the user who just left.
        Session.Clear()

        Dim loginForm As New LogIn()
        loginForm.Show()
        Me.Close()
    End Sub

    ' Locks the screen after a few idle minutes (see IdleLock.vb).
    Private Sub AttachIdleLock(sender As Object, e As EventArgs) Handles MyBase.Shown
        IdleLock.Attach(Me, AddressOf SignOutFromLock)
    End Sub

    ' An Admin signed this user out from the lock screen: no "are you sure".
    Private Sub SignOutFromLock()
        ActivityLog.Record("LOGOUT")
        Session.Clear()
        Dim loginForm As New LogIn()
        loginForm.Show()
        Me.Close()
    End Sub

End Class