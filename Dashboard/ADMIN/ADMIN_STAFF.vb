Imports System.Drawing
Imports System.Drawing.Drawing2D

Public Class ADMIN_STAFF

    Private MainContainer As Panel
    Private _chrome As ShellChrome          ' sidebar + top bar (UI/ShellChrome.vb)
    Private _btnSettings As Button          ' pinned above Logout
    Private _lowStockCount As Integer = -1  ' badge on Inventory Overview + the bell

    ' NOTE: Nav, the nav buttons and InitializeComponent live in
    '       ADMIN_STAFF.Designer.vb. The buttons stay (their Click handlers
    '       below do the work) but are hidden: ShellChrome draws the grouped
    '       menu and presses them. storeSettings is not in the menu (Store
    '       Settings moved into Settings > Store & Payments).

    ' ===========================================================================
    ' FORM LOAD
    ' ===========================================================================
    Private Sub ADMIN_STAFF_Load(sender As Object, e As EventArgs) Handles MyBase.Load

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
        ' Field "products" manages the category list (product CRUD lives in
        ' Inventory > Item List).
        _chrome = ShellChrome.Install(Me, Nav, MainContainer, "Administration",
            {New NavEntry(dashHome, "Dashboard", Icons.Home, "Overview"),
             New NavEntry(userMgmt, "User Management", Icons.People, "Administration"),
             New NavEntry(roles, "Roles", Icons.Lock, "Administration"),
             New NavEntry(products, "Categories", Icons.Folder, "Master data"),
             New NavEntry(suppliers, "Suppliers", Icons.Contact, "Master data"),
             New NavEntry(colorFormulas, "Color Formulas", Icons.Repair, "Master data"),
             New NavEntry(salesOverview, "Sales Overview", Icons.Cart, "Oversight"),
             New NavEntry(inventoryOverview, "Inventory Overview", Icons.Box, "Oversight"),
             New NavEntry(procurementOverview, "Procurement Overview", Icons.Truck, "Oversight"),
             New NavEntry(financialReports, "Financial Reports", Icons.Chart, "Oversight"),
             New NavEntry(activityLogNav, "Activity Log", Icons.History, "Oversight")},
            New NavEntry(_btnSettings, "Settings", Icons.Settings),
            New NavEntry(logout, "Log out", Icons.SignOut),
            bellTarget:=inventoryOverview)

        SetActive(dashHome)

        ' ── LOAD DEFAULT PANEL ──────────────────────────────────────────────────
        ' Health tiles on the dashboard jump to a nav section through this hook.
        AdminDashPanelBuilder.NavigateTo =
            Sub(key As String)
                ' Each tile opens the list already filtered to what it counted.
                Select Case key
                    Case "inventory" : ScreenHost.Press(inventoryOverview)
                    Case "procurement" : ScreenHost.Press(procurementOverview)
                    Case "activity" : ScreenHost.Press(activityLogNav)
                    Case "lowstock"
                        ShowScreen(inventoryOverview,
                            Sub() AdminInventoryOverviewPanelBuilder.LoadInventoryOverview(MainContainer, lowStockOnly:=True))
                    Case "outstock"
                        ShowScreen(inventoryOverview,
                            Sub() AdminInventoryOverviewPanelBuilder.LoadInventoryOverview(MainContainer, outOfStockOnly:=True))
                    Case "openpos"
                        ShowScreen(procurementOverview,
                            Sub() AdminProcurementOverviewPanelBuilder.LoadProcurementOverview(
                                      MainContainer, 0, AdminProcurementOverviewPanelBuilder.OPEN_PO))
                    Case "requests"
                        ' Straight to the purchase requests waiting for approval.
                        ShowScreen(procurementOverview,
                            Sub() AdminProcurementOverviewPanelBuilder.LoadProcurementOverview(MainContainer, 1, "Pending"))
                End Select
            End Sub
        ' Roles is read-only, so its user count is the one actionable thing on
        ' the screen: clicking it opens User Management filtered to that role.
        AdminRolesPanelBuilder.NavigateToUsers =
            Sub(roleId As Integer)
                SetActive(userMgmt)
                MainContainer.SuspendLayout()
                ScreenHost.Clear(MainContainer)
                AdminUserPanelBuilder.LoadUsersForRole(MainContainer, roleId)
                MainContainer.ResumeLayout()
                MainContainer.Refresh()
            End Sub

        AdminDashPanelBuilder.LoadDashboard(MainContainer)
    End Sub

    ' Opens a screen through a custom loader (e.g. pre-filtered) with the
    ' same highlight / dispose / repaint steps as a menu click.
    ' Opener for Financial Reports' "Waiting on you" tiles: the Sales
    ' Overview already filtered to what the tile counted.
    Public Sub OpenSalesOverview(fromD As Date, toD As Date, anyRefund As Boolean, cashierId As Integer)
        ShowScreen(salesOverview,
            Sub() AdminSalesOverviewPanelBuilder.OpenFiltered(MainContainer, fromD, toD, anyRefund, cashierId))
    End Sub

    ' Opener for the Roles screen's tiles: User Management already narrowed.
    Public Sub OpenUsers(view As String)
        ShowScreen(userMgmt,
            Sub()
                Select Case view
                    Case "temppw" : AdminUserPanelBuilder.LoadUsersOnTempPassword(MainContainer)
                    Case "disabled" : AdminUserPanelBuilder.LoadDisabledUsers(MainContainer)
                    Case Else : AdminUserPanelBuilder.LoadUsers(MainContainer)
                End Select
            End Sub)
    End Sub

    Private Sub ShowScreen(navButton As Button, load As Action)
        SetActive(navButton)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        load()
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    ' Highlights the menu item (scrolling it into view on a short screen) and
    ' recounts the items needing restock for the badge and the bell.
    Private Sub SetActive(btn As Button)
        _chrome.SetActive(btn)
        _lowStockCount = LowStockAlert.CountLowStock()
        _chrome.SetBadge(inventoryOverview, _lowStockCount)
    End Sub

    ' ===========================================================================
    ' BUTTON CLICK HANDLERS
    ' ===========================================================================
    Private Sub dashHome_Click(sender As Object, e As EventArgs) Handles dashHome.Click
        SetActive(dashHome)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminDashPanelBuilder.LoadDashboard(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub userMgmt_Click(sender As Object, e As EventArgs) Handles userMgmt.Click
        SetActive(userMgmt)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminUserPanelBuilder.LoadUsers(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub roles_Click(sender As Object, e As EventArgs) Handles roles.Click
        SetActive(roles)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminRolesPanelBuilder.LoadRoles(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub storeSettings_Click(sender As Object, e As EventArgs) Handles storeSettings.Click
        SetActive(storeSettings)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminStoreSettingsPanelBuilder.LoadStoreSettings(MainContainer, showTitle:=True)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub products_Click(sender As Object, e As EventArgs) Handles products.Click
        SetActive(products)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminCategoriesPanelBuilder.LoadCategories(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub suppliers_Click(sender As Object, e As EventArgs) Handles suppliers.Click
        SetActive(suppliers)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminSuppliersPanelBuilder.LoadSuppliers(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub colorFormulas_Click(sender As Object, e As EventArgs) Handles colorFormulas.Click
        SetActive(colorFormulas)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminColorFormulasPanelBuilder.LoadColorFormulas(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub salesOverview_Click(sender As Object, e As EventArgs) Handles salesOverview.Click
        SetActive(salesOverview)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminSalesOverviewPanelBuilder.LoadSalesOverview(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub inventoryOverview_Click(sender As Object, e As EventArgs) Handles inventoryOverview.Click
        SetActive(inventoryOverview)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminInventoryOverviewPanelBuilder.LoadInventoryOverview(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub procurementOverview_Click(sender As Object, e As EventArgs) Handles procurementOverview.Click
        SetActive(procurementOverview)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminProcurementOverviewPanelBuilder.LoadProcurementOverview(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub financialReports_Click(sender As Object, e As EventArgs) Handles financialReports.Click
        SetActive(financialReports)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminFinancialReportsPanelBuilder.LoadFinancialReports(MainContainer)
        MainContainer.ResumeLayout()
        MainContainer.Refresh()
    End Sub

    Private Sub activityLogNav_Click(sender As Object, e As EventArgs) Handles activityLogNav.Click
        SetActive(activityLogNav)
        MainContainer.SuspendLayout()
        ScreenHost.Clear(MainContainer)
        AdminActivityLogPanelBuilder.LoadActivityLog(MainContainer)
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
        ' After the dashboard has painted, so the reminder sits on top of it.
        BeginInvoke(New Action(AddressOf Backup.RemindIfStale))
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
