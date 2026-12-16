Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  AdminSalesOverviewPanelBuilder  —  Admin ▸ Sales Overview  (READ-ONLY)
'
'  Store-wide oversight: every sale, every cashier, every shift. The POS and
'  Accountant sales screens are scoped views; this one has no scope filter of
'  its own beyond what the admin picks.
'
'  LAYOUT:
'    TopRegion (Dock = Top, 128px):
'      ├─ TitleBar  (72px) : title + search + "Read-only" pill + Refresh
'      └─ FilterBar (56px) : From / To + Cashier + Status
'    SummaryStrip (Dock = Top, 110px) : 4 cards over the FILTERED set
'    TableWrapper (Dock = Fill, 24px side spacers + 16px top/bottom):
'      └─ listArea (BufferedPanel, PanelRenderer card):
'           ├─ ColHeader   (Dock = Top,    44px)
'           ├─ _scrollHost (Dock = Fill,   AutoScroll)
'           ├─ bottomPad   (Dock = Bottom, 12px)
'           └─ pagerBar    (Dock = Bottom, 52px)
'
'  Paging is done in SQL (COUNT + LIMIT/OFFSET) and the page size is computed
'  from the viewport, so a full page fits without scrolling.
'
'  The summary strip aggregates the WHOLE filtered set in its own query — not
'  the current page — so the totals do not change as you page through.
'
'  Dec 2026: a "Waiting on you" strip under the summary (voided sales,
'  refunded / returned sales, drawer short or over at shift close - each
'  tile filters the table to what it counted) and a 30 s live check that
'  refreshes the rows, figures and strip in place when sales changed,
'  keeping the filters. Range = the From / To on screen.
' =============================================================================
Public Class AdminSalesOverviewPanelBuilder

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
    Private Shared ReadOnly Peso As String = ChrW(8369)

    Private Shared ReadOnly BadgeCompleted As (fore As Color, back As Color) =
        (Theme.Brand700, Theme.Brand100)
    Private Shared ReadOnly BadgeReturned As (fore As Color, back As Color) =
        (Theme.DangerText, Theme.DangerBg)
    Private Shared ReadOnly BadgeNeutral As (fore As Color, back As Color) =
        (Theme.N500, Theme.N100)
    Private Shared ReadOnly BadgeAmber As (fore As Color, back As Color) =
        (Theme.WarningText, Theme.WarningBg)

    ' ── DATA MODEL ────────────────────────────────────────────────────────────
    Private Class SaleRow
        Public SaleNo As String
        Public SaleAt As DateTime
        Public Cashier As String
        Public Method As String
        Public DiscountType As String
        Public Subtotal As Decimal
        Public Discount As Decimal
        Public Vat As Decimal
        Public Total As Decimal
        Public Net As Decimal
        Public Status As String
    End Class

    Private Class CashierOption
        Public UserId As Integer
        Public Name As String
        Public Overrides Function ToString() As String
            Return Name
        End Function
    End Class

    ' ── STATE ─────────────────────────────────────────────────────────────────
    Private Const ALL_CASHIERS As String = "All cashiers"
    Private Const ALL_STATUS As String = "All statuses"
    ' Pseudo-status (the refunds tile): fully Refunded and Returned together.
    Private Const ANY_REFUND As String = "Any refund"
    ' Sales that still carry money (the cashier's "Sales today" rule).
    Private Const KEPT_SQL As String = "s.status IN ('Completed','Partially Refunded')"

    ' VAT a sale still carries after its refunds: the refunded share comes off,
    ' worked out on the sale's refund total the way the Ledger posts it
    ' (AccountantLedgerPanelBuilder.ReturnVat), so this card agrees with the
    ' Ledger's Output Tax and the Accountant Dashboard's VAT Collected.
    Private Const VAT_GROSS_SQL As String = "(CASE WHEN s.vat_amount <= 0 THEN ROUND(s.total*12/112,2) ELSE s.vat_amount END)"
    Private Const REFUNDED_SQL As String = "COALESCE((SELECT SUM(r.total_refund) FROM returns r WHERE r.sale_id = s.sale_id), 0)"
    Private Const KEPT_VAT_SQL As String =
        "(" & VAT_GROSS_SQL & " - IF(s.total > 0, ROUND(" & VAT_GROSS_SQL & " * LEAST(" & REFUNDED_SQL & ", s.total) / s.total, 2), 0))"

    ' What a status is called on screen. "Partially Refunded" reads
    ' "Returned", as on the cashier's Sales History (owner's choice, Dec 2026);
    ' the database value is unchanged.
    Private Shared Function ShownStatus(dbStatus As String) As String
        Select Case dbStatus
            Case "Partially Refunded" : Return "Returned"
            Case "OnHold" : Return "On Hold"
            Case Else : Return dbStatus
        End Select
    End Function
    Private Const SEARCH_PLACEHOLDER As String = "Search sale no. or cashier…"
    Private Const SIDE_PAD As Integer = 24
    Private Shared ReadOnly ROW_H As Integer = Theme.Dense(76, 56)
    ' Matches the house KPI band used by Users / Suppliers / Categories:
    ' 140px of card, caption 11pt at (22,14), value 26pt bold at (20,36),
    ' sub-label 10pt at (22,100), 12px between cards. A card that is nearly
    ' the same size as the rest of the system reads as a mistake.
    Private Shared ReadOnly SUMMARY_H As Integer = Theme.KpiH

    Private Const MAX_PAGE_SIZE As Integer = 50
    ' Fixed chrome above and below the row viewport:
    '   topRegion 128 + summary (140+12) + spacers 16+16 + card padding 2
    '   + colHeader 44 + pagerBar 52 + bottomPad 12
    ' Keep this in step with SUMMARY_H or the table misjudges its viewport.
    ' + the Waiting strip (spelled out: WAIT_H is declared further down, and a
    ' shared field set from a later one reads 0).
    Private Shared ReadOnly CHROME_H As Integer = 422 - Theme.KpiSaved + LiveKit.TileH + Card.Inset * 2 + Theme.S2
    Private Shared _pageSize As Integer = MAX_PAGE_SIZE

    Private Shared _container As Panel
    Private Shared _scrollHost As Panel

    Private Shared _searchQuery As String = ""
    Private Shared _fromDate As DateTime
    Private Shared _toDate As DateTime
    Private Shared _cashierId As Integer = 0          ' 0 = all
    Private Shared _statusFilter As String = ALL_STATUS

    Private Shared _rows As New List(Of SaleRow)
    Private Shared _cashiers As New List(Of CashierOption)
    Private Shared _statuses As New List(Of String)
    Private Shared _totalRows As Integer = 0
    Private Shared _currentPage As Integer = 0
    Private Shared _reflowAttached As Boolean = False

    ' Summary figures over the filtered set
    Private Shared _sumTotal As Decimal = 0D
    Private Shared _sumCount As Integer = 0
    Private Shared _sumAvg As Decimal = 0D
    Private Shared _sumVat As Decimal = 0D

    Private Shared _lblSumTotal, _lblSumCount, _lblSumAvg, _lblSumVat As Label
    Private Shared _lblPageInfo As Label
    Private Shared _btnPrev, _btnNext As Button
    Private Shared _searchTimer As Timer

    ' ── Waiting on you / live (Dec 2026) ─────────────────────────────────────
    Private Shared _voidN As Integer
    Private Shared _voidAmt As Decimal
    Private Shared _refundN As Integer
    Private Shared _refundAmt As Decimal
    Private Shared _diffN As Integer                 ' shifts closed short / over
    Private Shared _diffWorst As Decimal
    Private Shared _diffUserId As Integer
    Private Shared _diffName As String = ""
    Private Shared _diffDay As Date
    Private Shared _waitHost As Panel
    Private Shared _liveHost As Panel
    Private Shared _liveTimer As Timer
    Private Shared _signature As String = ""
    Private Shared ReadOnly WAIT_H As Integer = LiveKit.TileH + Card.Inset * 2 + Theme.S2
    Private Const LIVE_MS As Integer = 30000

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadSalesOverview(container As Panel)
        _container = container
        _searchQuery = ""
        _cashierId = 0
        _statusFilter = ALL_STATUS
        _toDate = DateTime.Today
        _fromDate = DateTime.Today.AddDays(-6)      ' last 7 days inclusive
        _currentPage = 0

        ComputePageSize()
        LoadFilterOptions()
        LoadPage()
        Render()
    End Sub

    ' =========================================================================
    '  LIVE  -  every 30 s, refresh in place when the sales changed
    ' =========================================================================
    Private Shared Sub StartLive()
        StopLive()
        _signature = LoadSignature()
        If _signature = "" Then Return
        Dim container As Panel = _container
        Dim root As Control = _waitHost
        Dim t As New Timer With {.Interval = LIVE_MS}
        _liveTimer = t
        AddHandler t.Tick,
            Sub()
                If root Is Nothing OrElse root.IsDisposed OrElse container.IsDisposed OrElse Not container.Contains(root) Then
                    t.Stop()
                    Return
                End If
                If LiveKit.WindowIdle(container) Then Return
                Dim now As String = LoadSignature()
                If now = "" OrElse now = _signature Then Return
                _signature = now
                ' Same filters and page; new rows, figures and strip.
                ReQuery(resetPage:=False)
                Toast.Info(container, "New sales activity - list updated.")
            End Sub
        t.Start()
    End Sub

    Public Shared Sub StopLive()
        If _liveTimer IsNot Nothing Then
            _liveTimer.Stop()
            _liveTimer.Dispose()
            _liveTimer = Nothing
        End If
    End Sub

    Private Shared Function LoadSignature() As String
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT CONCAT_WS('|', (SELECT COUNT(*) FROM sales), (SELECT COALESCE(MAX(sale_id),0) FROM sales), " &
                    "(SELECT COUNT(*) FROM sales WHERE status IN ('Completed','Partially Refunded')), " &
                    "(SELECT COUNT(*) FROM returns), (SELECT COALESCE(MAX(return_id),0) FROM returns), " &
                    "(SELECT COUNT(*) FROM shifts WHERE ended_at IS NOT NULL))", conn)
                    Return LiveKit.SigText(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("AdminSalesOverview LoadSignature", ex)
            Return ""
        End Try
    End Function

    ' =========================================================================
    '  WAITING ON YOU
    ' =========================================================================
    Private Shared Sub LoadWaiting(conn As MySqlConnection)
        _voidN = 0 : _voidAmt = 0D : _refundN = 0 : _refundAmt = 0D
        _diffN = 0 : _diffWorst = 0D : _diffUserId = 0 : _diffName = ""

        Using cmd As New MySqlCommand(
            "SELECT COALESCE(SUM(s.status = 'Voided'),0) AS vn, " &
            "COALESCE(SUM(CASE WHEN s.status = 'Voided' THEN s.total END),0) AS va, " &
            "COALESCE(SUM(s.status IN ('Refunded','Partially Refunded')),0) AS rn, " &
            "COALESCE(SUM(CASE WHEN s.status IN ('Refunded','Partially Refunded') THEN " & REFUNDED_SQL & " END),0) AS ra " &
            "FROM sales s WHERE s.sale_datetime >= @fromD AND s.sale_datetime < @toD", conn)
            cmd.Parameters.AddWithValue("@fromD", _fromDate.Date)
            cmd.Parameters.AddWithValue("@toD", _toDate.Date.AddDays(1))
            Using rdr = cmd.ExecuteReader()
                If rdr.Read() Then
                    _voidN = SafeInt(rdr("vn")) : _voidAmt = SafeDec(rdr("va"))
                    _refundN = SafeInt(rdr("rn")) : _refundAmt = SafeDec(rdr("ra"))
                End If
            End Using
        End Using

        ' Drawers counted short or over when the shift closed (Cash Drawer).
        Using cmd As New MySqlCommand(
            "SELECT sh.user_id, COALESCE(u.full_name,'') AS fname, sh.variance, sh.ended_at, " &
            "COUNT(*) OVER () AS n " &
            "FROM shifts sh LEFT JOIN users u ON u.user_id = sh.user_id " &
            "WHERE sh.ended_at >= @fromD AND sh.ended_at < @toD " &
            "AND sh.variance IS NOT NULL AND ABS(sh.variance) >= 0.01 " &
            "ORDER BY ABS(sh.variance) DESC, sh.ended_at DESC LIMIT 1", conn)
            cmd.Parameters.AddWithValue("@fromD", _fromDate.Date)
            cmd.Parameters.AddWithValue("@toD", _toDate.Date.AddDays(1))
            Using rdr = cmd.ExecuteReader()
                If rdr.Read() Then
                    _diffN = SafeInt(rdr("n"))
                    _diffUserId = SafeInt(rdr("user_id"))
                    _diffName = SafeStr(rdr("fname"))
                    _diffWorst = SafeDec(rdr("variance"))
                    _diffDay = Convert.ToDateTime(rdr("ended_at")).Date
                End If
            End Using
        End Using
    End Sub

    Private Shared Function BuildWaitingRow() As Control
        Dim voids As Card
        If _voidN = 0 Then
            voids = LiveKit.WaitTile(Icons.Cancel, Tone.Danger, "No voided sales",
                "In the dates shown", False, Sub() ShowOnly(ALL_STATUS))
        Else
            voids = LiveKit.WaitTile(Icons.Cancel, Tone.Danger,
                _voidN & If(_voidN = 1, " voided sale", " voided sales") & "  " & ChrW(183) & "  " & Money(_voidAmt),
                "Each one OK'd by an Admin - click to list them", True, Sub() ShowOnly("Voided"))
        End If

        Dim refunds As Card
        If _refundN = 0 Then
            refunds = LiveKit.WaitTile(Icons.Returns, Tone.Warning, "No refunds",
                "Nothing returned in the dates shown", False, Sub() ShowOnly(ALL_STATUS))
        Else
            refunds = LiveKit.WaitTile(Icons.Returns, Tone.Warning,
                _refundN & If(_refundN = 1, " sale", " sales") & " refunded  " & ChrW(183) & "  " & Money(_refundAmt) & " back",
                "Refunded or returned - click to list them", True, Sub() ShowOnly(ANY_REFUND))
        End If

        Dim drawer As Card
        If _diffN = 0 Then
            drawer = LiveKit.WaitTile(Icons.Calculator, Tone.Info, "Drawers balanced",
                "No shift closed short or over", False, Sub() ShowOnly(ALL_STATUS))
        Else
            Dim first As String = _diffName.Split(" "c)(0)
            drawer = LiveKit.WaitTile(Icons.Calculator, Tone.Info,
                _diffN & If(_diffN = 1, " drawer", " drawers") & " short or over",
                "Largest: " & first & " " & If(_diffWorst < 0, "short ", "over ") & Money(Math.Abs(_diffWorst)) &
                " on " & _diffDay.ToString("MMM d"), True, Sub() ShowShift())
        End If
        Return LiveKit.WaitRow({voids, refunds, drawer})
    End Function

    ' Tile click: filter the table to what the tile counted.
    Private Shared Sub ShowOnly(status As String)
        _statusFilter = status
        _currentPage = 0
        RebuildKeepingFilters()
    End Sub

    Private Shared Sub ShowShift()
        _statusFilter = ALL_STATUS
        If _cashiers.Any(Function(c) c.UserId = _diffUserId) Then _cashierId = _diffUserId
        _fromDate = _diffDay : _toDate = _diffDay
        _currentPage = 0
        RebuildKeepingFilters()
    End Sub

    ' Redraw the whole page (the filter fields show the new picks).
    Private Shared Sub RebuildKeepingFilters()
        If _container Is Nothing OrElse _container.IsDisposed Then Return
        LoadPage()
        Render()
    End Sub

    ' Opened from another screen (Financial Reports' tiles) already filtered:
    ' a date range, optionally only refunded / returned sales, optionally one
    ' cashier.
    Public Shared Sub OpenFiltered(container As Panel, fromD As Date, toD As Date,
                                   Optional anyRefund As Boolean = False,
                                   Optional cashierId As Integer = 0)
        _container = container
        _searchQuery = ""
        _cashierId = 0
        _statusFilter = If(anyRefund, ANY_REFUND, ALL_STATUS)
        _fromDate = fromD.Date
        _toDate = toD.Date
        _currentPage = 0
        ComputePageSize()
        LoadFilterOptions()
        If cashierId > 0 AndAlso _cashiers.Any(Function(c) c.UserId = cashierId) Then _cashierId = cashierId
        LoadPage()
        Render()
    End Sub

    ' A page that cannot fit on screen defeats the pager, so size the page to
    ' the viewport rather than paging 50 rows into a much smaller area.
    Private Shared Sub ComputePageSize()
        _pageSize = MAX_PAGE_SIZE
        If _container Is Nothing Then Return
        Dim viewport As Integer = _container.ClientSize.Height - CHROME_H
        If viewport < 120 Then Return          ' not laid out yet — keep the ceiling
        Dim fits As Integer = (viewport - 4) \ ROW_H
        _pageSize = Math.Max(4, Math.Min(MAX_PAGE_SIZE, fits))
    End Sub

    ' Re-query with current filters, without rebuilding the filter controls.
    Private Shared Sub ReQuery(Optional resetPage As Boolean = True)
        If resetPage Then _currentPage = 0
        LoadPage()
        PopulateRows()
        UpdateSummaryLabels()
        UpdatePager()
        RefreshWaiting()
    End Sub

    ' The strip and the Live note, redrawn in place (old controls disposed).
    Private Shared Sub RefreshWaiting()
        If _waitHost IsNot Nothing AndAlso Not _waitHost.IsDisposed Then
            ScreenHost.Clear(_waitHost)
            _waitHost.Controls.Add(BuildWaitingRow())
        End If
        If _liveHost IsNot Nothing AndAlso Not _liveHost.IsDisposed Then
            ScreenHost.Clear(_liveHost)
            Dim note = LiveKit.LiveNote(DateTime.Now)
            note.Dock = DockStyle.Fill
            _liveHost.Controls.Add(note)
        End If
    End Sub

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Sub LoadFilterOptions()
        _cashiers.Clear()
        _cashiers.Add(New CashierOption With {.UserId = 0, .Name = ALL_CASHIERS})
        _statuses.Clear()
        _statuses.Add(ALL_STATUS)
        _statuses.Add(ANY_REFUND)

        Try
            Using conn = Db.GetConnection()
                conn.Open()

                ' Only cashiers who actually have sales.
                Using cmd As New MySqlCommand(
                    "SELECT DISTINCT u.user_id, u.full_name FROM sales s " &
                    "JOIN users u ON u.user_id = s.user_id ORDER BY u.full_name", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _cashiers.Add(New CashierOption With {
                                .UserId = SafeInt(rdr("user_id")),
                                .Name = SafeStr(rdr("full_name"))
                            })
                        End While
                    End Using
                End Using

                ' Statuses straight from the data, so the list can never drift
                ' from what the table actually contains.
                Using cmd As New MySqlCommand(
                    "SELECT DISTINCT status FROM sales " &
                    "WHERE status IS NOT NULL AND status <> '' ORDER BY status", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _statuses.Add(SafeStr(rdr("status")))
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load the filter options: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Function BuildWhere() As String
        Dim sb As New System.Text.StringBuilder(
            "WHERE s.sale_datetime >= @fromD AND s.sale_datetime < @toD ")
        If _cashierId > 0 Then sb.Append("AND s.user_id = @uid ")
        If _statusFilter = ANY_REFUND Then
            sb.Append("AND s.status IN ('Refunded','Partially Refunded') ")
        ElseIf _statusFilter <> ALL_STATUS Then
            sb.Append("AND s.status = @st ")
        End If
        If _searchQuery <> "" Then
            sb.Append("AND (s.sale_no LIKE @q OR COALESCE(u.full_name,'') LIKE @q) ")
        End If
        Return sb.ToString()
    End Function

    Private Shared Sub AddWhereParams(cmd As MySqlCommand)
        cmd.Parameters.AddWithValue("@fromD", _fromDate.Date)
        ' Exclusive upper bound one day past "To" so same-day sales are kept.
        cmd.Parameters.AddWithValue("@toD", _toDate.Date.AddDays(1))
        If _cashierId > 0 Then cmd.Parameters.AddWithValue("@uid", _cashierId)
        If _statusFilter <> ALL_STATUS AndAlso _statusFilter <> ANY_REFUND Then cmd.Parameters.AddWithValue("@st", _statusFilter)
        If _searchQuery <> "" Then cmd.Parameters.AddWithValue("@q", "%" & _searchQuery & "%")
    End Sub

    Private Shared Sub LoadPage()
        _rows.Clear()
        _totalRows = 0
        _sumTotal = 0D : _sumCount = 0 : _sumAvg = 0D : _sumVat = 0D

        Dim joins As String =
            "FROM sales s " &
            "JOIN users u ON u.user_id = s.user_id " &
            "LEFT JOIN payment_methods pm ON pm.method_id = s.method_id "

        Try
            Using conn = Db.GetConnection()
                conn.Open()

                ' 1) Summary over the WHOLE filtered set (not just this page).
                ' Money is counted the way the cashier's Home counts it: sales
                ' that still carry money (Completed / Partially Refunded), net
                ' of refunds. Voided and fully refunded rows are listed but add
                ' nothing - before, "All statuses" summed them in at full value.
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) AS n_rows, " &
                    "COALESCE(SUM(CASE WHEN " & KEPT_SQL & " THEN 1 ELSE 0 END),0) AS n, " &
                    "COALESCE(SUM(CASE WHEN " & KEPT_SQL & " THEN " & ReceiptDocs.NetSaleSql & " ELSE 0 END),0) AS sum_total, " &
                    "COALESCE(SUM(CASE WHEN " & KEPT_SQL & " THEN " & KEPT_VAT_SQL & " ELSE 0 END),0) AS sum_vat " &
                    joins & BuildWhere(), conn)
                    AddWhereParams(cmd)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            _totalRows = SafeInt(rdr("n_rows"))
                            _sumCount = SafeInt(rdr("n"))
                            _sumTotal = SafeDec(rdr("sum_total"))
                            _sumAvg = If(_sumCount > 0, Math.Round(_sumTotal / _sumCount, 2), 0D)
                            _sumVat = SafeDec(rdr("sum_vat"))
                        End If
                    End Using
                End Using

                Dim totalPages As Integer =
                    Math.Max(1, CInt(Math.Ceiling(_totalRows / _pageSize)))
                If _currentPage > totalPages - 1 Then _currentPage = totalPages - 1
                If _currentPage < 0 Then _currentPage = 0

                LoadWaiting(conn)

                ' 2) Just this page.
                Using cmd As New MySqlCommand(
                    "SELECT s.sale_no, s.sale_datetime, u.full_name, " &
                    "COALESCE(pm.name,'—') AS method_name, " &
                    "COALESCE(s.discount_type,'None') AS discount_type, " &
                    "s.subtotal, s.discount_amount, s.vat_amount, s.total, s.status, " &
                    ReceiptDocs.NetSaleSql & " AS net " &
                    joins & BuildWhere() &
                    "ORDER BY s.sale_datetime DESC, s.sale_id DESC " &
                    "LIMIT @lim OFFSET @off", conn)
                    AddWhereParams(cmd)
                    cmd.Parameters.AddWithValue("@lim", _pageSize)
                    cmd.Parameters.AddWithValue("@off", _currentPage * _pageSize)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _rows.Add(New SaleRow With {
                                .SaleNo = SafeStr(rdr("sale_no")),
                                .SaleAt = If(IsDBNull(rdr("sale_datetime")), DateTime.MinValue,
                                             Convert.ToDateTime(rdr("sale_datetime"))),
                                .Cashier = SafeStr(rdr("full_name")),
                                .Method = SafeStr(rdr("method_name")),
                                .DiscountType = SafeStr(rdr("discount_type")),
                                .Subtotal = SafeDec(rdr("subtotal")),
                                .Discount = SafeDec(rdr("discount_amount")),
                                .Vat = SafeDec(rdr("vat_amount")),
                                .Total = SafeDec(rdr("total")),
                                .Net = SafeDec(rdr("net")),
                                .Status = SafeStr(rdr("status"))
                            })
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load sales: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Function SafeInt(o As Object) As Integer
        If o Is Nothing OrElse IsDBNull(o) Then Return 0
        Return Convert.ToInt32(o)
    End Function

    Private Shared Function SafeDec(o As Object) As Decimal
        If o Is Nothing OrElse IsDBNull(o) Then Return 0D
        Return Convert.ToDecimal(o)
    End Function

    Private Shared Function SafeStr(o As Object) As String
        If o Is Nothing OrElse IsDBNull(o) Then Return ""
        Return o.ToString()
    End Function

    Private Shared Function Money(v As Decimal) As String
        Return Peso & v.ToString("N2")
    End Function

    ' =========================================================================
    '  RENDER
    ' =========================================================================
    Private Shared Sub Render()
        _container.SuspendLayout()
        ScreenHost.Clear(_container)
        _reflowAttached = False
        _container.BackColor = MintBg

        Dim tableWrapper As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = MintBg, .Padding = New Padding(0)
        }

        Dim listArea As New BufferedPanel With {
            .Dock = DockStyle.Fill, .BackColor = MintBg, .Padding = New Padding(2, Theme.RadiusLg \ 2, 2, 2)
        }
        AddHandler listArea.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        _scrollHost = New Panel With {
            .Dock = DockStyle.Fill,
            .BackColor = Theme.Clear,
            .AutoScroll = True,
            .Padding = New Padding(0)
        }

        Dim colHdr As Panel = BuildColHeader()
        colHdr.Dock = DockStyle.Top

        Dim pagerBar As Panel = BuildPagerBar()
        pagerBar.Dock = DockStyle.Bottom

        Dim bottomPad As New Panel With {
            .Dock = DockStyle.Bottom, .Height = 12, .BackColor = Theme.Clear
        }

        ' bottomPad added before pagerBar so the gap lands between the last row
        ' and the pager rule, not below the pager.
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

        ' Waiting on you, under the figures.
        _waitHost = New Panel With {
            .Dock = DockStyle.Top, .Height = WAIT_H, .BackColor = MintBg,
            .Padding = New Padding(SIDE_PAD - Card.Inset, 0, SIDE_PAD - Card.Inset, Theme.S2)}

        Dim topRegion As Panel = BuildTopRegion()
        topRegion.Dock = DockStyle.Top

        _container.Controls.Add(tableWrapper)
        _container.Controls.Add(_waitHost)
        _container.Controls.Add(summary)
        _container.Controls.Add(topRegion)

        _container.ResumeLayout()

        PopulateRows()
        UpdateSummaryLabels()
        UpdatePager()
        RefreshWaiting()
        StartLive()
    End Sub

    ' =========================================================================
    '  TOP REGION  —  72px title bar + 56px filter bar
    ' =========================================================================
    Private Shared Function BuildTopRegion() As Panel
        Dim region As New Panel With {.BackColor = MintBg, .AutoSize = False, .Height = 128}

        ' ── Title bar ────────────────────────────────────────────────────────
        Dim titleBar As New Panel With {
            .Height = 72, .Dock = DockStyle.Top, .BackColor = Theme.Clear
        }

        titleBar.Controls.Add(New Label With {
            .Text = "Sales Overview",
            .Font = Theme.Bold(28),
            .ForeColor = MintDark,
            .AutoSize = True,
            .Location = New Point(SIDE_PAD, 16)
        })

        Dim pill As New Label With {
            .Text = "Read-only",
            .Font = Theme.Semibold(9.0F),
            .ForeColor = SubText,
            .BackColor = Theme.N150,
            .AutoSize = True,
            .Padding = New Padding(10, 5, 10, 5),
            .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }
        RoundLabel(pill, Theme.RadiusLg)

        ' ── Search ───────────────────────────────────────────────────────────
        Dim searchWrap As New Panel With {
            .Size = New Size(250, 34),
            .BackColor = CardBg,
            .Cursor = Cursors.IBeam,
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
                Using p As New Pen(If(searchFocused, MintPrimary, RowDivider),
                                   If(searchFocused, 1.8F, 1.0F))
                    e.Graphics.DrawRoundedRectangle(p, rc, Theme.RadiusMd)
                End Using
                Using p As New Pen(Theme.N350, 1.4F)
                    e.Graphics.DrawEllipse(p, 10, 10, 12, 12)
                    e.Graphics.DrawLine(p, 20, 20, 25, 25)
                End Using
            End Sub

        Dim txtSearch As New TextBox With {
            .Font = Theme.Regular(10),
            .BorderStyle = BorderStyle.None,
            .BackColor = CardBg,
            .ForeColor = If(_searchQuery = "", SubText, Theme.N800),
            .Text = If(_searchQuery = "", SEARCH_PLACEHOLDER, _searchQuery),
            .Location = New Point(34, 9),
            .Width = 204
        }

        ' Debounced — this search hits the DB, so no query per keystroke.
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
                pill.Left = titleBar.Width - pill.Width - SIDE_PAD
                pill.Top = (titleBar.Height - pill.Height) \ 2
                searchWrap.Left = pill.Left - searchWrap.Width - 10
                searchWrap.Top = (titleBar.Height - searchWrap.Height) \ 2
            End Sub

        titleBar.Controls.Add(searchWrap)
        titleBar.Controls.Add(pill)

        ' ── Filter bar ───────────────────────────────────────────────────────
        Dim filterBar As New Panel With {
            .Height = 56, .Dock = DockStyle.Top, .BackColor = Theme.Clear
        }

        Dim lblFrom As New Label With {
            .Text = "From", .Font = Theme.Regular(9.5F), .ForeColor = SubText,
            .AutoSize = True, .Location = New Point(SIDE_PAD, 19), .BackColor = Theme.Clear
        }
        ' Declared before the fields so each picker can nudge the other when
        ' the range inverts; assigned immediately below.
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
            .AutoSize = True, .Location = New Point(boxFrom.Right + 16, 19),
            .BackColor = Theme.Clear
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

        Dim lblCashier As New Label With {
            .Text = "Cashier", .Font = Theme.Regular(9.5F), .ForeColor = SubText,
            .AutoSize = True, .Location = New Point(boxTo.Right + 24, 19),
            .BackColor = Theme.Clear
        }
        ' _cashiers and this name list stay in the same order, so the picked
        ' index maps straight back to the CashierOption behind it.
        Dim cashierNames As New List(Of String)
        For Each c In _cashiers
            cashierNames.Add(c.Name)
        Next
        Dim boxCashier As Panel = FilterFields.MakeSelectField(cashierNames, 186,
            Math.Max(0, _cashiers.FindIndex(Function(c) c.UserId = _cashierId)),
            Sub(i As Integer)
                _cashierId = If(i >= 0 AndAlso i < _cashiers.Count, _cashiers(i).UserId, 0)
                ReQuery()
            End Sub)
        boxCashier.Location = New Point(boxTo.Right + 78, 11)

        Dim lblStatus As New Label With {
            .Text = "Status", .Font = Theme.Regular(9.5F), .ForeColor = SubText,
            .AutoSize = True, .Location = New Point(boxCashier.Right + 24, 19),
            .BackColor = Theme.Clear
        }
        ' Picked index maps back to the raw value in _statuses.
        Dim statusNames As List(Of String) = _statuses.Select(Function(st) If(st = ALL_STATUS, st, ShownStatus(st))).ToList()
        Dim boxStatus As Panel = FilterFields.MakeSelectField(statusNames, 158,
            Math.Max(0, _statuses.IndexOf(_statusFilter)),
            Sub(i As Integer)
                _statusFilter = If(i >= 0 AndAlso i < _statuses.Count,
                                   _statuses(i), ALL_STATUS)
                ReQuery()
            End Sub)
        boxStatus.Location = New Point(boxCashier.Right + 72, 11)

        ' "Live - updated" at the right end of the filter row.
        _liveHost = New Panel With {.Size = New Size(200, 18), .BackColor = Theme.Clear}
        AddHandler filterBar.Resize,
            Sub()
                _liveHost.Location = New Point(Math.Max(boxStatus.Right + 16, filterBar.Width - SIDE_PAD - _liveHost.Width),
                                               boxStatus.Top + (boxStatus.Height - _liveHost.Height) \ 2)
            End Sub

        filterBar.Controls.AddRange({lblFrom, boxFrom, lblTo, boxTo,
                                     lblCashier, boxCashier, lblStatus, boxStatus, _liveHost})

        region.Controls.Add(filterBar)
        region.Controls.Add(titleBar)
        Return region
    End Function

    ' =========================================================================
    '  SUMMARY STRIP  —  over the filtered set
    ' =========================================================================
    Private Shared Function BuildSummaryStrip() As Panel
        ' +12 so the 12px bottom padding does not eat into the card: the cards
        ' must be a full SUMMARY_H tall or the sub-label at y=100 clips.
        Dim bar As New Panel With {
            .Height = PageKit.KpiStripH,
            .BackColor = MintBg,
            .Padding = PageKit.KpiStripPadding(SIDE_PAD)
        }

        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill,
            .ColumnCount = 4,
            .RowCount = 1,
            .BackColor = Theme.PageBg,
            .CellBorderStyle = TableLayoutPanelCellBorderStyle.None
        }
        For i As Integer = 0 To 3
            grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25.0F))
        Next
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100))

        Dim c1 = MakeSummaryCard("Net Sales", MintPrimary, _lblSumTotal,
                                 "after refunds; voids not counted")
        Dim c2 = MakeSummaryCard("Transactions", MintDark, _lblSumCount,
                                 "sales that kept money")
        Dim c3 = MakeSummaryCard("Average Sale", MintDeep, _lblSumAvg,
                                 "net sales per transaction")
        Dim c4 = MakeSummaryCard("Total VAT", MintDeep, _lblSumVat,
                                 "in net sales, after refunds")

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

    Private Shared Function MakeSummaryCard(caption As String, valueClr As Color,
                                            ByRef valueLabel As Label,
                                            subLabel As String) As Panel
        Return PageKit.SummaryCard(caption, valueClr, subLabel, valueLabel)
    End Function
    ' Filters change the figures, so the labels are updated in place rather
    ' than by rebuilding the strip (which would also rebuild the filter bar).
    Private Shared Sub UpdateSummaryLabels()
        If _lblSumTotal IsNot Nothing Then _lblSumTotal.Text = Money(_sumTotal)
        If _lblSumCount IsNot Nothing Then _lblSumCount.Text = _sumCount.ToString("N0")
        If _lblSumAvg IsNot Nothing Then _lblSumAvg.Text = Money(_sumAvg)
        If _lblSumVat IsNot Nothing Then _lblSumVat.Text = Money(_sumVat)
    End Sub

    ' =========================================================================
    '  COLUMN HEADER  —  44px (must match BuildDataRow)
    ' =========================================================================
    Private Shared Function BuildColHeader() As Panel
        Dim hdr As New Panel With {.Height = Theme.HeaderRowH, .BackColor = Theme.N100}

        Dim labels As Label() = {
            MakeColLabel("SALE", New Point(24, 13)),
            MakeColLabel("CASHIER", New Point(0, 13)),
            MakeColLabel("DISCOUNT", New Point(0, 13)),
            MakeColLabel("SUBTOTAL", New Point(0, 13)),
            MakeColLabel("VAT", New Point(0, 13)),
            MakeColLabel("TOTAL", New Point(0, 13)),
            MakeColLabel("STATUS", New Point(0, 13))
        }
        hdr.Controls.AddRange(labels)

        AddHandler hdr.Resize,
            Sub()
                Dim w = hdr.Width
                labels(0).Left = 24
                labels(1).Left = CInt(w * 0.2)
                labels(2).Left = CInt(w * 0.38)
                labels(3).Left = CInt(w * 0.52)
                labels(4).Left = CInt(w * 0.63)
                labels(5).Left = CInt(w * 0.73)
                labels(6).Left = CInt(w * 0.86)
            End Sub


        Return hdr
    End Function

    Private Shared Function MakeColLabel(text As String, loc As Point) As Label
        Return PageKit.ColLabel(text)
    End Function
    ' =========================================================================
    '  ROWS
    ' =========================================================================
    Private Shared Sub PopulateRows()
        If _scrollHost Is Nothing Then Return

        _scrollHost.SuspendLayout()
        ' Dispose the old rows (Controls.Clear alone leaked their handles on
        ' every filter change).
        ScreenHost.Clear(_scrollHost)

        If _reflowAttached Then
            RemoveHandler _scrollHost.Resize, AddressOf ReflowScrollHost
            _reflowAttached = False
        End If

        If _rows.Count = 0 Then
            _scrollHost.Controls.Add(BuildEmptyRow("No sales match the current filters."))
        Else
            Dim y As Integer = 4
            For Each r As SaleRow In _rows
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

    Private Shared Function BuildDataRow(r As SaleRow, height As Integer) As Panel
        Dim p As New BufferedPanel With {.Height = height, .BackColor = Theme.Clear}
        Dim isVoided As Boolean = (r.Status.ToLower() = "voided")
        ' Voided and fully refunded sales kept no money: struck through.
        Dim keptNothing As Boolean = isVoided OrElse r.Status = "Refunded"
        Dim isReturned As Boolean = (r.Status = "Partially Refunded")

        AddHandler p.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                If TypeOf p.Tag Is Boolean AndAlso CBool(p.Tag) Then
                    Dim rect As New Rectangle(8, 3, p.Width - 16, height - 6)
                    Using br As New SolidBrush(RowHover)
                        e.Graphics.FillRoundedRectangle(br, rect, Theme.RadiusMd)
                    End Using
                End If
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 20, p.Height - 1, p.Width - 20, p.Height - 1)
                End Using
            End Sub

        ' Sale column: number over absolute timestamp
        Dim lblNo As New Label With {
            .Text = If(r.SaleNo = "", "—", r.SaleNo),
            .Font = Theme.Bold(11),
            .ForeColor = MintDark, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblWhen As New Label With {
            .Text = If(r.SaleAt = DateTime.MinValue, "—",
                       r.SaleAt.ToString("MMM d, yyyy  h:mm tt")),
            .Font = Theme.Regular(9),
            .ForeColor = FaintText, .AutoSize = True, .BackColor = Theme.Clear
        }

        ' Cashier column: name over payment method
        Dim lblCashier As New Label With {
            .Text = If(r.Cashier = "", "—", r.Cashier),
            .Font = Theme.Regular(10.5F),
            .ForeColor = SubText, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblMethod As New Label With {
            .Text = If(r.Method = "", "—", r.Method),
            .Font = Theme.Regular(9),
            .ForeColor = FaintText, .AutoSize = True, .BackColor = Theme.Clear
        }

        ' Discount column: type over amount
        Dim hasDisc As Boolean = (r.Discount > 0D)
        Dim lblDiscType As New Label With {
            .Text = If(r.DiscountType = "", "None", r.DiscountType),
            .Font = Theme.Regular(10),
            .ForeColor = If(hasDisc, SubText, FaintText),
            .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblDiscAmt As New Label With {
            .Text = If(hasDisc, "−" & Money(r.Discount), "—"),
            .Font = Theme.Regular(9),
            .ForeColor = If(hasDisc, AccentRed, FaintText),
            .AutoSize = True, .BackColor = Theme.Clear
        }

        Dim lblSubtotal As New Label With {
            .Text = Money(r.Subtotal),
            .Font = Theme.Regular(10.5F),
            .ForeColor = Theme.N800,
            .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblVat As New Label With {
            .Text = Money(r.Vat),
            .Font = Theme.Regular(10.5F),
            .ForeColor = SubText, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblTotal As New Label With {
            .Text = Money(r.Total),
            .Font = Theme.GetFont("Segoe UI", 12, If(keptNothing, FontStyle.Strikeout Or FontStyle.Bold, FontStyle.Bold)),
            .ForeColor = If(keptNothing, FaintText, MintPrimary),
            .AutoSize = True, .BackColor = Theme.Clear
        }
        ' A returned sale shows what the store kept under its original total.
        Dim lblNet As New Label With {
            .Text = If(isReturned, "kept " & Money(r.Net), If(keptNothing, If(isVoided, "voided", "fully refunded"), "")),
            .Font = Theme.Regular(8.5F),
            .ForeColor = If(isReturned, Theme.InfoText, FaintText),
            .AutoSize = True, .BackColor = Theme.Clear,
            .Visible = isReturned OrElse keptNothing
        }

        Dim badgeClr = GetStatusBadge(r.Status)
        Dim badge As New Label With {
            .Text = If(r.Status = "", "—", ShownStatus(r.Status)),
            .Font = Theme.Bold(9),
            .ForeColor = badgeClr.fore,
            .BackColor = badgeClr.back,
            .AutoSize = True,
            .Padding = New Padding(10, 4, 10, 4)
        }
        RoundLabel(badge, Theme.RadiusMd)

        p.Controls.AddRange({lblNo, lblWhen, lblCashier, lblMethod, lblDiscType, lblDiscAmt,
                             lblSubtotal, lblVat, lblTotal, lblNet, badge})

        AddHandler p.Resize,
            Sub()
                Dim w = p.Width
                ' Stacked by real heights so the first line never covers the second.
                Dim top1 As Integer = (height - (lblNo.PreferredHeight + lblWhen.PreferredHeight - 2)) \ 2
                Dim top2 As Integer = top1 + lblNo.PreferredHeight - 2

                lblNo.Left = 24 : lblNo.Top = top1
                lblWhen.Left = 24 : lblWhen.Top = top2

                Dim cx As Integer = CInt(w * 0.2)
                lblCashier.Left = cx : lblCashier.Top = top1
                lblMethod.Left = cx : lblMethod.Top = top2

                Dim dx As Integer = CInt(w * 0.38)
                lblDiscType.Left = dx : lblDiscType.Top = top1
                lblDiscAmt.Left = dx : lblDiscAmt.Top = top2

                lblSubtotal.Left = CInt(w * 0.52)
                lblSubtotal.Top = (height - lblSubtotal.Height) \ 2
                lblVat.Left = CInt(w * 0.63)
                lblVat.Top = (height - lblVat.Height) \ 2
                lblTotal.Left = CInt(w * 0.73)
                If lblNet.Visible Then
                    Dim blockH As Integer = lblTotal.Height + lblNet.Height - 2
                    lblTotal.Top = (height - blockH) \ 2
                    lblNet.Left = lblTotal.Left + 1 : lblNet.Top = lblTotal.Bottom - 2
                Else
                    lblTotal.Top = (height - lblTotal.Height) \ 2
                End If
                badge.Left = CInt(w * 0.86)
                badge.Top = (height - badge.Height) \ 2
            End Sub

        PropagateHover(p)
        Return p
    End Function

    Private Shared Function GetStatusBadge(status As String) As (fore As Color, back As Color)
        Select Case status.ToLower()
            Case "completed" : Return BadgeCompleted
            Case "partially refunded", "returned" : Return (Theme.InfoText, Theme.InfoBg)
            Case "refunded" : Return BadgeReturned
            Case "voided", "cancelled" : Return BadgeNeutral
            Case "onhold", "held", "pending" : Return BadgeAmber
            Case Else : Return BadgeNeutral
        End Select
    End Function

    Private Shared Function BuildEmptyRow(message As String) As Panel
        Return PageKit.EmptyHost(message, Icons.Cart)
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
            .Font = Theme.Regular(9.5F), .ForeColor = SubText,
            .AutoSize = True, .BackColor = Theme.Clear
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
                Dim totalPages As Integer =
                    Math.Max(1, CInt(Math.Ceiling(_totalRows / _pageSize)))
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
            _lblPageInfo.Text = "No sales"
        Else
            Dim firstRow As Integer = _currentPage * _pageSize + 1
            Dim lastRow As Integer = Math.Min(_totalRows, firstRow + _rows.Count - 1)
            _lblPageInfo.Text =
                $"Showing {firstRow:N0}–{lastRow:N0} of {_totalRows:N0}   ·   Page {_currentPage + 1} of {totalPages}"
        End If
        _btnPrev.Enabled = (_currentPage > 0)
        _btnNext.Enabled = (_currentPage < totalPages - 1)
        If _lblPageInfo.Parent IsNot Nothing Then _lblPageInfo.Parent.PerformLayout()
    End Sub

    ' =========================================================================
    '  SHARED HELPERS
    ' =========================================================================
    Private Shared Function MakePillButton(text As String, width As Integer,
                                           backClr As Color, foreClr As Color) As Button
        Dim b As New Button With {
            .Text = text,
            .Size = New Size(width, 34),
            .FlatStyle = FlatStyle.Flat,
            .Font = Theme.Regular(9.5F),
            .Cursor = Cursors.Hand,
            .BackColor = backClr,
            .ForeColor = foreClr,
            .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }
        b.FlatAppearance.BorderSize = 0
        Dim normalClr As Color = backClr
        Dim hoverClr As Color = Theme.Darken(backClr, 12)
        AddHandler b.Paint,
            Sub(s, e)
                Dim bb = CType(s, Button)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim rect = bb.ClientRectangle : rect.Inflate(-1, -1)
                Using br As New SolidBrush(bb.BackColor)
                    g.FillRoundedRectangle(br, rect, Theme.RadiusMd)
                End Using
                TextRenderer.DrawText(g, bb.Text, bb.Font, bb.ClientRectangle, bb.ForeColor,
                    TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End Sub
        AddHandler b.MouseEnter, Sub()
                                     Motion.FadeBack(b, hoverClr)
                                     b.Invalidate()
                                 End Sub
        AddHandler b.MouseLeave, Sub()
                                     Motion.FadeBack(b, normalClr)
                                     b.Invalidate()
                                 End Sub
        Return b
    End Function

    Private Shared Sub RoundLabel(lbl As Label, radius As Integer)
        Dim apply As Action =
            Sub()
                If lbl.Width <= radius OrElse lbl.Height <= radius Then Return
                Dim path As New GraphicsPath()
                Dim r As Integer = radius
                path.AddArc(0, 0, r, r, 180, 90)
                path.AddArc(lbl.Width - r, 0, r, r, 270, 90)
                path.AddArc(lbl.Width - r, lbl.Height - r, r, r, 0, 90)
                path.AddArc(0, lbl.Height - r, r, r, 90, 90)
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
