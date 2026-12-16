Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  AdminActivityLogPanelBuilder  —  Admin ▸ Activity Log (full audit trail)
'
'  The complete version of the dashboard's Recent Activity feed. Read-only.
'  Every row says WHO (avatar, full name, @username and role chip), WHAT (a
'  plain-words action, coloured by kind) and WHEN (time plus "5m ago").
'
'  LAYOUT:
'    TopRegion (Dock = Top, 128px):
'      ├─ TitleBar  (72px) : "Activity Log" + live dot + search
'      └─ FilterBar (56px) : From / To + Role + Action
'    Insight strip (Dock = Top, KPI cards over the FILTERED set; the Changes
'      and Needs-attention cards are clickable filters)
'    TableWrapper (Dock = Fill):
'      └─ listArea card: ColHeader / rows (day separators) / pager
'
'  PAGING is done in SQL (COUNT + LIMIT/OFFSET), never by pulling the whole
'  table — activity_logs grows without bound.
'
'  LIVE: while the list shows page 1 of a range that includes today, it checks
'  for new entries every 20 seconds and redraws only when there are some.
'
'  The role shown is the person's role NOW (activity_logs keeps no role); for
'  staff whose role never changed that is the role they acted in.
' =============================================================================
Public Class AdminActivityLogPanelBuilder

    ' ── PALETTE ───────────────────────────────────────────────────────────────
    Private Shared ReadOnly MintDark As Color = Theme.Dark
    Private Shared ReadOnly MintPrimary As Color = Theme.Primary
    Private Shared ReadOnly MintBg As Color = Theme.PageBg
    Private Shared ReadOnly CardBg As Color = Theme.White
    Private Shared ReadOnly SubText As Color = Theme.SubText
    Private Shared ReadOnly FaintText As Color = Theme.FaintText
    Private Shared ReadOnly RowDivider As Color = Theme.RowDivider
    Private Shared ReadOnly RowHover As Color = Theme.RowHover

    Private Shared ReadOnly TintMint As (fore As Color, back As Color) =
        (Theme.Brand700, Theme.SuccessBg)
    Private Shared ReadOnly TintRed As (fore As Color, back As Color) =
        (Theme.DangerText, Theme.DangerBg)
    Private Shared ReadOnly TintBlue As (fore As Color, back As Color) =
        (Theme.InfoText, Theme.InfoBg)
    Private Shared ReadOnly TintAmber As (fore As Color, back As Color) =
        (Theme.WarningText, Theme.WarningBg)

    ' ── ACTION KINDS ──────────────────────────────────────────────────────────
    ' Routine: sign-in traffic, the bulk of the table, deliberately quiet.
    ' Alert:   reversals, deletions, refused or failed access — what an audit
    '          hunts for.
    ' Change:  everything else (it changed data, settings or money).
    Public Enum ActionKind
        Routine
        Change
        Alert
    End Enum

    Private Shared ReadOnly RoutineActions As String() = {
        "LOGIN", "LOGOUT", "SHIFT_OPEN", "SHIFT_CLOSED_ON_EXIT", "SALE_COMPLETE",
        "PASSWORD_CHANGE", "PASSWORD_OTP_SENT", "SCREEN_LOCKED", "SCREEN_UNLOCKED"}

    Private Shared ReadOnly AlertActions As String() = {
        "SALE_VOID", "SALE_REFUND", "USER_DISABLE", "USER_DELETE", "USER_REJECT",
        "ADMIN_REAUTH_FAILED", "PRODUCT_DELETE", "CATEGORY_DELETE", "FORMULA_DELETE",
        "PAYMETHOD_DELETE", "SUPPLIER_DELETE", "QUOTE_DELETE", "QUOTE_REJECTED",
        "PO_CANCELLED", "LOGIN_LOCKOUT", "PERMISSION_DENIED", "APPROVAL_DENIED",
        "LEDGER_ENTRY_DELETED", "ARCHIVE_PURGE", "BACKUP_RESTORE", "ADMIN_SIGN_OUT",
        "EMAIL_FAILED"}

    Public Shared Function KindOf(action As String) As ActionKind
        Dim a As String = If(action, "").ToUpperInvariant()
        If Array.IndexOf(RoutineActions, a) >= 0 Then Return ActionKind.Routine
        If Array.IndexOf(AlertActions, a) >= 0 Then Return ActionKind.Alert
        Return ActionKind.Change
    End Function

    ' ── DATA MODEL ────────────────────────────────────────────────────────────
    Private Class LogEntry
        Public LogId As Integer
        Public Action As String
        Public EntityType As String
        Public EntityId As Integer
        Public Details As String
        Public CreatedAt As DateTime
        Public FullName As String
        Public Username As String
        Public RoleName As String
        Public HasUser As Boolean
    End Class

    Private Class RoleOption
        Public RoleId As Integer
        Public Name As String
    End Class

    ' ── STATE ─────────────────────────────────────────────────────────────────
    Private Const ALL_ACTIONS As String = "All actions"
    Private Const ALL_ROLES As String = "All roles"
    Private Const MAX_PAGE_SIZE As Integer = 50
    Private Shared _pageSize As Integer = MAX_PAGE_SIZE
    Private Const SIDE_PAD As Integer = 24
    Private Shared ReadOnly ROW_H As Integer = Theme.Dense(64, 54)
    Private Const DAY_SEP_H As Integer = 40
    Private Const PAD_BOTTOM As Integer = 12
    Private Const SEARCH_PLACEHOLDER As String = "Search name, username, role, action…"
    Private Const LIVE_MS As Integer = 20000

    ' Fixed chrome above and below the row viewport: topRegion 128 + insight
    ' strip + spacers 16+16 + card padding 2 + colHeader 44 + pager 52 + pad 12.
    Private Shared ReadOnly Property ChromeH As Integer
        Get
            Return 270 + PageKit.KpiStripH
        End Get
    End Property

    Private Shared _container As Panel
    Private Shared _scrollHost As Panel

    Private Shared _searchQuery As String = ""
    Private Shared _actionFilter As String = ALL_ACTIONS
    Private Shared _roleFilter As Integer = 0          ' 0 = all, -1 = System
    Private Shared _kindFilter As ActionKind? = Nothing
    Private Shared _fromDate As DateTime
    Private Shared _toDate As DateTime

    Private Shared _rows As New List(Of LogEntry)
    Private Shared _actions As New List(Of String)
    Private Shared _roles As New List(Of RoleOption)
    Private Shared _totalRows As Integer = 0
    Private Shared _currentPage As Integer = 0
    Private Shared _reflowAttached As Boolean = False
    Private Shared _maxLogId As Integer = 0

    ' Insight figures over the filtered set (ignoring the kind filter, so the
    ' cards keep their meaning while one of them is the active filter).
    Private Shared _sumEvents, _sumChanges, _sumAlerts, _sumPeople As Integer
    Private Shared _cardEvents, _cardChanges, _cardAlerts, _cardPeople As KpiCard

    Private Shared _lblPageInfo As Label
    Private Shared _btnPrev As Button
    Private Shared _btnNext As Button
    Private Shared _liveDot As Control
    Private Shared _lastRefresh As DateTime

    Private Shared _searchTimer As Timer
    Private Shared _liveTimer As Timer

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadActivityLog(container As Panel)
        If Not Permissions.Require(Permissions.ViewActivityLog, "view the activity log") Then Return
        _container = container
        _searchQuery = ""
        _actionFilter = ALL_ACTIONS
        _roleFilter = 0
        _kindFilter = Nothing
        _toDate = DateTime.Today
        _fromDate = DateTime.Today.AddDays(-6)      ' last 7 days inclusive
        _currentPage = 0

        ComputePageSize()
        LoadFilterOptions()
        LoadPage()
        LoadInsights()
        Render()
        StartLive()
    End Sub

    Private Shared Sub ComputePageSize()
        _pageSize = MAX_PAGE_SIZE
        If _container Is Nothing Then Return
        Dim viewport As Integer = _container.ClientSize.Height - ChromeH
        If viewport < 120 Then Return
        ' Day separators share the column, so leave room for a couple.
        Dim usable As Integer = viewport - 4 - DAY_SEP_H * 2
        _pageSize = Math.Max(5, Math.Min(MAX_PAGE_SIZE, usable \ ROW_H))
    End Sub

    ' Re-query with the current filters, without rebuilding the filter controls.
    Private Shared Sub ReQuery(Optional resetPage As Boolean = True, Optional animate As Boolean = True)
        If resetPage Then _currentPage = 0
        LoadPage()
        LoadInsights()
        PopulateRows()
        UpdatePager()
        UpdateInsights()
        If animate AndAlso _scrollHost IsNot Nothing Then Motion.Reveal(_scrollHost, Motion.Fast)
    End Sub

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Sub LoadFilterOptions()
        _actions.Clear()
        _actions.Add(ALL_ACTIONS)
        _roles.Clear()
        _roles.Add(New RoleOption With {.RoleId = 0, .Name = ALL_ROLES})
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT DISTINCT action FROM activity_logs " &
                    "WHERE action IS NOT NULL AND action <> '' ORDER BY action", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _actions.Add(rdr("action").ToString())
                        End While
                    End Using
                End Using
                Using cmd As New MySqlCommand("SELECT role_id, role_name FROM roles ORDER BY role_id", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _roles.Add(New RoleOption With {.RoleId = Convert.ToInt32(rdr("role_id")),
                                                            .Name = rdr("role_name").ToString()})
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load the filter options: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
        _roles.Add(New RoleOption With {.RoleId = -1, .Name = "System (no user)"})
        ' Friendly labels sorted, so the list reads like a menu, not an enum.
        Dim rest = _actions.Skip(1).OrderBy(Function(a) FriendlyAction(a)).ToList()
        _actions.RemoveRange(1, _actions.Count - 1)
        _actions.AddRange(rest)
    End Sub

    Private Const JOINS As String =
        "FROM activity_logs a " &
        "LEFT JOIN users u ON a.user_id = u.user_id " &
        "LEFT JOIN roles r ON r.role_id = u.role_id "

    ' Every value is bound as a parameter. withKind = False for the insight
    ' figures, which describe the whole filtered range.
    Private Shared Function BuildWhere(Optional withKind As Boolean = True) As String
        Dim sb As New System.Text.StringBuilder(
            "WHERE a.created_at >= @fromD AND a.created_at < @toD ")
        If _actionFilter <> ALL_ACTIONS Then sb.Append("AND a.action = @act ")
        If _roleFilter > 0 Then sb.Append("AND u.role_id = @rid ")
        If _roleFilter = -1 Then sb.Append("AND a.user_id IS NULL ")
        If _searchQuery <> "" Then
            sb.Append("AND (COALESCE(u.full_name,'') LIKE @q " &
                      "OR COALESCE(u.username,'') LIKE @q " &
                      "OR COALESCE(r.role_name,'') LIKE @q " &
                      "OR a.action LIKE @q " &
                      "OR COALESCE(a.details,'') LIKE @q) ")
        End If
        If withKind AndAlso _kindFilter.HasValue Then
            Dim routine As String = "'" & String.Join("','", RoutineActions) & "'"
            Dim alerts As String = "'" & String.Join("','", AlertActions) & "'"
            If _kindFilter.Value = ActionKind.Alert Then
                sb.Append("AND a.action IN (" & alerts & ") ")
            ElseIf _kindFilter.Value = ActionKind.Change Then
                sb.Append("AND a.action NOT IN (" & routine & ") AND a.action NOT IN (" & alerts & ") ")
            End If
        End If
        Return sb.ToString()
    End Function

    Private Shared Sub AddWhereParams(cmd As MySqlCommand)
        cmd.Parameters.AddWithValue("@fromD", _fromDate.Date)
        cmd.Parameters.AddWithValue("@toD", _toDate.Date.AddDays(1))
        If _actionFilter <> ALL_ACTIONS Then cmd.Parameters.AddWithValue("@act", _actionFilter)
        If _roleFilter > 0 Then cmd.Parameters.AddWithValue("@rid", _roleFilter)
        If _searchQuery <> "" Then cmd.Parameters.AddWithValue("@q", "%" & _searchQuery & "%")
    End Sub

    Private Shared Sub LoadPage()
        _rows.Clear()
        _totalRows = 0
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand("SELECT COUNT(*) " & JOINS & BuildWhere(), conn)
                    AddWhereParams(cmd)
                    _totalRows = Convert.ToInt32(cmd.ExecuteScalar())
                End Using

                Dim totalPages As Integer = Math.Max(1, CInt(Math.Ceiling(_totalRows / _pageSize)))
                If _currentPage > totalPages - 1 Then _currentPage = totalPages - 1
                If _currentPage < 0 Then _currentPage = 0

                Using cmd As New MySqlCommand(
                    "SELECT a.log_id, a.action, a.entity_type, a.entity_id, a.details, " &
                    "a.created_at, a.user_id, u.full_name, u.username, r.role_name " &
                    JOINS & BuildWhere() &
                    "ORDER BY a.created_at DESC, a.log_id DESC " &
                    "LIMIT @lim OFFSET @off", conn)
                    AddWhereParams(cmd)
                    cmd.Parameters.AddWithValue("@lim", _pageSize)
                    cmd.Parameters.AddWithValue("@off", _currentPage * _pageSize)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _rows.Add(New LogEntry With {
                                .LogId = SafeInt(rdr("log_id")),
                                .Action = SafeStr(rdr("action")),
                                .EntityType = SafeStr(rdr("entity_type")),
                                .EntityId = SafeInt(rdr("entity_id")),
                                .Details = SafeStr(rdr("details")),
                                .CreatedAt = If(IsDBNull(rdr("created_at")), DateTime.MinValue,
                                                Convert.ToDateTime(rdr("created_at"))),
                                .HasUser = Not IsDBNull(rdr("user_id")),
                                .FullName = SafeStr(rdr("full_name")),
                                .Username = SafeStr(rdr("username")),
                                .RoleName = SafeStr(rdr("role_name"))
                            })
                        End While
                    End Using
                End Using

                Using cmd As New MySqlCommand("SELECT COALESCE(MAX(log_id),0) FROM activity_logs", conn)
                    _maxLogId = Convert.ToInt32(cmd.ExecuteScalar())
                End Using
            End Using
            _lastRefresh = DateTime.Now
        Catch ex As Exception
            AppModal.Show("Could not load the activity log: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' Counts per action over the filtered range, classified here so the SQL
    ' and KindOf can never disagree about what an "alert" is.
    Private Shared Sub LoadInsights()
        _sumEvents = 0 : _sumChanges = 0 : _sumAlerts = 0 : _sumPeople = 0
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT a.action, COUNT(*) AS n " & JOINS & BuildWhere(False) & "GROUP BY a.action", conn)
                    AddWhereParams(cmd)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim n As Integer = SafeInt(rdr("n"))
                            _sumEvents += n
                            Select Case KindOf(SafeStr(rdr("action")))
                                Case ActionKind.Alert : _sumAlerts += n
                                Case ActionKind.Change : _sumChanges += n
                            End Select
                        End While
                    End Using
                End Using
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(DISTINCT a.user_id) " & JOINS & BuildWhere(False), conn)
                    AddWhereParams(cmd)
                    _sumPeople = SafeInt(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("AdminActivityLog LoadInsights", ex)
        End Try
    End Sub

    Private Shared Function SafeInt(o As Object) As Integer
        If o Is Nothing OrElse IsDBNull(o) Then Return 0
        Return Convert.ToInt32(o)
    End Function

    Private Shared Function SafeStr(o As Object) As String
        If o Is Nothing OrElse IsDBNull(o) Then Return ""
        Return o.ToString()
    End Function

    ' =========================================================================
    '  LIVE REFRESH
    ' =========================================================================
    Private Shared Sub StartLive()
        If _liveTimer IsNot Nothing Then
            _liveTimer.Stop()
            _liveTimer.Dispose()
        End If
        _liveTimer = New Timer With {.Interval = LIVE_MS}
        AddHandler _liveTimer.Tick, AddressOf LiveTick
        _liveTimer.Start()
    End Sub

    Private Shared Function IsLiveView() As Boolean
        Return _currentPage = 0 AndAlso _toDate.Date >= DateTime.Today
    End Function

    Private Shared Sub LiveTick(sender As Object, e As EventArgs)
        ' The screen was closed (ScreenHost disposes it): stop for good.
        If _scrollHost Is Nothing OrElse _scrollHost.IsDisposed OrElse
           _container Is Nothing OrElse _container.IsDisposed OrElse
           Not _container.Contains(_scrollHost) Then
            _liveTimer.Stop()
            Return
        End If
        If _liveDot IsNot Nothing Then _liveDot.Invalidate()
        If Not IsLiveView() Then Return
        ' Never redraw under a modal or while the window is minimised.
        Dim f As Form = _container.FindForm()
        If f Is Nothing OrElse Form.ActiveForm IsNot f OrElse f.WindowState = FormWindowState.Minimized Then Return
        Try
            Dim newest As Integer
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand("SELECT COALESCE(MAX(log_id),0) FROM activity_logs", conn)
                    newest = Convert.ToInt32(cmd.ExecuteScalar())
                End Using
            End Using
            If newest > _maxLogId Then
                ReQuery(resetPage:=False, animate:=False)
                Toast.Info(_container, "New activity just came in.")
            Else
                _lastRefresh = DateTime.Now
            End If
        Catch ex As Exception
            ErrorLog.Write("AdminActivityLog LiveTick", ex)
        End Try
    End Sub

    ' A small "● Live · updated 2:14 PM" tag; the dot breathes while live.
    Private Shared Function BuildLiveTag() As Control
        Dim tag As New BufferedPanel With {.Size = New Size(230, 24), .BackColor = Theme.Clear}
        AddHandler tag.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim live As Boolean = IsLiveView()
                Dim c As Color = If(live, Theme.Success, Theme.N350)
                Dim cy As Single = tag.Height / 2.0F
                If live AndAlso Motion.Enabled Then
                    Dim p As Double = Motion.Phase(1800)
                    Dim r As Single = CSng(3 + 5 * p)
                    Using br As New SolidBrush(Theme.Alpha(c, CInt(120 * (1 - p))))
                        g.FillEllipse(br, 8 - r, cy - r, r * 2, r * 2)
                    End Using
                End If
                Using br As New SolidBrush(c)
                    g.FillEllipse(br, 4.0F, cy - 4, 8, 8)
                End Using
                Dim text As String = If(live, "Live", "Paused") & "  ·  updated " &
                                     _lastRefresh.ToString("h:mm tt")
                If Not live Then text = "Not live  ·  showing past entries"
                TextRenderer.DrawText(g, text, Theme.Regular(9), New Point(18, 4),
                                      If(live, SubText, FaintText))
            End Sub
        Motion.Ticker(tag, 60)
        _liveDot = tag
        Return tag
    End Function

    ' =========================================================================
    '  RENDER
    ' =========================================================================
    Private Shared Sub Render()
        _container.SuspendLayout()
        _container.Controls.Clear()
        _reflowAttached = False
        _container.BackColor = MintBg

        Dim tableWrapper As New Panel With {.Dock = DockStyle.Fill, .BackColor = MintBg}

        Dim listArea As New BufferedPanel With {
            .Dock = DockStyle.Fill, .BackColor = MintBg,
            .Padding = New Padding(PanelRenderer.ContentInset)
        }
        AddHandler listArea.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        _scrollHost = New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .AutoScroll = True}

        Dim colHdr As Panel = BuildColHeader()
        colHdr.Dock = DockStyle.Top
        PanelRenderer.RoundTopBand(colHdr)

        Dim pagerBar As Panel = BuildPagerBar()
        pagerBar.Dock = DockStyle.Bottom

        Dim bottomPad As New Panel With {.Dock = DockStyle.Bottom, .Height = PAD_BOTTOM, .BackColor = Theme.Clear}

        listArea.Controls.Add(bottomPad)
        listArea.Controls.Add(pagerBar)
        listArea.Controls.Add(colHdr)
        listArea.Controls.Add(_scrollHost)
        colHdr.BringToFront()
        _scrollHost.BringToFront()
        _scrollHost.AutoScrollMinSize = New Size(0, 1)

        tableWrapper.Controls.Add(listArea)
        tableWrapper.Controls.Add(New Panel With {.Dock = DockStyle.Bottom, .Height = 16, .BackColor = MintBg})
        tableWrapper.Controls.Add(New Panel With {.Dock = DockStyle.Left, .Width = SIDE_PAD, .BackColor = MintBg})
        tableWrapper.Controls.Add(New Panel With {.Dock = DockStyle.Right, .Width = SIDE_PAD, .BackColor = MintBg})

        Dim insights As Panel = BuildInsightStrip()
        insights.Dock = DockStyle.Top

        Dim topRegion As Panel = BuildTopRegion()
        topRegion.Dock = DockStyle.Top

        _container.Controls.Add(tableWrapper)
        _container.Controls.Add(insights)
        _container.Controls.Add(topRegion)
        _container.ResumeLayout()

        PopulateRows()
        UpdatePager()
        UpdateInsights()
    End Sub

    ' =========================================================================
    '  TOP REGION  —  72px title bar + 56px filter bar
    ' =========================================================================
    Private Shared Function BuildTopRegion() As Panel
        Dim region As New Panel With {.BackColor = MintBg, .Height = 128}

        Dim titleBar As New Panel With {.Height = 72, .Dock = DockStyle.Top, .BackColor = Theme.Clear}

        Dim lblTitle As New Label With {
            .Text = "Activity Log", .Font = Theme.Bold(28), .ForeColor = MintDark,
            .AutoSize = True, .Location = New Point(SIDE_PAD, 16)
        }
        Dim liveTag As Control = BuildLiveTag()

        ' ── Search box ───────────────────────────────────────────────────────
        Dim searchWrap As New Panel With {
            .Size = New Size(300, 34), .BackColor = CardBg, .Cursor = Cursors.IBeam,
            .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }
        Dim searchFocused As Boolean = False
        AddHandler searchWrap.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Dim rc = searchWrap.ClientRectangle : rc.Inflate(-1, -1)
                Using b As New SolidBrush(CardBg)
                    e.Graphics.FillRoundedRectangle(b, rc, Theme.RadiusMd)
                End Using
                Using p As New Pen(If(searchFocused, MintPrimary, RowDivider), If(searchFocused, 1.8F, 1.0F))
                    e.Graphics.DrawRoundedRectangle(p, rc, Theme.RadiusMd)
                End Using
                Using p As New Pen(Theme.N350, 1.4F)
                    e.Graphics.DrawEllipse(p, 10, 10, 12, 12)
                    e.Graphics.DrawLine(p, 20, 20, 25, 25)
                End Using
            End Sub

        Dim txtSearch As New TextBox With {
            .Font = Theme.Regular(10), .BorderStyle = BorderStyle.None, .BackColor = CardBg,
            .ForeColor = SubText, .Text = SEARCH_PLACEHOLDER, .Location = New Point(34, 9), .Width = 254
        }

        If _searchTimer IsNot Nothing Then
            _searchTimer.Stop()
            _searchTimer.Dispose()
        End If
        _searchTimer = New Timer With {.Interval = 350}
        AddHandler _searchTimer.Tick,
            Sub()
                _searchTimer.Stop()
                ReQuery()
            End Sub

        AddHandler txtSearch.Enter,
            Sub()
                searchFocused = True
                If txtSearch.Text = SEARCH_PLACEHOLDER Then
                    txtSearch.Text = ""
                    txtSearch.ForeColor = Theme.N800
                End If
                searchWrap.Invalidate()
            End Sub
        AddHandler txtSearch.Leave,
            Sub()
                searchFocused = False
                If String.IsNullOrWhiteSpace(txtSearch.Text) Then
                    txtSearch.Text = SEARCH_PLACEHOLDER
                    txtSearch.ForeColor = SubText
                End If
                searchWrap.Invalidate()
            End Sub
        AddHandler txtSearch.TextChanged,
            Sub()
                If txtSearch.Text = SEARCH_PLACEHOLDER Then Return
                _searchQuery = txtSearch.Text.Trim()
                _searchTimer.Stop()
                _searchTimer.Start()
            End Sub
        AddHandler searchWrap.Click, Sub() txtSearch.Focus()
        searchWrap.Controls.Add(txtSearch)

        AddHandler titleBar.Resize,
            Sub()
                searchWrap.Left = titleBar.Width - searchWrap.Width - SIDE_PAD
                searchWrap.Top = (titleBar.Height - searchWrap.Height) \ 2
                liveTag.Left = lblTitle.Right + 14
                liveTag.Top = lblTitle.Top + (lblTitle.Height - liveTag.Height) \ 2 + 2
            End Sub

        titleBar.Controls.Add(lblTitle)
        titleBar.Controls.Add(liveTag)
        titleBar.Controls.Add(searchWrap)

        ' ── Filter bar ───────────────────────────────────────────────────────
        Dim filterBar As New Panel With {.Height = 56, .Dock = DockStyle.Top, .BackColor = Theme.Clear}

        Dim lblFrom As New Label With {
            .Text = "From", .Font = Theme.Regular(9.5F), .ForeColor = SubText,
            .AutoSize = True, .Location = New Point(SIDE_PAD, 19), .BackColor = Theme.Clear
        }
        Dim boxFrom As Panel = Nothing, boxTo As Panel = Nothing
        Dim setFrom As Action(Of Date) = Nothing, setTo As Action(Of Date) = Nothing

        boxFrom = FilterFields.MakeDateField(132, _fromDate,
            Sub(d As Date)
                _fromDate = d
                If _fromDate > _toDate Then
                    _toDate = _fromDate
                    setTo(_toDate)
                End If
                ReQuery()
            End Sub, setFrom)
        boxFrom.Location = New Point(SIDE_PAD + 44, 11)

        Dim lblTo As New Label With {
            .Text = "To", .Font = Theme.Regular(9.5F), .ForeColor = SubText,
            .AutoSize = True, .Location = New Point(boxFrom.Right + 16, 19), .BackColor = Theme.Clear
        }
        boxTo = FilterFields.MakeDateField(132, _toDate,
            Sub(d As Date)
                _toDate = d
                If _toDate < _fromDate Then
                    _fromDate = _toDate
                    setFrom(_fromDate)
                End If
                ReQuery()
            End Sub, setTo)
        boxTo.Location = New Point(boxFrom.Right + 44, 11)

        ' Role: who did it, by department.
        Dim lblRole As New Label With {
            .Text = "Role", .Font = Theme.Regular(9.5F), .ForeColor = SubText,
            .AutoSize = True, .Location = New Point(boxTo.Right + 24, 19), .BackColor = Theme.Clear
        }
        Dim roleNames As List(Of String) = _roles.Select(Function(r) r.Name).ToList()
        Dim roleIdx As Integer = Math.Max(0, _roles.FindIndex(Function(r) r.RoleId = _roleFilter))
        Dim boxRole As Panel = FilterFields.MakeSelectField(roleNames, 160, roleIdx,
            Sub(i As Integer)
                _roleFilter = If(i >= 0 AndAlso i < _roles.Count, _roles(i).RoleId, 0)
                ReQuery()
            End Sub)
        boxRole.Location = New Point(boxTo.Right + 64, 11)

        Dim lblAction As New Label With {
            .Text = "Action", .Font = Theme.Regular(9.5F), .ForeColor = SubText,
            .AutoSize = True, .Location = New Point(boxRole.Right + 24, 19), .BackColor = Theme.Clear
        }
        ' _actions holds the raw values; the list shows the friendly words.
        Dim actionNames As New List(Of String)
        For i As Integer = 0 To _actions.Count - 1
            actionNames.Add(If(i = 0, _actions(i), FriendlyAction(_actions(i))))
        Next
        Dim selIdx As Integer = Math.Max(0, _actions.IndexOf(_actionFilter))
        Dim boxAction As Panel = FilterFields.MakeSelectField(actionNames, 220, selIdx,
            Sub(i As Integer)
                _actionFilter = If(i >= 0 AndAlso i < _actions.Count, _actions(i), ALL_ACTIONS)
                ReQuery()
            End Sub)
        boxAction.Location = New Point(boxRole.Right + 76, 11)

        filterBar.Controls.AddRange({lblFrom, boxFrom, lblTo, boxTo, lblRole, boxRole, lblAction, boxAction})

        region.Controls.Add(filterBar)
        region.Controls.Add(titleBar)
        Return region
    End Function

    ' =========================================================================
    '  INSIGHT STRIP  —  what happened in the range, at a glance
    ' =========================================================================
    Private Shared Function BuildInsightStrip() As Panel
        Dim bar As New Panel With {
            .Height = PageKit.KpiStripH, .BackColor = MintBg,
            .Padding = PageKit.KpiStripPadding(SIDE_PAD)
        }
        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 4, .RowCount = 1,
            .BackColor = Theme.Clear, .CellBorderStyle = TableLayoutPanelCellBorderStyle.None
        }
        For i As Integer = 0 To 3
            grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25.0F))
        Next
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100))

        _cardEvents = MakeInsightCard("All events", Icons.History, Tone.Brand,
                                      "click to show everything", Nothing)
        _cardChanges = MakeInsightCard("Changes made", Icons.Edit, Tone.Info,
                                       "edits, approvals, stock, money", ActionKind.Change)
        _cardAlerts = MakeInsightCard("Needs attention", Icons.Warning, Tone.Danger,
                                      "voids, refunds, deletions, denied access", ActionKind.Alert)
        _cardPeople = New KpiCard With {
            .Dock = DockStyle.Fill, .Margin = New Padding(0),
            .Caption = "People active", .Glyph = Icons.People, .ChipTone = Tone.Success,
            .Footnote = "different users in the range"}

        grid.Controls.Add(_cardEvents, 0, 0)
        grid.Controls.Add(_cardChanges, 1, 0)
        grid.Controls.Add(_cardAlerts, 2, 0)
        grid.Controls.Add(_cardPeople, 3, 0)
        bar.Controls.Add(grid)
        Return bar
    End Function

    ' Clicking a card filters the list to that kind; clicking it again (or
    ' "All events") clears the filter.
    Private Shared Function MakeInsightCard(caption As String, glyph As String, chip As Tone,
                                            foot As String, kind As ActionKind?) As KpiCard
        Dim card As New KpiCard With {
            .Dock = DockStyle.Fill, .Margin = New Padding(0),
            .Caption = caption, .Glyph = glyph, .ChipTone = chip, .Footnote = foot,
            .Clickable = True}
        AddHandler card.Click,
            Sub()
                If kind.HasValue AndAlso _kindFilter.HasValue AndAlso _kindFilter.Value = kind.Value Then
                    _kindFilter = Nothing
                Else
                    _kindFilter = kind
                End If
                ReQuery()
            End Sub
        Return card
    End Function

    Private Shared Sub UpdateInsights()
        If _cardEvents Is Nothing OrElse _cardEvents.IsDisposed Then Return
        _cardEvents.Value = _sumEvents
        _cardChanges.Value = _sumChanges
        _cardAlerts.Value = _sumAlerts
        _cardPeople.Value = _sumPeople
        _cardEvents.Selected = Not _kindFilter.HasValue
        _cardChanges.Selected = _kindFilter.HasValue AndAlso _kindFilter.Value = ActionKind.Change
        _cardAlerts.Selected = _kindFilter.HasValue AndAlso _kindFilter.Value = ActionKind.Alert
        _cardAlerts.Footnote = If(_cardAlerts.Selected, "showing these only · click to clear",
                                  "voids, refunds, deletions, denied access")
        _cardChanges.Footnote = If(_cardChanges.Selected, "showing these only · click to clear",
                                   "edits, approvals, stock, money")
        _cardEvents.Footnote = If(_cardEvents.Selected, "everything in the range", "click to show everything")
    End Sub

    ' =========================================================================
    '  COLUMN HEADER  (must match BuildDataRow)
    ' =========================================================================
    Private Shared ReadOnly ColStops As Double() = {0.0, 0.13, 0.38, 0.65}

    Private Shared Function BuildColHeader() As Panel
        Dim hdr As New Panel With {.Height = Theme.HeaderRowH, .BackColor = Theme.N100}
        Dim labels As Label() = {
            PageKit.ColLabel("TIME"),
            PageKit.ColLabel("WHO  (NAME · USERNAME · ROLE)"),
            PageKit.ColLabel("ACTION"),
            PageKit.ColLabel("DETAILS")
        }
        For Each l In labels
            l.Top = 13
        Next
        hdr.Controls.AddRange(labels)
        AddHandler hdr.Resize,
            Sub()
                Dim w = hdr.Width
                labels(0).Left = 30
                For i As Integer = 1 To labels.Length - 1
                    labels(i).Left = CInt(w * ColStops(i))
                Next
            End Sub
        Return hdr
    End Function

    ' =========================================================================
    '  ROWS
    ' =========================================================================
    Private Shared Sub PopulateRows()
        If _scrollHost Is Nothing Then Return

        _scrollHost.SuspendLayout()
        _scrollHost.Controls.Clear()

        If _reflowAttached Then
            RemoveHandler _scrollHost.Resize, AddressOf ReflowScrollHost
            _reflowAttached = False
        End If

        If _rows.Count = 0 Then
            Dim filtered As Boolean = _searchQuery <> "" OrElse _actionFilter <> ALL_ACTIONS OrElse
                                      _roleFilter <> 0 OrElse _kindFilter.HasValue
            _scrollHost.Controls.Add(PageKit.EmptyHost(
                If(filtered, "No activity matches the current filters.",
                   "No activity recorded in this date range."), Icons.List))
        Else
            Dim y As Integer = 4
            Dim lastDay As Date = Date.MinValue
            For Each r As LogEntry In _rows
                Dim thisDay As Date = r.CreatedAt.Date
                If thisDay <> lastDay Then
                    lastDay = thisDay
                    Dim sep As Panel = BuildDaySeparator(thisDay)
                    sep.Location = New Point(0, y)
                    sep.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                    _scrollHost.Controls.Add(sep)
                    sep.Width = _scrollHost.ClientSize.Width - 4
                    y += DAY_SEP_H
                End If

                Dim row As Panel = BuildDataRow(r, ROW_H)
                row.Location = New Point(0, y)
                row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                _scrollHost.Controls.Add(row)
                row.Width = _scrollHost.ClientSize.Width - 4
                y += ROW_H
            Next

            If Not _reflowAttached Then
                _reflowAttached = True
                AddHandler _scrollHost.Resize, AddressOf ReflowScrollHost
            End If
        End If

        _scrollHost.ResumeLayout()
        _scrollHost.Invalidate(True)
    End Sub

    Private Shared Sub ReflowScrollHost(sender As Object, e As EventArgs)
        If _scrollHost Is Nothing Then Return
        Dim w As Integer = _scrollHost.ClientSize.Width - 4
        For Each c As Control In _scrollHost.Controls
            c.Width = w
        Next
    End Sub

    Private Shared Function BuildDataRow(r As LogEntry, height As Integer) As Panel
        Dim p As New BufferedPanel With {.Height = height, .BackColor = Theme.Clear}
        Dim kind As ActionKind = KindOf(r.Action)
        Dim sev = SeverityOf(r.Action)

        AddHandler p.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                If TypeOf p.Tag Is Boolean AndAlso CBool(p.Tag) Then
                    Using br As New SolidBrush(RowHover)
                        e.Graphics.FillRoundedRectangle(br, New Rectangle(8, 3, p.Width - 16, height - 6), Theme.RadiusMd)
                    End Using
                End If
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 20, p.Height - 1, p.Width - 20, p.Height - 1)
                End Using
                ' Accent bar: alerts and changes can be found by eye; routine
                ' sign-ins stay quiet.
                If sev.notable Then
                    Using br As New SolidBrush(sev.fore)
                        e.Graphics.FillRoundedRectangle(br, New Rectangle(18, (height - 24) \ 2, 3, 24), 2)
                    End Using
                End If
            End Sub

        ' ── WHEN ── time, with "5m ago" under it
        Dim lblTime As New Label With {
            .Text = If(r.CreatedAt = DateTime.MinValue, "—", r.CreatedAt.ToString("h:mm tt")),
            .Font = Theme.Semibold(10), .ForeColor = Theme.N800, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblAgo As New Label With {
            .Text = RelativeTime(r.CreatedAt), .Font = Theme.Regular(8.5F),
            .ForeColor = FaintText, .AutoSize = True, .BackColor = Theme.Clear
        }

        ' ── WHO ── avatar, name, @username, role chip
        Dim roleName As String = If(r.HasUser, r.RoleName, "")
        Dim avatar As Control = RoleStyle.Avatar(If(r.HasUser, r.FullName, "System"), r.Username, roleName, 34)
        Dim lblName As New Label With {
            .Text = If(Not r.HasUser, "System", If(r.FullName = "", "(deleted user)", r.FullName)),
            .Font = Theme.Semibold(10.5F), .ForeColor = If(r.HasUser, MintDark, FaintText),
            .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblUser As New Label With {
            .Text = If(r.HasUser AndAlso r.Username <> "", "@" & r.Username, "no user signed in"),
            .Font = Theme.Regular(8.5F), .ForeColor = FaintText, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim chip As StatusBadge = RoleStyle.Chip(If(roleName = "", "No role", roleName))
        chip.Visible = r.HasUser          ' "System" already says it: no chip

        ' ── WHAT ── kind glyph + action words
        Dim glyphTone As Tone = If(kind = ActionKind.Alert, Tone.Danger,
                                If(kind = ActionKind.Change, Tone.Info, Tone.Neutral))
        Dim glyphChar As String = If(kind = ActionKind.Alert, Icons.Warning,
                                  If(kind = ActionKind.Change, Icons.Edit, Icons.Check))
        Dim actGlyph As New BufferedPanel With {.Size = New Size(26, 26), .BackColor = Theme.Clear}
        AddHandler actGlyph.Paint,
            Sub(s, e)
                Dim c = StatusBadge.Colors(glyphTone)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Using br As New SolidBrush(c.bg)
                    e.Graphics.FillRoundedRectangle(br, New Rectangle(0, 0, 25, 25), Theme.RadiusMd)
                End Using
                TextRenderer.DrawText(e.Graphics, glyphChar, Icons.IconFont(13), New Rectangle(0, 0, 26, 26), c.text,
                                      TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End Sub
        Dim lblAction As New Label With {
            .Text = FriendlyAction(r.Action), .Font = Theme.Semibold(10.5F),
            .ForeColor = If(kind = ActionKind.Routine, SubText, sev.fore),
            .AutoSize = False, .AutoEllipsis = True, .Height = 20, .BackColor = Theme.Clear
        }

        Dim lblDetails As New Label With {
            .Text = If(r.Details = "", "—", r.Details), .Font = Theme.Regular(10),
            .ForeColor = If(r.Details = "", FaintText, Theme.N800),
            .AutoSize = False, .AutoEllipsis = True, .Height = 20, .BackColor = Theme.Clear
        }

        Dim actTip As New ToolTip With {.InitialDelay = 300}
        AddHandler p.Disposed, Sub() actTip.Dispose()
        actTip.SetToolTip(lblAction, FriendlyAction(r.Action) & "  (" & r.Action & ")")
        p.Controls.AddRange({lblTime, lblAgo, avatar, lblName, lblUser, chip, actGlyph, lblAction, lblDetails})

        AddHandler p.Resize,
            Sub()
                Dim w = p.Width
                Dim twoTop As Integer = (height - (lblTime.PreferredHeight + lblAgo.PreferredHeight)) \ 2
                lblTime.Left = 30 : lblTime.Top = twoTop
                lblAgo.Left = 30 : lblAgo.Top = lblTime.Bottom

                Dim wx As Integer = CInt(w * ColStops(1))
                avatar.Left = wx : avatar.Top = (height - avatar.Height) \ 2
                Dim nx As Integer = avatar.Right + 10
                Dim nameTop As Integer = (height - (lblName.PreferredHeight + lblUser.PreferredHeight)) \ 2
                Dim whoW As Integer = CInt(w * ColStops(2)) - nx - 12
                Dim nameMax As Integer = Math.Max(40, whoW - chip.Width - 8)
                TextFit.Clamp(lblName, Math.Min(lblName.PreferredWidth, nameMax))
                lblName.Left = nx : lblName.Top = nameTop
                lblUser.Left = nx : lblUser.Top = nameTop + lblName.Height
                chip.Left = lblName.Right + 8 : chip.Top = lblName.Top + (lblName.Height - chip.Height) \ 2

                Dim ax As Integer = CInt(w * ColStops(2))
                actGlyph.Left = ax : actGlyph.Top = (height - actGlyph.Height) \ 2
                lblAction.Left = actGlyph.Right + 8
                lblAction.Top = (height - lblAction.Height) \ 2
                lblAction.Width = Math.Max(40, CInt(w * ColStops(3)) - lblAction.Left - 12)

                lblDetails.Left = CInt(w * ColStops(3))
                lblDetails.Top = (height - lblDetails.Height) \ 2
                lblDetails.Width = Math.Max(40, w - lblDetails.Left - 24)
            End Sub

        ' The full details on hover: rows clamp long text with "...".
        If r.Details <> "" Then
            Dim tip As New ToolTip With {.InitialDelay = 300}
            tip.SetToolTip(lblDetails, r.Details)
            AddHandler p.Disposed, Sub() tip.Dispose()
        End If

        PropagateHover(p)
        Return p
    End Function

    Private Shared Function RelativeTime(t As DateTime) As String
        If t = DateTime.MinValue Then Return ""
        Dim span As TimeSpan = DateTime.Now - t
        If span.TotalSeconds < 60 Then Return "just now"
        If span.TotalMinutes < 60 Then Return Math.Floor(span.TotalMinutes).ToString("0") & "m ago"
        If span.TotalHours < 24 Then Return Math.Floor(span.TotalHours).ToString("0") & "h ago"
        If span.TotalDays < 7 Then Return Math.Floor(span.TotalDays).ToString("0") & "d ago"
        Return t.ToString("MMM d")
    End Function

    ' "Today" and "Yesterday" are named rather than dated.
    Private Shared Function BuildDaySeparator(d As Date) As Panel
        Dim p As New BufferedPanel With {.Height = DAY_SEP_H, .BackColor = Theme.Clear}

        Dim caption As String
        If d = Date.Today Then
            caption = "Today  ·  " & d.ToString("MMM d, yyyy")
        ElseIf d = Date.Today.AddDays(-1) Then
            caption = "Yesterday  ·  " & d.ToString("MMM d, yyyy")
        Else
            caption = d.ToString("dddd  ·  MMM d, yyyy")
        End If

        Dim lbl As New Label With {
            .Text = caption, .Font = Theme.Semibold(9.5F), .ForeColor = TintMint.fore,
            .AutoSize = True, .Location = New Point(30, DAY_SEP_H - 22), .BackColor = Theme.Clear
        }
        p.Controls.Add(lbl)

        AddHandler p.Paint,
            Sub(sn, e)
                Dim x As Integer = lbl.Right + 12
                Dim yy As Integer = DAY_SEP_H - 22 + lbl.Height \ 2
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, x, yy, p.Width - 24, yy)
                End Using
            End Sub
        Return p
    End Function

    ' =========================================================================
    '  PAGER
    ' =========================================================================
    Private Shared Function BuildPagerBar() As Panel
        Dim wrapper As New Panel With {.Height = 52, .BackColor = Theme.Clear}
        AddHandler wrapper.Paint,
            Sub(s, e)
                Using dp As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(dp, 0, 0, wrapper.Width, 0)
                End Using
            End Sub

        _btnPrev = PageKit.PagerButton("‹")
        _btnNext = PageKit.PagerButton("›")
        _lblPageInfo = New Label With {
            .Font = Theme.Regular(9.5F), .ForeColor = SubText, .AutoSize = True, .BackColor = Theme.Clear
        }

        Dim layoutPager As Action =
            Sub()
                Dim cx As Integer = wrapper.Width \ 2
                _btnPrev.Left = cx - _btnPrev.Width - _lblPageInfo.Width \ 2 - 8
                _btnPrev.Top = (wrapper.Height - _btnPrev.Height) \ 2
                _lblPageInfo.Left = cx - _lblPageInfo.Width \ 2
                _lblPageInfo.Top = (wrapper.Height - _lblPageInfo.Height) \ 2
                _btnNext.Left = cx + _lblPageInfo.Width \ 2 + 8
                _btnNext.Top = (wrapper.Height - _btnNext.Height) \ 2
            End Sub
        AddHandler wrapper.Resize, Sub() layoutPager()
        AddHandler _lblPageInfo.SizeChanged, Sub() layoutPager()

        AddHandler _btnPrev.Click,
            Sub()
                If _currentPage > 0 Then
                    _currentPage -= 1
                    ReQuery(resetPage:=False)
                End If
            End Sub
        AddHandler _btnNext.Click,
            Sub()
                Dim totalPages As Integer = Math.Max(1, CInt(Math.Ceiling(_totalRows / _pageSize)))
                If _currentPage < totalPages - 1 Then
                    _currentPage += 1
                    ReQuery(resetPage:=False)
                End If
            End Sub

        wrapper.Controls.AddRange({_btnPrev, _lblPageInfo, _btnNext})
        Return wrapper
    End Function

    Private Shared Sub UpdatePager()
        If _lblPageInfo Is Nothing Then Return
        Dim totalPages As Integer = Math.Max(1, CInt(Math.Ceiling(_totalRows / _pageSize)))
        If _totalRows = 0 Then
            _lblPageInfo.Text = "No entries"
        Else
            Dim firstRow As Integer = _currentPage * _pageSize + 1
            Dim lastRow As Integer = Math.Min(_totalRows, firstRow + _rows.Count - 1)
            _lblPageInfo.Text =
                $"Showing {firstRow:N0}–{lastRow:N0} of {_totalRows:N0}   ·   Page {_currentPage + 1} of {totalPages}"
        End If
        _btnPrev.Enabled = (_currentPage > 0)
        _btnNext.Enabled = (_currentPage < totalPages - 1)
        If _lblPageInfo.Parent IsNot Nothing Then _lblPageInfo.Parent.PerformLayout()
        If _liveDot IsNot Nothing Then _liveDot.Invalidate()
    End Sub

    ' =========================================================================
    '  ACTION PRESENTATION
    ' =========================================================================
    ' Colour for an action, and whether it is worth an accent bar.
    Public Shared Function SeverityOf(action As String) As (fore As Color, notable As Boolean)
        Dim a As String = If(action, "").ToUpperInvariant()
        Select Case KindOf(a)
            Case ActionKind.Routine : Return (SubText, False)
            Case ActionKind.Alert : Return (TintRed.fore, True)
        End Select
        Select Case a
            Case "CASH_PAYIN", "CASH_PAYOUT", "CASH_DROP", "SHIFT_CLOSE", "PO_PAID",
                 "STOCK_ADJUST", "DISCOUNT_APPROVED"
                Return (TintAmber.fore, True)
            Case "USER_CREATE", "USER_ENABLE", "USER_APPROVE", "REQUEST_APPROVE",
                 "PAYREQ_APPROVE", "LEDGER_ENTRY_RESTORED", "ARCHIVE_RESTORE"
                Return (TintMint.fore, True)
            Case "USER_RESET_PW", "USER_PASSWORD_RESET", "REPORT_EXPORT", "BACKUP_CREATE"
                Return (TintBlue.fore, True)
        End Select
        Return (MintDark, True)
    End Function

    ' Every action the system records, in the words a person would use.
    ' Public: Settings > My Activity and the Admin dashboard use the same words.
    Public Shared Function FriendlyAction(action As String) As String
        Dim a As String = If(action, "").ToUpperInvariant()
        Select Case a
            ' ── Access ──────────────────────────────────────────────────
            Case "LOGIN" : Return "Signed in"
            Case "LOGOUT" : Return "Signed out"
            Case "PASSWORD_CHANGE" : Return "Changed own password"
            Case "PASSWORD_OTP_SENT" : Return "Sent password code"
            Case "ADMIN_REAUTH_FAILED" : Return "Failed admin password check"
            Case "EMAIL_FAILED" : Return "Email not sent"
            Case "LOGIN_LOCKOUT" : Return "Locked out (wrong passwords)"
            Case "PERMISSION_DENIED" : Return "Tried an action not allowed"
            Case "APPROVAL_DENIED" : Return "Admin approval refused"
            Case "SCREEN_LOCKED" : Return "Screen locked (idle)"
            Case "SCREEN_UNLOCKED" : Return "Screen unlocked"
            Case "ADMIN_SIGN_OUT" : Return "Signed out by an Admin"

            ' ── Accounts ────────────────────────────────────────────────
            Case "USER_CREATE" : Return "Created user"
            Case "USER_EDIT" : Return "Edited user"
            Case "USER_ENABLE" : Return "Enabled user"
            Case "USER_DISABLE" : Return "Disabled user"
            Case "USER_RESET_PW" : Return "Set a new password"
            Case "USER_PASSWORD_RESET" : Return "Issued temporary password"
            Case "USER_RESET_DISMISS" : Return "Dismissed reset request"
            Case "USER_APPROVE" : Return "Approved sign-up"
            Case "USER_REJECT" : Return "Rejected sign-up"
            Case "SIGN-UP REQUESTED" : Return "Requested sign-up"

            ' ── Selling ─────────────────────────────────────────────────
            Case "SALE_COMPLETE" : Return "Completed sale"
            Case "SALE_VOID" : Return "Voided sale"
            Case "SALE_REFUND" : Return "Refunded sale"
            Case "SALE_HOLD" : Return "Held sale"
            Case "SALE_RETRIEVE" : Return "Retrieved held sale"
            Case "DISCOUNT_APPROVED" : Return "Discount approved by Admin"
            Case "PAYREQ_ADD" : Return "Asked to add a payment method"
            Case "PAYREQ_REMOVE" : Return "Asked to remove a payment method"
            Case "PAYREQ_APPROVE" : Return "Approved payment method request"
            Case "PAYREQ_REJECT" : Return "Rejected payment method request"

            ' ── Cash drawer ─────────────────────────────────────────────
            Case "SHIFT_OPEN" : Return "Opened drawer"
            Case "SHIFT_CLOSE" : Return "Closed drawer"
            Case "SHIFT_CLOSED_ON_EXIT" : Return "Drawer closed on exit"
            Case "CASH_PAYIN" : Return "Cash pay-in"
            Case "CASH_PAYOUT" : Return "Cash pay-out"
            Case "CASH_DROP" : Return "Cash drop"

            ' ── Stock ───────────────────────────────────────────────────
            Case "PRODUCT_ADD" : Return "Added product"
            Case "PRODUCT_EDIT" : Return "Edited product"
            Case "PRODUCT_DELETE" : Return "Deleted product"
            Case "STOCK_ADJUST" : Return "Adjusted stock"
            Case "STOCK_PUTAWAY" : Return "Put away stock"
            Case "STOCKREQ_RAISE" : Return "Raised stock request"
            Case "STOCKREQ_CONVERT" : Return "Turned stock request into purchase request"
            Case "STOCKREQ_REJECT" : Return "Rejected stock request"

            ' ── Buying ──────────────────────────────────────────────────
            Case "REQUEST_RAISE" : Return "Raised purchase request"
            Case "REQUEST_EDIT" : Return "Edited purchase request"
            Case "REQUEST_REMOVE" : Return "Withdrew purchase request"
            Case "REQUEST_APPROVE" : Return "Approved purchase request"
            Case "REQUEST_REJECT" : Return "Rejected purchase request"
            Case "PO_CREATE" : Return "Created purchase order"
            Case "PO_ORDERED" : Return "Marked PO ordered"
            Case "PO_RECEIVED" : Return "Received purchase order"
            Case "PO_CANCELLED" : Return "Cancelled purchase order"
            Case "PO_PAID" : Return "Paid purchase order"
            Case "QUOTE_CREATE" : Return "Created price quotation"
            Case "QUOTE_ACCEPTED" : Return "Accepted price quotation"
            Case "QUOTE_SENT" : Return "Sent price quotation"
            Case "QUOTE_REJECTED" : Return "Rejected price quotation"
            Case "QUOTE_DRAFT" : Return "Reverted price quotation to draft"
            Case "QUOTE_EXPIRED" : Return "Price quotation expired"
            Case "QUOTE_DELETE" : Return "Deleted price quotation"
            Case "SUPPLIER_ADD" : Return "Added supplier"
            Case "SUPPLIER_EDIT" : Return "Edited supplier"
            Case "SUPPLIER_DELETE" : Return "Deleted supplier"
            Case "DELIVERY_ISSUE_OPEN" : Return "Reopened delivery issue"
            Case "DELIVERY_ISSUE_RETURNED_TO_SUPPLIER" : Return "Returned faulty items to supplier"
            Case "DELIVERY_ISSUE_REPLACED" : Return "Supplier replaced faulty items"
            Case "DELIVERY_ISSUE_CREDITED" : Return "Supplier credited faulty items"
            Case "DELIVERY_ISSUE_CLOSED" : Return "Closed delivery issue"

            ' ── Books ───────────────────────────────────────────────────
            Case "LEDGER_ENTRY_DELETED" : Return "Removed ledger entry"
            Case "LEDGER_ENTRY_RESTORED" : Return "Restored ledger entry"

            ' ── Master data & settings ──────────────────────────────────
            Case "CATEGORY_ADD" : Return "Added category"
            Case "CATEGORY_EDIT" : Return "Renamed category"
            Case "CATEGORY_DELETE" : Return "Deleted category"
            Case "CATEGORY_MERGE" : Return "Merged categories"
            Case "FORMULA_ADD" : Return "Added color formula"
            Case "FORMULA_EDIT" : Return "Edited color formula"
            Case "FORMULA_DELETE" : Return "Deleted color formula"
            Case "PAYMETHOD_ADD" : Return "Added payment method"
            Case "PAYMETHOD_EDIT" : Return "Edited payment method"
            Case "PAYMETHOD_DELETE" : Return "Deleted payment method"
            Case "SETTINGS_UPDATE" : Return "Updated store settings"
            Case "REPORT_EXPORT" : Return "Exported report"
            Case "SIGNATORIES_UPDATE" : Return "Updated report signatories"
            Case "BACKUP_CREATE" : Return "Backed up database"
            Case "BACKUP_RESTORE" : Return "Restored database from backup"
            Case "ARCHIVE_RESTORE" : Return "Restored from Recycle Bin"
            Case "ARCHIVE_PURGE" : Return "Deleted forever from Recycle Bin"

            Case Else
                ' Genuinely new action: "SOME_THING" -> "Some thing"
                If a = "" Then Return "—"
                Dim s As String = a.Replace("_", " ").ToLower()
                Return Char.ToUpper(s(0)) & s.Substring(1)
        End Select
    End Function

    ' =========================================================================
    '  SHARED HELPERS
    ' =========================================================================
    Private Shared Sub PropagateHover(row As Panel)
        AddHandler row.MouseEnter, Sub() SetRowHover(row, True)
        AddHandler row.MouseLeave, Sub() SetRowHover(row, False)
        For Each ctrl As Control In row.Controls
            AddHandler ctrl.MouseEnter, Sub() SetRowHover(row, True)
            AddHandler ctrl.MouseLeave,
                Sub()
                    Dim pos = row.PointToClient(Cursor.Position)
                    SetRowHover(row, row.ClientRectangle.Contains(pos))
                End Sub
        Next
    End Sub

    Private Shared Sub SetRowHover(row As Panel, on_ As Boolean)
        row.Tag = on_
        row.Invalidate()
    End Sub

End Class
