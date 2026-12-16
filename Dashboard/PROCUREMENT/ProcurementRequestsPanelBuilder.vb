Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Globalization
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  ProcurementRequestsPanelBuilder  —  Procurement ▸ Purchase Requests
'
'  Two tabs (StockRequests.vb has the flow):
'
'  STOCK REQUESTS FROM INVENTORY
'    What Inventory asked for. Never seen by the admin.
'    Tick box         pick one or more waiting Stock Requests.
'    Create PR from selected / Create PR   the request form, pre-loaded with
'                     their lines (same product merged); on send they are
'                     linked to the PR and become Converted.
'    Reject           with a reason, shown to Inventory.
'
'  MY PURCHASE REQUESTS (PR)
'    Procurement's PRs. A PR waits for the ADMIN to approve or reject it, and
'    only approved PRs can be quoted or ordered.
'    + New PR         the request form (PurchaseRequestModal): purpose, products,
'                     quantities and estimated unit costs. Sent for approval.
'    Create PO        on an Approved PR: opens the New PO form with it.
'    Edit / Remove    on the user's own PR while it is still Pending.
'
'  Row click shows the request in full (RequestReviewModal, read-only here).
'
'  Search (request no., person, purpose, product), From / To (date sent) and a
'  Status filter narrow the list. Same frame as Procurement ▸ Reports.
' =============================================================================
Public Class ProcurementRequestsPanelBuilder

    ' ── PALETTE ───────────────────────────────────────────────────────────────
    Private Shared ReadOnly MintDark As Color = Theme.Dark
    Private Shared ReadOnly MintPrimary As Color = Theme.Primary
    Private Shared ReadOnly MintDeep As Color = Theme.Deep
    Private Shared ReadOnly MintBg As Color = Theme.PageBg
    Private Shared ReadOnly CardBg As Color = Theme.White
    Private Shared ReadOnly SubText As Color = Theme.SubText
    Private Shared ReadOnly FaintText As Color = Theme.FaintText
    Private Shared ReadOnly RowDivider As Color = Theme.RowDivider
    Private Shared ReadOnly RowHover As Color = Theme.RowHover
    Private Shared ReadOnly AccentRed As Color = Theme.Danger
    Private Shared ReadOnly AccentAmber As Color = Theme.Warning
    Private Shared ReadOnly Peso As String = ChrW(8369)

    Private Const SEARCH_PLACEHOLDER As String = "Search request, person or product"
    Private Const SIDE_PAD As Integer = 24
    Private Shared ReadOnly ROW_H As Integer = Theme.Dense(64, 54)
    Private Shared ReadOnly SUMMARY_H As Integer = Theme.KpiH
    Private Const MAX_PAGE_SIZE As Integer = 50
    ' title 72 + filters 56 + summary (140+12) + spacers 16+16 + card padding 2
    ' + colHeader 44 + pagerBar 52 + bottomPad 12
    Private Shared ReadOnly CHROME_H As Integer = 422 - Theme.KpiSaved

    ' Column x positions as a share of the row width (header and rows alike).
    Private Const X_REF As Single = 0.12F
    Private Const X_BY As Single = 0.22F
    Private Const X_PURPOSE As Single = 0.36F
    Private Const X_TOTAL_END As Single = 0.73F
    Private Const X_STATUS As Single = 0.75F
    Private Const X_ACTION As Single = 0.86F

    Private Const ALL_STATUSES As String = "All statuses"
    ' Filter label -> stored status. "Ordered" reads better than "Converted".
    Private Shared ReadOnly PrStatusFilters As String(,) = {
        {"Pending", "Pending"}, {"Approved", "Approved"}, {"Rejected", "Rejected"},
        {"Quoted", "Quoted"}, {"Ordered", "Converted"}}
    Private Shared ReadOnly StockStatusFilters As String(,) = {
        {"Waiting", "Pending"}, {"Converted to PR", "Converted"}, {"Rejected", "Rejected"}}

    Private Const TAB_STOCK As Integer = 0
    Private Const TAB_PR As Integer = 1
    Private Shared ReadOnly TabNames As String() = {"Stock Requests from Inventory", "My Purchase Requests (PR)"}

    Private Shared Function StatusFilters() As String(,)
        Return If(_tab = TAB_STOCK, StockStatusFilters, PrStatusFilters)
    End Function

    Private Class ReqRow
        Public RequestId As Integer
        Public CreatedAt As DateTime
        Public Status As String = ""
        Public RequestedById As Integer
        Public RequestedBy As String = ""
        Public Purpose As String = ""
        Public ItemCount As Integer
        Public Removed As Integer             ' lines the admin removed
        Public IsPartial As Boolean           ' approved only in part
        Public Units As Integer
        Public EstTotal As Decimal
        Public RequestType As String = StockRequests.TypePr
        Public LinkedPrId As Integer          ' Stock Request: the (first) PR it became
        Public LinkedPrs As String = ""       ' e.g. "REQ-0009 Approved"
    End Class

    ' ── STATE ─────────────────────────────────────────────────────────────────
    Private Shared _container As Panel
    Private Shared _scrollHost As Panel
    Private Shared _fromDate As Date
    Private Shared _toDate As Date
    Private Shared _search As String = ""
    Private Shared _status As String = ""          ' stored value, "" = all
    Private Shared _rows As New List(Of ReqRow)
    Private Shared _pageSize As Integer = MAX_PAGE_SIZE
    Private Shared _currentPage As Integer = 0
    Private Shared _totalRows As Integer = 0
    Private Shared _nPending, _nApproved, _nRejected, _nConverted As Integer
    Private Shared _tab As Integer = TAB_STOCK
    ' Stock Requests ticked for "Create PR from selected".
    Private Shared ReadOnly _selected As New HashSet(Of Integer)
    Private Shared _typeSql As String = " "
    Private Shared _hasLinks As Boolean
    Private Shared _lblIntro As Label
    Private Shared _estOpen As Decimal
    Private Shared _reflowAttached As Boolean = False
    Private Shared _loadFailed As Boolean = False

    Private Shared _lblPending, _lblApproved, _lblRejected, _lblValue As Label
    Private Shared _lblPageInfo As Label
    Private Shared _btnPrev, _btnNext As Button
    Private Shared _searchTimer As Timer

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadRequests(container As Panel)
        _container = container
        _toDate = Date.Today
        ' The whole year so far: a request waiting from last month must not
        ' drop out of sight just because the month changed.
        _fromDate = New Date(Date.Today.Year, 1, 1)
        _search = ""
        _status = ""
        _currentPage = 0
        _selected.Clear()

        ComputePageSize()
        LoadData()
        Render()
    End Sub

    Private Shared Sub ComputePageSize()
        _pageSize = MAX_PAGE_SIZE
        If _container Is Nothing Then Return
        Dim viewport As Integer = _container.ClientSize.Height - CHROME_H
        If viewport < 120 Then Return
        _pageSize = Math.Max(4, Math.Min(MAX_PAGE_SIZE, (viewport - 4) \ ROW_H))
    End Sub

    Private Shared Sub ReQuery(Optional resetPage As Boolean = True)
        If resetPage Then _currentPage = 0
        LoadData()
        PopulateRows()
        UpdateSummaryLabels()
        UpdatePager()
    End Sub

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Function WhereClause(includeStatus As Boolean) As String
        Dim sb As New System.Text.StringBuilder("WHERE pr.created_at >= @fromD AND pr.created_at < @toD" & _typeSql)
        If includeStatus AndAlso _status <> "" Then sb.Append("AND pr.status = @st ")
        If _search <> "" Then
            sb.Append("AND (CONCAT('REQ-', LPAD(pr.request_id, 4, '0')) LIKE @q " &
                      "OR COALESCE(u.full_name, '') LIKE @q OR COALESCE(pr.note, '') LIKE @q " &
                      "OR pr.status LIKE @q " &
                      "OR EXISTS (SELECT 1 FROM purchase_request_items si JOIN products sp ON sp.product_id = si.product_id " &
                      "           WHERE si.request_id = pr.request_id AND (sp.name LIKE @q OR sp.sku LIKE @q))")
            sb.Append(If(_hasPurpose, " OR COALESCE(pr.purpose, '') LIKE @q) ", ") "))
        End If
        Return sb.ToString()
    End Function

    Private Shared _hasPurpose As Boolean
    Private Shared _hasLinePrice As Boolean

    Private Shared Sub AddParams(cmd As MySqlCommand)
        cmd.Parameters.AddWithValue("@fromD", _fromDate.Date)
        cmd.Parameters.AddWithValue("@toD", _toDate.Date.AddDays(1))    ' whole last day
        cmd.Parameters.AddWithValue("@st", _status)
        cmd.Parameters.AddWithValue("@q", "%" & _search & "%")
    End Sub

    Private Shared Sub LoadData()
        _rows.Clear()
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                _hasPurpose = SupplierPayments.ColumnExists(conn, "purchase_requests", "purpose")
                _hasLinePrice = SupplierPayments.ColumnExists(conn, "purchase_request_items", "unit_price")
                _typeSql = If(_tab = TAB_STOCK, StockRequests.StockOnly(conn, "pr"), StockRequests.PrOnly(conn, "pr"))
                _hasLinks = StockRequests.HasLinkTable(conn)
                Const FROM_SQL As String =
                    "FROM purchase_requests pr LEFT JOIN users u ON u.user_id = pr.requested_by "
                Dim estSql As String =
                    "(SELECT COALESCE(SUM(" & PrLines.EffectiveQtySql(conn) & " * " & RequestReviewModal.EstPriceSql(_hasLinePrice) & "), 0) " &
                    " FROM purchase_request_items pri JOIN products p ON p.product_id = pri.product_id " &
                    " WHERE pri.request_id = pr.request_id)"

                ' Summary cards follow the dates and search, not the Status pick,
                ' so they keep describing the whole period.
                Using cmd As New MySqlCommand(
                    "SELECT SUM(pr.status = 'Pending') AS n_pend, SUM(pr.status = 'Approved') AS n_appr, " &
                    "SUM(pr.status = 'Rejected') AS n_rej, SUM(pr.status = 'Converted') AS n_conv, " &
                    "COALESCE(SUM(CASE WHEN pr.status IN (" & If(_tab = TAB_STOCK, "'Pending'", "'Pending','Approved','Quoted'") &
                    ") THEN " & estSql & " END), 0) AS est_open " &
                    FROM_SQL & WhereClause(False), conn)
                    AddParams(cmd)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            _nPending = SafeInt(rdr("n_pend"))
                            _nApproved = SafeInt(rdr("n_appr"))
                            _nRejected = SafeInt(rdr("n_rej"))
                            _nConverted = SafeInt(rdr("n_conv"))
                            _estOpen = SafeDec(rdr("est_open"))
                        End If
                    End Using
                End Using

                Using cmd As New MySqlCommand("SELECT COUNT(*) " & FROM_SQL & WhereClause(True), conn)
                    AddParams(cmd)
                    _totalRows = Convert.ToInt32(cmd.ExecuteScalar())
                End Using

                Dim totalPages As Integer = Math.Max(1, CInt(Math.Ceiling(_totalRows / _pageSize)))
                If _currentPage > totalPages - 1 Then _currentPage = totalPages - 1
                If _currentPage < 0 Then _currentPage = 0

                Using cmd As New MySqlCommand(
                    "SELECT pr.request_id, pr.created_at, pr.status, pr.requested_by, " &
                    "COALESCE(u.full_name, 'Unknown') AS reqby, COALESCE(pr.note, '') AS note, " &
                    If(_hasPurpose, "COALESCE(pr.purpose, '')", "''") & " AS purpose, " &
                    "(SELECT COUNT(*) FROM purchase_request_items pri WHERE pri.request_id = pr.request_id) AS n_items, " &
                    "(SELECT COALESCE(SUM(" & PrLines.EffectiveQtySql(conn) & "), 0) FROM purchase_request_items pri " &
                    " WHERE pri.request_id = pr.request_id) AS n_units, " &
                    "(SELECT COUNT(*) FROM purchase_request_items pri WHERE pri.request_id = pr.request_id" &
                    If(PrLines.Has(conn), " AND pri.line_status = 'Removed'", " AND 1 = 0") & ") AS n_removed, " &
                    "(pr.status IN ('Approved','Quoted','Converted') AND " & PrLines.PartialSql(conn, "pr") & ") AS is_partial, " &
                    estSql & " AS est_total, " &
                    StockRequests.TypeSql(conn, "pr") & " AS request_type, " &
                    If(_hasLinks, "(SELECT MIN(l.pr_id) FROM pr_source_requests l WHERE l.stock_request_id = pr.request_id)", "NULL") &
                    " AS linked_pr_id, " &
                    "COALESCE(" & StockRequests.LinkedPrsSql(conn, "pr") & ", '') AS linked_prs " &
                    FROM_SQL & WhereClause(True) &
                    "ORDER BY pr.created_at DESC, pr.request_id DESC LIMIT @lim OFFSET @off", conn)
                    AddParams(cmd)
                    cmd.Parameters.AddWithValue("@lim", _pageSize)
                    cmd.Parameters.AddWithValue("@off", _currentPage * _pageSize)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim purpose As String = rdr("purpose").ToString()
                            If purpose = "" Then purpose = RequestReviewModal.TypedNote(rdr("note").ToString())
                            _rows.Add(New ReqRow With {
                                .RequestId = SafeInt(rdr("request_id")),
                                .CreatedAt = Convert.ToDateTime(rdr("created_at")),
                                .Status = rdr("status").ToString(),
                                .RequestedById = SafeInt(rdr("requested_by")),
                                .RequestedBy = rdr("reqby").ToString(),
                                .Purpose = purpose,
                                .ItemCount = SafeInt(rdr("n_items")),
                                .Removed = SafeInt(rdr("n_removed")),
                                .IsPartial = SafeInt(rdr("is_partial")) <> 0,
                                .Units = SafeInt(rdr("n_units")),
                                .EstTotal = SafeDec(rdr("est_total")),
                                .RequestType = rdr("request_type").ToString(),
                                .LinkedPrId = SafeInt(rdr("linked_pr_id")),
                                .LinkedPrs = rdr("linked_prs").ToString()
                            })
                        End While
                    End Using
                End Using
            End Using
            _loadFailed = False
        Catch ex As Exception
            _totalRows = 0
            _nPending = 0 : _nApproved = 0 : _nRejected = 0 : _nConverted = 0 : _estOpen = 0D
            If Not _loadFailed Then
                AppModal.Show("Could not load purchase requests:" & Environment.NewLine & ErrorLog.ForUser(ex),
                              "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
            End If
            _loadFailed = True
        End Try
    End Sub

    Private Shared Sub UpdateSummaryLabels()
        If _lblPending IsNot Nothing Then _lblPending.Text = _nPending.ToString("N0")
        If _lblApproved IsNot Nothing Then _lblApproved.Text = If(_tab = TAB_STOCK, _nConverted, _nApproved).ToString("N0")
        If _lblRejected IsNot Nothing Then _lblRejected.Text = _nRejected.ToString("N0")
        If _lblValue IsNot Nothing Then _lblValue.Text = Money(_estOpen)
    End Sub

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
            .Dock = DockStyle.Fill, .BackColor = Theme.PageBg, .Padding = New Padding(PanelRenderer.ContentInset)
        }
        AddHandler listArea.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        _scrollHost = New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear, .AutoScroll = True
        }
        Dim colHdr As Panel = BuildColHeader()
        colHdr.Dock = DockStyle.Top
        PanelRenderer.RoundTopBand(colHdr)
        Dim pagerBar As Panel = BuildPagerBar()
        pagerBar.Dock = DockStyle.Bottom
        Dim bottomPad As New Panel With {.Dock = DockStyle.Bottom, .Height = 12, .BackColor = Theme.Clear}

        listArea.Controls.Add(bottomPad)
        listArea.Controls.Add(pagerBar)
        listArea.Controls.Add(colHdr)
        listArea.Controls.Add(_scrollHost)
        colHdr.BringToFront()
        _scrollHost.BringToFront()
        _scrollHost.AutoScrollMinSize = New Size(0, 1)

        tableWrapper.Controls.Add(listArea)
        tableWrapper.Controls.Add(New Panel With {.Dock = DockStyle.Bottom, .Height = 16, .BackColor = MintBg})
        tableWrapper.Controls.Add(New Panel With {.Dock = DockStyle.Top, .Height = Theme.S1, .BackColor = MintBg})
        tableWrapper.Controls.Add(New Panel With {.Dock = DockStyle.Left, .Width = SIDE_PAD, .BackColor = MintBg})
        tableWrapper.Controls.Add(New Panel With {.Dock = DockStyle.Right, .Width = SIDE_PAD, .BackColor = MintBg})

        Dim summary As Panel = BuildSummaryStrip()
        summary.Dock = DockStyle.Top
        Dim topRegion As Panel = BuildTopRegion()
        topRegion.Dock = DockStyle.Top

        _container.Controls.Add(tableWrapper)
        _container.Controls.Add(summary)
        _container.Controls.Add(topRegion)
        _container.ResumeLayout()

        PopulateRows()
        UpdateSummaryLabels()
        UpdatePager()
    End Sub

    ' =========================================================================
    '  TOP REGION — title + New Request, then search and filters
    ' =========================================================================
    Private Shared Function BuildTopRegion() As Panel
        Dim region As New Panel With {.BackColor = MintBg, .Height = PageKit.ActionRowH + 56}

        Dim titleBar As New Panel With {.Height = PageKit.ActionRowH, .Dock = DockStyle.Top, .BackColor = Theme.Clear}

        ' Stock Requests from Inventory | My Purchase Requests (PR)
        Dim tabs As New FilterTabs(TabNames, _tab)
        tabs.Size = New Size(tabs.NeededWidth, Theme.ButtonSmH)
        tabs.Location = New Point(SIDE_PAD, (PageKit.ActionRowH - tabs.Height) \ 2)
        AddHandler tabs.SelectedChanged, Sub(s, i) SwitchTab(i)
        titleBar.Controls.Add(tabs)

        _lblIntro = PageKit.IntroLabel(IntroText())
        _lblIntro.Location = New Point(tabs.Right + Theme.S4, (PageKit.ActionRowH - _lblIntro.PreferredHeight) \ 2)
        titleBar.Controls.Add(_lblIntro)

        Dim btnNew As Button
        If _tab = TAB_STOCK Then
            btnNew = MakeActionButton("Create PR from selected", 200, MintPrimary, MintDeep)
            AddHandler btnNew.Click, Sub() CreatePrFrom(_selected.ToList())
        Else
            btnNew = MakeActionButton("+  New PR", 160, MintPrimary, MintDeep)
            AddHandler btnNew.Click,
                Sub()
                    If PurchaseRequestModal.Show() Then ReQuery()
                End Sub
        End If
        AddHandler titleBar.Resize,
            Sub()
                btnNew.Location = New Point(titleBar.Width - btnNew.Width - SIDE_PAD,
                                            (titleBar.Height - btnNew.Height) \ 2)
                ' The intro gives way to the button on a narrow window.
                _lblIntro.AutoSize = False
                _lblIntro.AutoEllipsis = True
                _lblIntro.Height = _lblIntro.PreferredHeight
                _introMaxW = Math.Max(0, btnNew.Left - _lblIntro.Left - Theme.S3)
                _lblIntro.Width = Math.Min(_lblIntro.PreferredWidth, _introMaxW)
            End Sub
        titleBar.Controls.Add(btnNew)

        ' ── Filter bar ──────────────────────────────────────────────────────
        Dim filterBar As New Panel With {.Height = 56, .Dock = DockStyle.Top, .BackColor = Theme.Clear}
        Dim x As Integer = SIDE_PAD
        Const TOP_Y As Integer = 11

        Dim searchWrap As Panel = BuildSearchBox()
        searchWrap.Location = New Point(x, TOP_Y)
        filterBar.Controls.Add(searchWrap)
        x += searchWrap.Width + 24

        Dim addLabel As Action(Of String) =
            Sub(text As String)
                Dim l As New Label With {
                    .Text = text, .Font = Theme.FontBody, .ForeColor = Theme.N600,
                    .AutoSize = True, .BackColor = Theme.Clear
                }
                l.Location = New Point(x, TOP_Y + (FilterFields.FIELD_H - l.PreferredHeight) \ 2)
                filterBar.Controls.Add(l)
                x += l.PreferredWidth + 8
            End Sub

        addLabel("From")
        Dim setFrom As Action(Of Date) = Nothing, setTo As Action(Of Date) = Nothing
        Dim boxFrom As Panel = FilterFields.MakeDateField(136, _fromDate,
            Sub(d As Date)
                _fromDate = d.Date
                If _fromDate > _toDate Then
                    _toDate = _fromDate
                    setTo(_toDate)
                End If
                ReQuery()
            End Sub, setFrom)
        boxFrom.Location = New Point(x, TOP_Y)
        filterBar.Controls.Add(boxFrom)
        x += boxFrom.Width + 16

        addLabel("To")
        Dim boxTo As Panel = FilterFields.MakeDateField(136, _toDate,
            Sub(d As Date)
                _toDate = d.Date
                If _toDate < _fromDate Then
                    _fromDate = _toDate
                    setFrom(_fromDate)
                End If
                ReQuery()
            End Sub, setTo)
        boxTo.Location = New Point(x, TOP_Y)
        filterBar.Controls.Add(boxTo)
        x += boxTo.Width + 24

        addLabel("Status")
        Dim filters As String(,) = StatusFilters()
        Dim names As New List(Of String) From {ALL_STATUSES}
        For i As Integer = 0 To filters.GetLength(0) - 1
            names.Add(filters(i, 0))
        Next
        Dim boxStatus As Panel = FilterFields.MakeSelectField(names, 160, 0,
            Sub(i As Integer)
                _status = If(i >= 1 AndAlso i <= filters.GetLength(0), filters(i - 1, 1), "")
                ReQuery()
            End Sub)
        boxStatus.Location = New Point(x, TOP_Y)
        filterBar.Controls.Add(boxStatus)

        region.Controls.Add(filterBar)
        region.Controls.Add(titleBar)
        Return region
    End Function
    Private Shared Function BuildSearchBox() As Panel
        Dim box As AppTextBox = PageKit.SearchBox(SEARCH_PLACEHOLDER, 300)
        Dim txt As TextBox = box.Field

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
        AddHandler txt.TextChanged,
            Sub()
                _search = txt.Text.Trim()
                _searchTimer.Stop()
                _searchTimer.Start()
            End Sub
        AddHandler txt.KeyDown,
            Sub(s, e)
                If e.KeyCode = Keys.Escape Then txt.Text = ""
            End Sub
        Return box
    End Function
    ' =========================================================================
    '  SUMMARY STRIP
    ' =========================================================================
    Private Shared Function BuildSummaryStrip() As Panel
        Dim bar As New Panel With {
            .Height = PageKit.KpiStripH, .BackColor = MintBg,
            .Padding = PageKit.KpiStripPadding(SIDE_PAD)
        }
        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 4, .RowCount = 1,
            .BackColor = Theme.PageBg
        }
        For i As Integer = 0 To 3
            grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25.0F))
        Next
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100))

        Dim stock As Boolean = (_tab = TAB_STOCK)
        Dim c1 = MakeSummaryCard(If(stock, "Waiting for You", "Waiting for Approval"), AccentAmber,
                                 If(stock, "sent by Inventory", "sent to the admin"), _lblPending)
        Dim c2 = MakeSummaryCard(If(stock, "Converted to PR", "Approved"), MintDeep,
                                 If(stock, "made into a purchase request", "ready to order"), _lblApproved)
        Dim c3 = MakeSummaryCard("Rejected", AccentRed,
                                 If(stock, "reason shown to Inventory", "reason shown on the request"), _lblRejected)
        Dim c4 = MakeSummaryCard("Estimated Value", MintPrimary,
                                 If(stock, "still waiting", "waiting, approved or quoted"), _lblValue)
        c1.Margin = New Padding(0)
        c2.Margin = New Padding(0)
        c3.Margin = New Padding(0)
        c4.Margin = New Padding(0)
        grid.Controls.Add(c1, 0, 0)
        grid.Controls.Add(c2, 1, 0)
        grid.Controls.Add(c3, 2, 0)
        grid.Controls.Add(c4, 3, 0)
        bar.Controls.Add(grid)
        Return bar
    End Function

    Private Shared Function MakeSummaryCard(caption As String, valueClr As Color, subLabel As String,
                                            ByRef valueLabel As Label) As Panel
        Return PageKit.SummaryCard(caption, valueClr, subLabel, valueLabel)
    End Function
    ' =========================================================================
    '  COLUMN HEADER — same x positions as BuildDataRow
    ' =========================================================================
    Private Shared Function BuildColHeader() As Panel
        Dim hdr As New Panel With {.Height = Theme.HeaderRowH, .BackColor = Theme.N100}
        Dim labels As Label() = {
            MakeColLabel("DATE"), MakeColLabel("REQUEST NO."), MakeColLabel("REQUESTED BY"),
            MakeColLabel("PURPOSE / ITEMS"), MakeColLabel("EST. TOTAL"), MakeColLabel("STATUS"),
            MakeColLabel("ACTION")
        }
        hdr.Controls.AddRange(labels)
        AddHandler hdr.Resize,
            Sub()
                Dim w = hdr.Width
                labels(0).Left = If(_tab = TAB_STOCK, 48, 24)
                labels(1).Left = CInt(w * X_REF)
                labels(2).Left = CInt(w * X_BY)
                labels(3).Left = CInt(w * X_PURPOSE)
                labels(4).Left = CInt(w * X_TOTAL_END) - labels(4).Width
                labels(5).Left = CInt(w * X_STATUS)
                labels(6).Left = CInt(w * X_ACTION)
            End Sub
        Return hdr
    End Function

    Private Shared Function MakeColLabel(text As String) As Label
        Return PageKit.ColLabel(text)
    End Function
    ' =========================================================================
    '  ROWS
    ' =========================================================================
    Private Shared Sub PopulateRows()
        If _scrollHost Is Nothing Then Return
        _scrollHost.SuspendLayout()
        For Each c As Control In _scrollHost.Controls.Cast(Of Control).ToList()
            c.Dispose()
        Next
        _scrollHost.Controls.Clear()

        If _reflowAttached Then
            RemoveHandler _scrollHost.Resize, AddressOf ReflowScrollHost
            _reflowAttached = False
        End If

        If _rows.Count = 0 Then
            _scrollHost.Controls.Add(BuildEmptyRow(
                If(_loadFailed, "The requests could not be loaded.",
                   If(_tab = TAB_STOCK, "No stock requests from Inventory match these filters.",
                      "No purchase requests match these filters. Use + New PR to send one."))))
        Else
            Dim y As Integer = 4
            For Each r In _rows
                Dim row As Panel = BuildDataRow(r)
                row.Location = New Point(0, y)
                row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                _scrollHost.Controls.Add(row)
                row.Width = _scrollHost.ClientSize.Width - 4
                y += ROW_H
            Next
            _reflowAttached = True
            AddHandler _scrollHost.Resize, AddressOf ReflowScrollHost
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

    Private Shared Function StatusLabel(r As ReqRow) As String
        ' Short words in the list: the tab already says whose request it is.
        If r.RequestType = StockRequests.TypeStock Then
            If r.Status = "Pending" Then Return "Waiting"
            If r.Status = "Converted" Then Return "Converted"
        End If
        Return RequestReviewModal.StatusText(r.RequestType, r.Status)
    End Function

    Private Shared Function BuildDataRow(r As ReqRow) As Panel
        Dim p As New BufferedPanel With {.Height = ROW_H, .BackColor = Theme.Clear, .Cursor = Cursors.Hand}
        AddHandler p.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                If TypeOf p.Tag Is Boolean AndAlso CBool(p.Tag) Then
                    Using br As New SolidBrush(RowHover)
                        e.Graphics.FillRoundedRectangle(br, New Rectangle(8, 3, p.Width - 16, ROW_H - 6), Theme.RadiusMd)
                    End Using
                End If
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 20, p.Height - 1, p.Width - 20, p.Height - 1)
                End Using
            End Sub

        Dim mk = Function(text As String, fnt As Font, clr As Color) As Label
                     Return New Label With {
                         .Text = text, .Font = fnt, .ForeColor = clr, .AutoSize = True,
                         .BackColor = Theme.Clear, .UseMnemonic = False
                     }
                 End Function

        Dim lblDate As Label = mk(r.CreatedAt.ToString("MMM d, yyyy"), Theme.Regular(10.5F), Theme.TextDark)
        Dim lblTime As Label = mk(r.CreatedAt.ToString("h:mm tt"), Theme.Regular(9), FaintText)
        Dim lblRef As Label = mk(RequestReviewModal.RequestNo(r.RequestId),
                                 Theme.GetFont("Segoe UI", 10.5F, FontStyle.Bold Or FontStyle.Underline), MintPrimary)
        Dim lblBy As Label = mk(r.RequestedBy, Theme.Regular(10), SubText)
        lblBy.AutoSize = False : lblBy.AutoEllipsis = True : lblBy.Height = 20

        Dim lblPurpose As Label = mk(If(r.Purpose = "", "No purpose written", r.Purpose),
                                     Theme.Semibold(10),
                                     If(r.Purpose = "", FaintText, MintDark))
        lblPurpose.AutoSize = False : lblPurpose.AutoEllipsis = True : lblPurpose.Height = 20
        Dim lblItems As Label = mk(r.ItemCount & If(r.ItemCount = 1, " product", " products") &
                                   If(r.Removed > 0, " (" & r.Removed & " removed)", "") & ",  " &
                                   r.Units.ToString("N0") & If(r.Units = 1, " unit", " units") &
                                   If(r.IsPartial, "   " & ChrW(8226) & "   Partially approved", ""),
                                   Theme.Regular(9), If(r.IsPartial, Theme.WarningText, FaintText))

        Dim lblTotal As Label = mk(Money(r.EstTotal), Theme.Bold(11), MintDark)

        Dim bc = RequestReviewModal.BadgeColors(r.Status)
        Dim badge As New StatusBadge With {.Text = StatusLabel(r), .BadgeTone = PageKit.ToneOf(bc.fore)}

        p.Controls.AddRange({lblDate, lblTime, lblRef, lblBy, lblPurpose, lblItems, lblTotal, badge})

        ' Stock tab: a tick box on each waiting request, for Create PR from selected.
        Dim chk As AppCheckBox = Nothing
        If _tab = TAB_STOCK AndAlso r.Status = "Pending" Then
            chk = New AppCheckBox With {.Size = New Size(22, 24), .Checked = _selected.Contains(r.RequestId), .TabStop = False}
            Dim capChk As AppCheckBox = chk
            AddHandler chk.CheckedChanged,
                Sub()
                    If capChk.Checked Then _selected.Add(r.RequestId) Else _selected.Remove(r.RequestId)
                    UpdateIntro()
                End Sub
            p.Controls.Add(chk)
        End If
        Dim leftX As Integer = If(_tab = TAB_STOCK, 48, 24)

        ' ── Actions ─────────────────────────────────────────────────────────
        Dim actions As New List(Of Label)
        Dim isMine As Boolean = (r.RequestedById = Session.CurrentUserId)
        If r.RequestType = StockRequests.TypeStock Then
            If r.Status = "Pending" Then
                Dim lnkPr As Label = MakeLink("Create PR", MintPrimary)
                AddHandler lnkPr.Click, Sub() CreatePrFrom(New List(Of Integer) From {r.RequestId})
                Dim lnkReject As Label = MakeLink("Reject", AccentRed)
                AddHandler lnkReject.Click, Sub() RejectStockRequest(r.RequestId)
                actions.Add(lnkPr)
                actions.Add(lnkReject)
            ElseIf r.LinkedPrId > 0 Then
                ' Converted: the PR it became, one click away.
                Dim lnkView As Label = MakeLink(RequestReviewModal.RequestNo(r.LinkedPrId), MintPrimary)
                AddHandler lnkView.Click, Sub() RequestReviewModal.Show(r.LinkedPrId)
                actions.Add(lnkView)
            End If
        ElseIf r.Status = "Approved" Then
            Dim lnkPo As Label = MakeLink("Create PO", MintPrimary)
            AddHandler lnkPo.Click,
                Sub()
                    Dim frm = TryCast(p.FindForm(), PROCUREMENT_STAFF)
                    If frm IsNot Nothing Then frm.OpenPOWithRequest(r.RequestId)
                End Sub
            actions.Add(lnkPo)
        ElseIf r.Status = "Pending" AndAlso isMine Then
            Dim lnkEdit As Label = MakeLink("Edit", MintPrimary)
            AddHandler lnkEdit.Click,
                Sub()
                    If PurchaseRequestModal.Edit(r.RequestId) Then ReQuery(resetPage:=False)
                End Sub
            Dim lnkRemove As Label = MakeLink("Remove", AccentRed)
            AddHandler lnkRemove.Click,
                Sub()
                    If MyRequestsModal.RemoveRequest(r.RequestId, r.ItemCount) Then ReQuery(resetPage:=False)
                End Sub
            actions.Add(lnkEdit)
            actions.Add(lnkRemove)
        End If
        For Each a In actions
            p.Controls.Add(a)
        Next

        Dim tip As New ToolTip()
        tip.SetToolTip(lblPurpose, r.Purpose)
        tip.SetToolTip(lblRef, "Show " & RequestReviewModal.RequestNo(r.RequestId))
        If r.LinkedPrs <> "" Then tip.SetToolTip(badge, "Converted into " & r.LinkedPrs)
        AddHandler p.Disposed, Sub() tip.Dispose()

        AddHandler p.Resize,
            Sub()
                Dim w = p.Width
                Dim top1 As Integer = (ROW_H \ 2) - 19
                Dim top2 As Integer = (ROW_H \ 2) + 1
                Dim mid As Integer = (ROW_H - 20) \ 2
                If chk IsNot Nothing Then chk.Location = New Point(20, (ROW_H - chk.Height) \ 2)
                lblDate.Location = New Point(leftX, top1)
                lblTime.Location = New Point(leftX, top2)
                lblRef.Location = New Point(CInt(w * X_REF), (ROW_H - lblRef.Height) \ 2)

                Dim xBy As Integer = CInt(w * X_BY)
                Dim xPur As Integer = CInt(w * X_PURPOSE)
                Dim xEnd As Integer = CInt(w * X_TOTAL_END)
                lblBy.Location = New Point(xBy, mid)
                lblBy.Width = Math.Max(40, xPur - xBy - 12)
                lblTotal.Location = New Point(xEnd - lblTotal.Width, (ROW_H - lblTotal.Height) \ 2)
                lblPurpose.Location = New Point(xPur, top1)
                lblPurpose.Width = Math.Max(40, lblTotal.Left - xPur - 20)
                lblItems.Location = New Point(xPur, top2 + 1)
                badge.Location = New Point(CInt(w * X_STATUS), (ROW_H - badge.Height) \ 2)

                Dim ax As Integer = CInt(w * X_ACTION)
                For Each a In actions
                    a.Location = New Point(ax, (ROW_H - a.Height) \ 2)
                    ax += a.Width + 14
                Next
            End Sub

        ' Row click shows the request; the action links do their own thing.
        Dim open As Action = Sub() RequestReviewModal.Show(r.RequestId)
        AddHandler p.Click, Sub() open()
        For Each ctrl As Control In p.Controls
            If actions.Contains(TryCast(ctrl, Label)) OrElse ctrl Is chk Then Continue For
            AddHandler ctrl.Click, Sub() open()
            ctrl.Cursor = Cursors.Hand
        Next

        PropagateHover(p)
        Return p
    End Function

    Private Shared Function MakeLink(text As String, clr As Color) As Label
        Dim lbl As New Label With {
            .Text = text, .Font = Theme.Semibold(10), .ForeColor = clr,
            .AutoSize = True, .Cursor = Cursors.Hand, .BackColor = Theme.Clear
        }
        AddHandler lbl.MouseEnter, Sub() lbl.Font = Theme.GetFont("Segoe UI Semibold", 10, FontStyle.Underline)
        AddHandler lbl.MouseLeave, Sub() lbl.Font = Theme.Semibold(10)
        Return lbl
    End Function

    Private Shared Function BuildEmptyRow(message As String) As Panel
        Return PageKit.EmptyHost(message, Icons.Checklist)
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

        _btnPrev = MakePagerButton("‹")
        _btnNext = MakePagerButton("›")
        _lblPageInfo = New Label With {
            .Font = Theme.FontSmall, .ForeColor = Theme.N600,
            .AutoSize = True, .BackColor = Theme.Clear
        }

        Dim place As Action =
            Sub()
                Dim cx As Integer = wrapper.Width \ 2
                _btnPrev.Left = cx - _btnPrev.Width - _lblPageInfo.Width \ 2 - 8
                _btnPrev.Top = (wrapper.Height - _btnPrev.Height) \ 2
                _lblPageInfo.Left = cx - _lblPageInfo.Width \ 2
                _lblPageInfo.Top = (wrapper.Height - _lblPageInfo.Height) \ 2
                _btnNext.Left = cx + _lblPageInfo.Width \ 2 + 8
                _btnNext.Top = (wrapper.Height - _btnNext.Height) \ 2
            End Sub
        AddHandler wrapper.Resize, Sub() place()
        AddHandler _lblPageInfo.SizeChanged, Sub() place()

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

    Private Shared Function MakePagerButton(glyph As String) As Button
        Return PageKit.PagerButton(glyph)
    End Function
    Private Shared Sub UpdatePager()
        If _lblPageInfo Is Nothing Then Return
        Dim totalPages As Integer = Math.Max(1, CInt(Math.Ceiling(_totalRows / _pageSize)))
        If _totalRows = 0 Then
            _lblPageInfo.Text = "No requests"
        Else
            Dim firstRow As Integer = _currentPage * _pageSize + 1
            Dim lastRow As Integer = Math.Min(_totalRows, firstRow + _rows.Count - 1)
            _lblPageInfo.Text =
                $"Showing {firstRow:N0}–{lastRow:N0} of {_totalRows:N0}   ·   Page {_currentPage + 1} of {totalPages}"
        End If
        _btnPrev.Enabled = (_currentPage > 0)
        _btnNext.Enabled = (_currentPage < totalPages - 1)
    End Sub

    ' =========================================================================
    '  HELPERS
    ' =========================================================================
    ' =========================================================================
    '  TABS AND STOCK REQUEST ACTIONS
    ' =========================================================================
    Private Shared Sub SwitchTab(index As Integer)
        If index = _tab Then Return
        _tab = index
        _status = ""
        _search = ""
        _currentPage = 0
        _selected.Clear()
        ' Rebuilt after the click returns: the tab strip raising this event is
        ' itself replaced by Render.
        If _container Is Nothing OrElse _container.IsDisposed Then Return
        _container.BeginInvoke(New MethodInvoker(
            Sub()
                If _container.IsDisposed Then Return
                LoadData()
                Render()
            End Sub))
    End Sub

    Private Shared Function IntroText() As String
        If _tab = TAB_STOCK Then
            Return If(_selected.Count > 0,
                      _selected.Count & If(_selected.Count = 1, " stock request", " stock requests") &
                      " selected - Create PR combines them into one purchase request.",
                      "Tick waiting requests and Create PR, or Reject with a reason.")
        End If
        Return "Your PRs wait for the admin's approval before they can be quoted or ordered."
    End Function

    ' New text, fitted into the room the title bar left beside the button.
    Private Shared _introMaxW As Integer = 600

    Private Shared Sub UpdateIntro()
        If _lblIntro Is Nothing OrElse _lblIntro.IsDisposed Then Return
        _lblIntro.Text = IntroText()
        If Not _lblIntro.AutoSize Then _lblIntro.Width = Math.Min(_lblIntro.PreferredWidth, _introMaxW)
    End Sub

    ' One or more waiting Stock Requests into a new PR (PurchaseRequestModal).
    Private Shared Sub CreatePrFrom(ids As List(Of Integer))
        If ids.Count = 0 Then
            AppModal.Show("Tick the stock requests to combine first (the boxes on the left of each waiting request).",
                          "Nothing Selected", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        If PurchaseRequestModal.ShowFromStockRequests(ids) Then
            _selected.Clear()
            UpdateIntro()
            ReQuery(resetPage:=False)
        End If
    End Sub

    Private Shared Sub RejectStockRequest(requestId As Integer)
        If Not Permissions.Require(Permissions.RequestPurchase, "reject stock requests") Then Return
        Dim reason As String = AppModal.Prompt(
            "Why is " & RequestReviewModal.RequestNo(requestId) & " rejected? Inventory will see this reason.",
            "Reject Stock Request", "", "e.g. Enough stock is already on order", "Reject",
            "Write a reason so Inventory knows why.")
        If reason Is Nothing Then Return
        Dim err As String = StockRequests.Reject(requestId, reason)
        If err <> "" Then
            AppModal.Show(err, "Not Rejected", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        End If
        _selected.Remove(requestId)
        UpdateIntro()
        ReQuery(resetPage:=False)
    End Sub

    Private Shared Function Money(v As Decimal) As String
        Return Peso & v.ToString("N2", CultureInfo.InvariantCulture)
    End Function

    Private Shared Function SafeInt(o As Object) As Integer
        If o Is Nothing OrElse IsDBNull(o) Then Return 0
        Return Convert.ToInt32(o)
    End Function

    Private Shared Function SafeDec(o As Object) As Decimal
        If o Is Nothing OrElse IsDBNull(o) Then Return 0D
        Return Convert.ToDecimal(o)
    End Function

    Private Shared Function MakeActionButton(text As String, width As Integer,
                                             rest As Color, hover As Color) As Button
        Return PageKit.ActionButton(text, rest)
    End Function
    Private Shared Sub RoundLabel(lbl As Label, radius As Integer)
        Dim apply As Action =
            Sub()
                If lbl.Width <= radius OrElse lbl.Height <= radius Then Return
                Dim path As New GraphicsPath()
                path.AddArc(0, 0, radius, radius, 180, 90)
                path.AddArc(lbl.Width - radius, 0, radius, radius, 270, 90)
                path.AddArc(lbl.Width - radius, lbl.Height - radius, radius, radius, 0, 90)
                path.AddArc(0, lbl.Height - radius, radius, radius, 90, 90)
                path.CloseFigure()
                lbl.Region = New Region(path)
            End Sub
        AddHandler lbl.Resize, Sub() apply()
        apply()
    End Sub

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
