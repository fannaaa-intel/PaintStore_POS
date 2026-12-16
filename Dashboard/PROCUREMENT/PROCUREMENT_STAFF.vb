Imports System.Drawing
Imports System.Drawing.Drawing2D

Public Class PROCUREMENT_STAFF

    Private MainContainer As Panel
    Private _chrome As ShellChrome          ' sidebar + top bar (UI/ShellChrome.vb)
    Private _btnSettings As Button          ' pinned above Logout
    Private _btnStockLevel As Button        ' built in code, like Settings
    Private _btnReports As Button
    Private _btnRequests As Button
    Private _btnPayments As Button
    Private _btnIssues As Button            ' Delivery Issues (supplier problems to settle)
    Private _lowStockCount As Integer = -1  ' red badge on Stock Level + the bell

    ' NOTE: Nav, dashboard, purchaseOrders, suppliers, quotations, receiveGoods
    '       (no longer on the menu; Inventory receives),
    '       deliveryTracking, logout and InitializeComponent live in
    '       PROCUREMENT_STAFF.Designer.vb. The buttons stay (their Click
    '       handlers below do the work) but are hidden: ShellChrome draws the
    '       menu and presses them.

    ' ===========================================================================
    ' FORM LOAD
    ' ===========================================================================
    Private Sub PROCUREMENT_STAFF_Load(sender As Object, e As EventArgs) Handles MyBase.Load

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

        ' Stock Level, Purchase Requests, Payment Records and Reports are built in
        ' code rather than in the designer.
        _btnStockLevel = New Button With {.Name = "stocklevel", .Text = "Stock Level"}
        _btnRequests = New Button With {.Name = "requests", .Text = "Purchase Requests"}
        _btnPayments = New Button With {.Name = "payments", .Text = "Payment Records"}
        _btnReports = New Button With {.Name = "reports", .Text = "Reports"}
        AddHandler _btnStockLevel.Click, AddressOf stockLevel_Click
        AddHandler _btnRequests.Click, AddressOf requests_Click
        AddHandler _btnPayments.Click, AddressOf payments_Click
        AddHandler _btnReports.Click, AddressOf reports_Click
        _btnIssues = New Button With {.Name = "issues", .Text = "Delivery Issues"}
        AddHandler _btnIssues.Click, AddressOf issues_Click

        ' ── SETTINGS ────────────────────────────────────────────────────────────
        ' Settings holds My Account (with Change Password) and My Activity for
        ' everyone, plus role-specific tabs (see SettingsPanelBuilder).
        _btnSettings = New Button With {.Name = "settings", .Text = "Settings"}
        AddHandler _btnSettings.Click,
            Sub()
                If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
                SetActive(_btnSettings)
                MainContainer.SuspendLayout()
                ScreenHost.Clear(MainContainer)
                SettingsPanelBuilder.LoadSettings(MainContainer)
                MainContainer.ResumeLayout()
                MainContainer.Refresh()
            End Sub

        ' ── SIDEBAR + TOP BAR ───────────────────────────────────────────────────
        _chrome = ShellChrome.Install(Me, Nav, MainContainer, "Procurement",
            {New NavEntry(dashboard, "Dashboard", Icons.Home, "Overview"),
             New NavEntry(_btnStockLevel, "Stock Level", Icons.Chart, "Overview"),
             New NavEntry(_btnRequests, "Purchase Requests", Icons.Checklist, "Purchasing"),
             New NavEntry(purchaseOrders, "Purchase Orders", Icons.Document, "Purchasing"),
             New NavEntry(suppliers, "Suppliers", Icons.Contact, "Purchasing"),
             New NavEntry(quotations, "Price Quotations", Icons.Calculator, "Purchasing"),
             New NavEntry(deliveryTracking, "Delivery Tracking", Icons.Truck, "Deliveries"),
             New NavEntry(_btnIssues, "Delivery Issues", Icons.Warning, "Deliveries"),
             New NavEntry(_btnPayments, "Payment Records", Icons.Card, "Records"),
             New NavEntry(_btnReports, "Reports", Icons.Page, "Records")},
            New NavEntry(_btnSettings, "Settings", Icons.Settings),
            New NavEntry(logout, "Log out", Icons.SignOut),
            bellTarget:=_btnStockLevel)

        SetActive(dashboard)

        ' ── LOAD DASHBOARD ──────────────────────────────────────────────────────
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementDashPanelBuilder.LoadDash(MainContainer)
        MainContainer.ResumeLayout()
    End Sub

    ' Highlights the menu item and recounts the items needing restock (the
    ' same count as Inventory's Low Stock Alerts) for the badge and the bell.
    Private Sub SetActive(btn As Button)
        _chrome.SetActive(btn)
        _lowStockCount = LowStockAlert.CountLowStock()
        _chrome.SetBadge(_btnStockLevel, _lowStockCount)
        ' Problems Inventory recorded that still need the supplier.
        _chrome.SetBadge(_btnIssues, DeliveryIssues.OpenCount())
    End Sub

    ' ===========================================================================
    ' BUTTON CLICK HANDLERS
    ' ===========================================================================
    Private Sub dashboard_Click(sender As Object, e As EventArgs) Handles dashboard.Click
        If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
        SetActive(dashboard)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)   ' safe — burger is on Form, not MainContainer
        ProcurementDashPanelBuilder.LoadDash(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub stockLevel_Click(sender As Object, e As EventArgs)
        If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
        SetActive(_btnStockLevel)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        InventoryStockLevelPanelBuilder.LoadStockLevels(MainContainer, forProcurement:=True)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub requests_Click(sender As Object, e As EventArgs)
        If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
        SetActive(_btnRequests)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementRequestsPanelBuilder.LoadRequests(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub payments_Click(sender As Object, e As EventArgs)
        If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
        SetActive(_btnPayments)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementPaymentsPanelBuilder.LoadPayments(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub reports_Click(sender As Object, e As EventArgs)
        If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
        SetActive(_btnReports)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementReportsPanelBuilder.LoadReports(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub purchaseOrders_Click(sender As Object, e As EventArgs) Handles purchaseOrders.Click
        If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
        SetActive(purchaseOrders)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementPOPanelBuilder.LoadPO(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Opens Purchase Orders with an incoming pending request pre-loaded into the
    ' New PO form — called from the dashboard's "Review" links.
    Public Sub OpenPOWithRequest(requestId As Integer)
        SetActive(purchaseOrders)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementPOPanelBuilder.LoadPOWithRequest(MainContainer, requestId)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub suppliers_Click(sender As Object, e As EventArgs) Handles suppliers.Click
        If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
        SetActive(suppliers)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementSuppliersPanelBuilder.LoadSuppliers(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub quotations_Click(sender As Object, e As EventArgs) Handles quotations.Click
        If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
        SetActive(quotations)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementQuotationsPanelBuilder.LoadQuotations(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Opens Purchase Orders with an accepted quotation converted into a draft PO —
    ' called from the Quotations screen's "Convert to PO" action.
    Public Sub OpenPOFromQuotation(quotationId As Integer)
        SetActive(purchaseOrders)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementPOPanelBuilder.LoadPOFromQuotation(MainContainer, quotationId)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Receive Goods moved to the Inventory menu (Dec 2026): Inventory checks
    ' deliveries in; Procurement follows them in Delivery Tracking and settles
    ' supplier problems in Delivery Issues.

    Private Sub issues_Click(sender As Object, e As EventArgs)
        If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
        SetActive(_btnIssues)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementIssuesPanelBuilder.LoadIssues(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Openers for the dashboard's "Waiting on you" tiles.
    Public Sub OpenRequests()
        requests_Click(_btnRequests, EventArgs.Empty)
    End Sub

    Public Sub OpenIssues()
        issues_Click(_btnIssues, EventArgs.Empty)
    End Sub

    Public Sub OpenPayments()
        payments_Click(_btnPayments, EventArgs.Empty)
    End Sub

    ' Recounts the Delivery Issues badge after one is settled.
    Public Sub RefreshIssueBadge()
        _chrome.SetBadge(_btnIssues, DeliveryIssues.OpenCount())
    End Sub

    Private Sub deliveryTracking_Click(sender As Object, e As EventArgs) Handles deliveryTracking.Click
        If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
        SetActive(deliveryTracking)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        ProcurementDeliveryPanelBuilder.LoadDelivery(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub logout_Click(sender As Object, e As EventArgs) Handles logout.Click
        If Not ProcurementPOPanelBuilder.ConfirmLeaveNewPO() Then Return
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