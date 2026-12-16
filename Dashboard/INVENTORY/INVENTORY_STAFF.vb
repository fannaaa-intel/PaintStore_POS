Imports System.Drawing
Imports System.Drawing.Drawing2D

Public Class INVENTORY_STAFF

    Private MainContainer As Panel
    Private _chrome As ShellChrome          ' sidebar + top bar (UI/ShellChrome.vb)
    Private _btnSettings As Button          ' pinned above Logout
    Private _btnHistory As Button           ' Transaction History
    Private _btnReports As Button           ' Reports
    Private _btnReceive As Button           ' Receive Goods (moved from Procurement, Dec 2026)
    Private _lowStockCount As Integer = -1  ' red badge on Low Stock Alerts + the bell

    ' ── Shift reference (kept for HomePanelBuilder parity) ───────────────────────
    Private shiftStartTime As DateTime

    ' NOTE: Nav, home, itemList, stockLevels, stockAdjustment, lowStock, logout
    '       and InitializeComponent live in INVENTORY_STAFF.Designer.vb. The
    '       buttons stay (their Click handlers below do the work) but are hidden:
    '       ShellChrome draws the menu and presses them.

    ' ===========================================================================
    ' FORM LOAD
    ' ===========================================================================
    Private Sub INVENTORY_STAFF_Load(sender As Object, e As EventArgs) Handles MyBase.Load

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

        ' Built in code rather than in the designer file.
        _btnHistory = New Button With {.Name = "history", .Text = "Transaction History"}
        _btnReports = New Button With {.Name = "reports", .Text = "Reports"}
        _btnReceive = New Button With {.Name = "receive", .Text = "Receive Goods"}
        AddHandler _btnReceive.Click, AddressOf receive_Click
        AddHandler _btnHistory.Click, AddressOf history_Click
        AddHandler _btnReports.Click, AddressOf reports_Click

        ' ── SETTINGS ────────────────────────────────────────────────────────────
        ' Settings holds My Account (with Change Password) and My Activity for
        ' everyone, plus role-specific tabs (see SettingsPanelBuilder).
        _btnSettings = New Button With {.Name = "settings", .Text = "Settings"}
        AddHandler _btnSettings.Click,
            Sub()
                InventoryHomePanelBuilder.StopTimer()
                SetActive(_btnSettings)
                MainContainer.SuspendLayout()
                ScreenHost.Clear(MainContainer)
                SettingsPanelBuilder.LoadSettings(MainContainer)
                MainContainer.ResumeLayout()
                MainContainer.Refresh()
            End Sub

        ' ── SIDEBAR + TOP BAR ───────────────────────────────────────────────────
        _chrome = ShellChrome.Install(Me, Nav, MainContainer, "Inventory",
            {New NavEntry(home, "Dashboard", Icons.Home, "Overview"),
             New NavEntry(itemList, "Item List", Icons.List, "Stock"),
             New NavEntry(stockLevels, "Stock Levels", Icons.Chart, "Stock"),
             New NavEntry(stockAdjustment, "Stock Adjustment", Icons.Sync, "Stock"),
             New NavEntry(_btnReceive, "Receive Goods", Icons.Box, "Stock"),
             New NavEntry(putAway, "Incoming Stock", Icons.Truck, "Stock"),
             New NavEntry(lowStock, "Low Stock Alerts", Icons.Warning, "Stock"),
             New NavEntry(_btnHistory, "Transaction History", Icons.History, "Records"),
             New NavEntry(_btnReports, "Reports", Icons.Document, "Records")},
            New NavEntry(_btnSettings, "Settings", Icons.Settings),
            New NavEntry(logout, "Log out", Icons.SignOut),
            bellTarget:=lowStock)

        SetActive(home)

        ' ── LOAD HOME ───────────────────────────────────────────────────────────
        shiftStartTime = DateTime.Now
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryHomePanelBuilder.LoadHome(MainContainer, shiftStartTime)
        MainContainer.ResumeLayout()
    End Sub

    ' One notice per login, after the dashboard is on screen, when anything
    ' needs restocking. "Yes" opens Low Stock Alerts.
    Private Sub INVENTORY_STAFF_Shown(sender As Object, e As EventArgs) Handles MyBase.Shown
        If LowStockAlert.ShowLoginNotice(_lowStockCount) Then ScreenHost.Press(lowStock)
    End Sub

    ' Highlights the menu item and recounts the low-stock badge (so it
    ' follows adjustments and put-aways).
    Private Sub SetActive(btn As Button)
        _chrome.SetActive(btn)
        RefreshLowStockBadge()
    End Sub

    ' Also called when an item's alert level is changed without leaving the screen.
    Public Sub RefreshLowStockBadge()
        _lowStockCount = LowStockAlert.CountLowStock()
        _chrome.SetBadge(lowStock, _lowStockCount)
    End Sub

    ' ===========================================================================
    ' BUTTON CLICK HANDLERS
    ' ===========================================================================
    Private Sub home_Click(sender As Object, e As EventArgs) Handles home.Click
        SetActive(home)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)   ' safe — burger is on Form, not MainContainer
        InventoryHomePanelBuilder.LoadHome(MainContainer, shiftStartTime)
        MainContainer.ResumeLayout()
    End Sub

    Private Sub itemList_Click(sender As Object, e As EventArgs) Handles itemList.Click
        SetActive(itemList)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryItemListPanelBuilder.LoadItemList(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Opens the Item List with an incoming filter pre-applied — called from the
    ' dashboard's KPI cards (status) and category chips (category).
    ' category = "" → all categories ; status = "" / "in" / "low" / "out".
    Public Sub OpenItemListFiltered(category As String, status As String)
        SetActive(itemList)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryItemListPanelBuilder.LoadItemList(MainContainer, category, status)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub stockLevels_Click(sender As Object, e As EventArgs) Handles stockLevels.Click
        SetActive(stockLevels)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryStockLevelPanelBuilder.LoadStockLevels(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub stockAdjustment_Click(sender As Object, e As EventArgs) Handles stockAdjustment.Click
        SetActive(stockAdjustment)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryStockAdjustmentPanelBuilder.LoadStockAdjustment(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Opens Stock Adjustment with a product pre-loaded — called from the
    ' Stock Levels screen's "Adjust" link. productId = 0 means open in search mode.
    Public Sub OpenStockAdjustmentFor(productId As Integer)
        SetActive(stockAdjustment)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryStockAdjustmentPanelBuilder.LoadStockAdjustment(MainContainer, productId)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Receive Goods: Inventory checks deliveries in against their PO (the
    ' same screen Procurement used to have). Put Away stays a separate step.
    Private Sub receive_Click(sender As Object, e As EventArgs)
        SetActive(_btnReceive)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementReceivePanelBuilder.LoadReceive(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Opens Receive Goods (the list of orders on the way) - used by the dashboard.
    Public Sub OpenReceive()
        receive_Click(_btnReceive, EventArgs.Empty)
    End Sub

    ' Opens Receive Goods with one PO pre-loaded.
    Public Sub OpenReceiveForPO(poId As Integer)
        SetActive(_btnReceive)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementReceivePanelBuilder.LoadReceiveForPO(MainContainer, poId)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub putAway_Click(sender As Object, e As EventArgs) Handles putAway.Click
        SetActive(putAway)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryPutAwayPanelBuilder.LoadPutAway(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Opens Incoming Stock directly — can be called from other screens.
    Public Sub OpenPutAway()
        SetActive(putAway)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryPutAwayPanelBuilder.LoadPutAway(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub lowStock_Click(sender As Object, e As EventArgs) Handles lowStock.Click
        SetActive(lowStock)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryLowStockPanelBuilder.LoadLowStock(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Opens Transaction History -- called from the dashboard's movement chart.
    Public Sub OpenHistory()
        history_Click(_btnHistory, EventArgs.Empty)
    End Sub

    Private Sub history_Click(sender As Object, e As EventArgs)
        SetActive(_btnHistory)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryHistoryPanelBuilder.LoadHistory(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub reports_Click(sender As Object, e As EventArgs)
        SetActive(_btnReports)
        InventoryHomePanelBuilder.StopTimer()
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryReportsPanelBuilder.LoadReports(MainContainer)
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