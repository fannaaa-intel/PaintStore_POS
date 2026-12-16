Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

Public Class AccountantDashPanelBuilder

    ' ── PALETTE ──────────────────────────────────────────────────────────────
    Private Shared ReadOnly MintDark As Color = Theme.Dark
    Private Shared ReadOnly MintPrimary As Color = Theme.Primary
    Private Shared ReadOnly MintDeep As Color = Theme.Deep
    Private Shared ReadOnly MintBg As Color = Theme.PageBg
    Private Shared ReadOnly CardBg As Color = Theme.White
    Private Shared ReadOnly SubText As Color = Theme.SubText
    Private Shared ReadOnly FaintText As Color = Theme.FaintText
    Private Shared ReadOnly RowDivider As Color = Theme.RowDivider
    Private Shared ReadOnly RowHover As Color = Theme.RowHover
    Private Shared ReadOnly AccentOrange As Color = Theme.Warning
    Private Shared ReadOnly AccentBlue As Color = Theme.Info
    Private Shared ReadOnly AccentRed As Color = Theme.Danger
    Private Shared ReadOnly Peso As String = ChrW(8369)

    ' ── DATA MODELS ──────────────────────────────────────────────────────────
    Private Class SaleRow
        Public SaleNo As String
        Public Cashier As String
        Public PayMethod As String
        Public Total As Decimal
        Public SaleDate As DateTime
    End Class

    Private Class PoRow
        Public PoNo As String
        Public Supplier As String
        Public TotalCost As Decimal
        Public Status As String
        Public OrderDate As DateTime
    End Class

    ' ── STATE ────────────────────────────────────────────────────────────────
    Private Shared _container As Panel

    Private Shared _revenue As Decimal
    ' Purchases RECEIVED in the period (PurchaseCost): goods Inventory took
    ' in, at the accepted units' PO cost. Not orders placed.
    Private Shared _expenses As Decimal
    ' Open Purchase Orders (committed, not yet received). Shown on its own,
    ' never in Expenses or Net Profit.
    Private Shared _openCommitted As Decimal
    ' Cost of goods actually SOLD in the period, from the cost snapshot on
    ' each sale line. This is what gross profit must be measured against --
    ' _expenses (purchases received) is money spent on stock, most of
    ' which is still sitting on the shelf.
    Private Shared _cogs As Decimal
    ' Drawer pay-outs (operating expenses) and old pay-ins, for Net Profit.
    Private Shared _payOuts As Decimal
    Private Shared _payIns As Decimal

    Private Shared _recentSales As New List(Of SaleRow)
    Private Shared _recentPos As New List(Of PoRow)
    Private Shared _topMethod As String
    Private Shared _txnCount As Integer
    Private Shared _vatCollected As Decimal
    Private Shared _inventoryValue As Decimal

    ' ── WAITING ON YOU / LIVE (Dec 2026) ─────────────────────────────────────
    Private Shared _owed As Decimal              ' unpaid supplier bills (Payables)
    Private Shared _owedPos As Integer
    Private Shared _deletedN As Integer          ' ledger entries deleted in the period
    Private Shared _exported As Boolean          ' Income Statement for the period saved/printed
    Private Shared _signature As String = ""
    Private Shared _liveTimer As Timer
    Private Shared _loadedAt As DateTime
    Private Const LIVE_MS As Integer = 30000

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadDash(container As Panel)
        StopLive()
        _container = container
        LoadData()
        _loadedAt = DateTime.Now
        Render()
    End Sub

    ' =========================================================================
    '  LIVE
    '  Every 30 s: read a small signature of the books and redraw only when
    '  it changed. The old page is disposed through ScreenHost.Clear; the timer
    '  stops itself once the Dashboard is no longer on screen.
    ' =========================================================================
    Private Shared Sub StartLive(container As Panel, root As Control)
        StopLive()
        If _signature = "" Then Return
        Dim seen As String = _signature
        Dim t As New Timer With {.Interval = LIVE_MS}
        _liveTimer = t
        AddHandler t.Tick,
            Sub()
                If LiveKit.PageGone(container, root) Then
                    t.Stop()
                    Return
                End If
                If LiveKit.WindowIdle(container) OrElse container.ContainsFocus AndAlso
                   TypeOf container.FindForm()?.ActiveControl Is DateTimePicker Then Return
                Dim now As String = LoadSignature()
                If now = "" OrElse now = seen Then Return
                t.Stop()
                LoadDash(container)
                Motion.Reveal(container)
                Toast.Info(container, "The books changed - dashboard updated.")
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

    ' Everything the page shows that other people can change, in one string.
    Private Shared Function LoadSignature() As String
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Return LoadSignature(conn)
            End Using
        Catch ex As Exception
            ErrorLog.Write("AccountantDash LoadSignature", ex)
            Return ""
        End Try
    End Function

    Private Shared Function LoadSignature(conn As MySqlConnection) As String
        Using cmd As New MySqlCommand(
            "SELECT CONCAT_WS('|', " &
            "(SELECT COUNT(*) FROM sales), (SELECT COALESCE(MAX(sale_id),0) FROM sales), " &
            "(SELECT COUNT(*) FROM sales WHERE status IN ('Completed','Partially Refunded','Refunded')), " &
            "(SELECT COUNT(*) FROM returns), (SELECT COALESCE(MAX(return_id),0) FROM returns), " &
            "(SELECT COALESCE(MAX(movement_id),0) FROM cash_movements), " &
            "(SELECT COALESCE(MAX(movement_id),0) FROM stock_movements WHERE reference_type = 'receive'), " &
            "(SELECT COUNT(*) FROM purchase_orders), (SELECT COUNT(*) FROM purchase_orders WHERE status IN ('Ordered','Partially Received')), " &
            "(SELECT COUNT(*) FROM supplier_payments), (SELECT COUNT(*) FROM purchase_orders WHERE paid_at IS NOT NULL), " &
            If(LedgerExclusions.TableExists(conn), "(SELECT COUNT(*) FROM ledger_exclusions), ", "0, ") &
            "(SELECT COUNT(*) FROM activity_logs WHERE action = 'REPORT_EXPORT'), " &
            "(SELECT COALESCE(SUM(stock_qty),0) FROM products WHERE is_active = 1))", conn)
            Return LiveKit.SigText(cmd.ExecuteScalar())
        End Using
    End Function

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Sub LoadData()
        _revenue = 0 : _expenses = 0 : _cogs = 0 : _openCommitted = 0
        _payOuts = 0 : _payIns = 0
        _recentSales.Clear() : _recentPos.Clear()
        _topMethod = "N/A" : _txnCount = 0 : _vatCollected = 0 : _inventoryValue = 0

        Dim saleClause As String = BuildDateClause("s.sale_datetime")
        Dim poClause As String = BuildDateClause("po.order_date")


        Try
            Using conn = Db.GetConnection()
                conn.Open()

                ' Revenue = gross sales less refunds paid in the period, the same
                ' figure the Income screen reports. 'Refunded' sales stay in the
                ' gross and the refund comes off once; before, a partly refunded
                ' sale counted in full with nothing taken off, so this card and
                ' the Income screen disagreed.
                Dim refundClause As String = BuildDateClause("r.return_datetime")
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(total),0) FROM sales s WHERE status IN ('Completed','Partially Refunded','Refunded')" &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeSale, "s.sale_id") &
                    If(saleClause <> "", " AND " & saleClause, ""), conn)
                    _revenue = Convert.ToDecimal(cmd.ExecuteScalar())
                End Using
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(r.total_refund),0) FROM returns r WHERE 1=1" &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeReturn, "r.return_id") &
                    If(refundClause <> "", " AND " & refundClause, ""), conn)
                    _revenue -= Convert.ToDecimal(cmd.ExecuteScalar())
                End Using
                ' Expenses: purchases count only once Inventory receives them
                ' (the one rule, PurchaseCost.vb). A Draft or Ordered PO is not
                ' an expense; what it will cost is the separate figure below.
                ' booksOnly: entries deleted in Accountant > Ledger stay out of the totals.
                _expenses = PurchaseCost.ReceivedCost(conn, AccountantPeriod.FromDate, AccountantPeriod.ToDate, booksOnly:=True)
                _openCommitted = PurchaseCost.OpenCommitted(conn)

                ' Cost of goods sold, less the cost of units returned -- the one
                ' rule shared with the Income Statement and Trial Balance.
                _cogs = AccountantPeriod.CostOfGoodsSold(conn, AccountantPeriod.FromDate, AccountantPeriod.ToDate, booksOnly:=True)
                Dim cash = AccountantPeriod.CashExpenses(conn, AccountantPeriod.FromDate, AccountantPeriod.ToDate, booksOnly:=True)
                _payOuts = cash.PayOuts
                _payIns = cash.PayIns

                ' Inventory Value
                ' Valued at COST, not sell price: stock on the shelf is money spent,
                ' and valuing it at retail books profit that has not been earned yet.
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(stock_qty * COALESCE(NULLIF(cost_price,0), unit_price)),0) FROM products " &
                    "WHERE is_active = 1", conn)
                    _inventoryValue = Convert.ToDecimal(cmd.ExecuteScalar())
                End Using



                ' VAT Collected = the Ledger's Output Tax for the period: VAT on
                ' every sale that counts as revenue, less the VAT inside the
                ' period's refunds (AccountantLedgerPanelBuilder.ReturnVat, the
                ' same split the journal posts). It used to leave fully refunded
                ' sales out but keep the VAT of partly refunded ones whole, so it
                ' ran above the Trial Balance whenever anything was returned.
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(CASE WHEN vat_amount <= 0 THEN ROUND(total*12/112,2) ELSE vat_amount END),0) " &
                    "FROM sales s WHERE status IN " & AccountantPeriod.RevenueStatusesSql &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeSale, "s.sale_id") &
                    If(saleClause <> "", " AND " & saleClause, ""), conn)
                    _vatCollected = Convert.ToDecimal(cmd.ExecuteScalar())
                End Using
                Dim returnTax = AccountantLedgerPanelBuilder.ReturnVat(conn)
                Using cmd As New MySqlCommand(
                    "SELECT r.return_id FROM returns r WHERE 1=1" &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeReturn, "r.return_id") &
                    If(refundClause <> "", " AND " & refundClause, ""), conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim tax As Decimal = 0D
                            returnTax.TryGetValue(Convert.ToInt32(rdr("return_id")), tax)
                            _vatCollected -= tax
                        End While
                    End Using
                End Using

                ' Transaction count
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM sales s WHERE status IN ('Completed','Partially Refunded')" &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeSale, "s.sale_id") &
                    If(saleClause <> "", " AND " & saleClause, ""), conn)
                    _txnCount = Convert.ToInt32(cmd.ExecuteScalar())
                End Using

                ' Top payment method
                Using cmd As New MySqlCommand(
                    "SELECT pm.name FROM sales s " &
                    "JOIN payment_methods pm ON s.method_id = pm.method_id " &
               "WHERE s.status IN ('Completed','Partially Refunded')" &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeSale, "s.sale_id") &
                    If(saleClause <> "", " AND " & saleClause, "") &
                    " GROUP BY pm.name ORDER BY COUNT(*) DESC LIMIT 1", conn)
                    Dim res = cmd.ExecuteScalar()
                    _topMethod = If(res IsNot Nothing AndAlso Not IsDBNull(res), res.ToString(), "N/A")
                End Using

                ' Recent Sales: what each sale kept after refunds, and never one
                ' the accountant deleted from the ledger (it used to show both
                ' the full original total and deleted sales).
                Using cmd As New MySqlCommand(
                    "SELECT s.sale_no, u.full_name, pm.name AS method, " & ReceiptDocs.NetSaleSql & " AS total, s.sale_datetime " &
                    "FROM sales s " &
                    "JOIN users u ON s.user_id = u.user_id " &
                    "LEFT JOIN payment_methods pm ON s.method_id = pm.method_id " &
                    "WHERE s.status IN ('Completed','Partially Refunded')" &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeSale, "s.sale_id") &
                    If(saleClause <> "", " AND " & saleClause, "") &
                    " ORDER BY s.sale_datetime DESC LIMIT 6", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _recentSales.Add(New SaleRow With {
                                .SaleNo = rdr("sale_no").ToString(),
                                .Cashier = rdr("full_name").ToString(),
                                .PayMethod = If(IsDBNull(rdr("method")), "—", rdr("method").ToString()),
                                .Total = If(IsDBNull(rdr("total")), 0D, Convert.ToDecimal(rdr("total"))),
                                .SaleDate = If(IsDBNull(rdr("sale_datetime")), DateTime.Now, Convert.ToDateTime(rdr("sale_datetime")))
                            })
                        End While
                    End Using
                End Using

                ' Recent POs — filtered
                Using cmd As New MySqlCommand(
                    "SELECT po.po_no, s.name AS sname, po.total_cost, po.status, po.order_date " &
        "FROM purchase_orders po " &
                    "JOIN suppliers s ON po.supplier_id = s.supplier_id " &
                    "WHERE po.status <> 'Cancelled'" &
                    If(poClause <> "", " AND " & poClause, "") &
                    " ORDER BY po.order_date DESC LIMIT 6", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _recentPos.Add(New PoRow With {
                                .PoNo = rdr("po_no").ToString(),
                                .Supplier = rdr("sname").ToString(),
                                .TotalCost = If(IsDBNull(rdr("total_cost")), 0D, Convert.ToDecimal(rdr("total_cost"))),
                                .Status = rdr("status").ToString(),
                                .OrderDate = If(IsDBNull(rdr("order_date")), DateTime.Today, Convert.ToDateTime(rdr("order_date")))
                            })
                        End While
                    End Using
                End Using

                LoadWaiting(conn)
                _signature = LoadSignature(conn)
            End Using
        Catch ex As Exception
            _signature = ""
            ErrorLog.Write("AccountantDash LoadData error", ex)
            AppModal.Show("Dashboard data could not be loaded. Check your database connection and try again.", "Load Error")
        End Try
    End Sub

    ' "Waiting on you": supplier bills, deleted ledger entries, the export.
    Private Shared Sub LoadWaiting(conn As MySqlConnection)
        _owed = 0D : _owedPos = 0 : _deletedN = 0 : _exported = False

        ' Unpaid supplier bills today: the Payables screen's figure (goods
        ' received, not yet paid; operational, so deleted entries still count).
        _owed = PurchaseCost.PayablesAsOf(conn, Date.Today).Payable
        Using cmd As New MySqlCommand(
            "SELECT COUNT(*) FROM purchase_orders po WHERE po.status IN ('Partially Received','Received') " &
            "AND po.paid_at IS NULL AND " & PurchaseCost.ReceivedValueSql("po") &
            " > COALESCE((SELECT SUM(sp.amount_paid) FROM supplier_payments sp WHERE sp.po_id = po.po_id), 0)", conn)
            _owedPos = Convert.ToInt32(cmd.ExecuteScalar())
        End Using

        ' Ledger entries deleted that fall in the period (by the entry's own date).
        If LedgerExclusions.TableExists(conn) Then
            Using cmd As New MySqlCommand(
                "SELECT COUNT(*) FROM ledger_exclusions le WHERE " &
                "(le.source_type = 'sale' AND EXISTS (SELECT 1 FROM sales x WHERE x.sale_id = le.source_id AND " & BuildDateClause("x.sale_datetime") & ")) OR " &
                "(le.source_type = 'return' AND EXISTS (SELECT 1 FROM returns x WHERE x.return_id = le.source_id AND " & BuildDateClause("x.return_datetime") & ")) OR " &
                "(le.source_type = 'cash' AND EXISTS (SELECT 1 FROM cash_movements x WHERE x.movement_id = le.source_id AND " & BuildDateClause("x.created_at") & ")) OR " &
                "(le.source_type = 'receipt' AND EXISTS (SELECT 1 FROM stock_movements x WHERE x.movement_id = le.source_id AND " & BuildDateClause("x.created_at") & "))", conn)
                _deletedN = Convert.ToInt32(cmd.ExecuteScalar())
            End Using
        End If

        ' Has the Income Statement for exactly this period left the system
        ' (saved as PDF or printed - both log REPORT_EXPORT with the period)?
        Using cmd As New MySqlCommand(
            "SELECT COUNT(*) FROM activity_logs WHERE action = 'REPORT_EXPORT' " &
            "AND details LIKE @d", conn)
            cmd.Parameters.AddWithValue("@d", "Income Statement (%) - " & AccountantPeriod.Text())
            _exported = Convert.ToInt32(cmd.ExecuteScalar()) > 0
        End Using
    End Sub

    ' The From / To period shared by the Accountant screens.
    Private Shared Function BuildDateClause(Optional col As String = "sale_datetime") As String
        Return AccountantPeriod.SqlRange(col)
    End Function

    ' =========================================================================
    '  RENDER
    ' =========================================================================
    Private Shared Sub Render()
        _container.SuspendLayout()
        ' Dispose the old page (a period change or a live redraw comes from a
        ' control on it, so ScreenHost waits until that click has finished).
        ScreenHost.Clear(_container)
        _container.BackColor = MintBg

        ' Body fills remaining space
        Dim body As Panel = BuildBody()
        body.Dock = DockStyle.Fill

        ' Top region: title + filter pills + KPI cards — all in one panel
        ' matching ProcurementDashPanelBuilder exactly: Height=256
        Dim topRegion As Panel = BuildTopRegion()
        topRegion.Dock = DockStyle.Top

        _container.Controls.Add(body)
        _container.Controls.Add(topRegion)
        _container.ResumeLayout()
        StartLive(_container, body)
    End Sub

    ' =========================================================================
    '  TOP REGION  (title + filter pills + 4 KPI cards)
    '  Uses Dock=Top stacking for each row — no absolute positioning, no width
    '  timing issues. The region auto-sizes to fit all content.
    ' =========================================================================
    Private Shared Function BuildTopRegion() As Panel
        Const SIDE_PAD As Integer = 24

        ' A laptop screen (container under ~700px tall) gets a shorter title
        ' row and KPI cards so the cards below keep enough height.
        Dim shortScreen As Boolean = _container.Height > 0 AndAlso _container.Height < 700

        Dim region As New Panel With {
            .BackColor = MintBg,
            .Padding = New Padding(0),
            .AutoSize = False
        }

        ' ── Row 1: Title bar (Dock=Top, Height=72) ──────────────────────────
        Dim titleBar As New Panel With {
            .Height = 72,
            .Dock = DockStyle.Top,
            .BackColor = Theme.Clear
        }
        Dim lblTitle As New Label With {
            .Text = "Dashboard",
            .Font = Theme.Bold(If(shortScreen, 22, 28)),
            .ForeColor = MintDark,
            .AutoSize = True,
            .Location = New Point(SIDE_PAD, If(shortScreen, 10, 16))
        }

        ' From / To sits at the right of the title row (it had a row of its
        ' own; that room now holds the "Waiting on you" strip), with the
        ' Live note under it.
        Dim period As Panel = AccountantPeriod.BuildFields(Sub() LoadDash(_container))
        Dim live = LiveKit.LiveNote(If(_loadedAt = DateTime.MinValue, DateTime.Now, _loadedAt))
        titleBar.Controls.AddRange({lblTitle, period, live})
        AddHandler titleBar.Resize,
            Sub()
                period.Location = New Point(titleBar.Width - SIDE_PAD - period.Width, If(shortScreen, 8, 12))
                live.Location = New Point(titleBar.Width - SIDE_PAD - live.Width, period.Bottom + 4)
            End Sub

        ' ── Row 2: Waiting on you (Dock=Top) ────────────────────────────────
        Dim inset As Integer = Card.Inset
        Dim waitBar As New Panel With {
            .Height = LiveKit.TileH + inset * 2,
            .Dock = DockStyle.Top,
            .BackColor = Theme.Clear,
            .Padding = New Padding(SIDE_PAD, 0, SIDE_PAD, 0)
        }
        waitBar.Controls.Add(BuildWaitingRow())

        ' ── Row 3: KPI cards (Dock=Top, Height=165) ─────────────────────────
        ' Use Dock=Top + Padding for side gutters so width is always correct.
        Dim kpiBar As New Panel With {
            .Height = 165,
            .Dock = DockStyle.Top,
            .BackColor = Theme.Clear,
            .Padding = New Padding(SIDE_PAD, 8, SIDE_PAD, 0)
        }

        Dim kpiRow As New TableLayoutPanel With {
            .Dock = DockStyle.Fill,
            .ColumnCount = 4,
            .RowCount = 1,
            .BackColor = Theme.Clear,
            .CellBorderStyle = TableLayoutPanelCellBorderStyle.None
        }
        For i = 0 To 3
            kpiRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25.0F))
        Next
        kpiRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100))

        ' Gross profit = revenue - cost of what was SOLD. The previous figure
        ' subtracted every purchase order raised in the period, so restocking
        ' showed up as a loss and a quiet month looked unusually profitable.
        Dim grossProfit As Decimal = _revenue - _cogs
        Dim marginPct As Decimal = If(_revenue > 0D, Math.Round(grossProfit * 100D / _revenue, 1), 0D)
        Dim netClr As Color
        Dim netSign As String
        Dim netSub As String

        If grossProfit > 0 Then
            netClr = MintDeep
            netSign = "+"
            netSub = marginPct.ToString("0.#") & "% margin on goods sold"
        ElseIf grossProfit < 0 Then
            netClr = AccentRed
            netSign = "-"
            netSub = "Selling below cost"
        Else
            netClr = FaintText
            netSign = ""
            netSub = "Break-even on goods sold"
        End If

        Dim c1 = MakeKpiCard("Total Revenue", Peso & _revenue.ToString("N2"), MintPrimary, "Sales less refunds")
        Dim c2 = MakeKpiCard("Cost of Sales", Peso & _cogs.ToString("N2"), AccentOrange, "Cost of what was sold")
        Dim c3 = MakeKpiCard("Gross Profit", netSign & Peso & Math.Abs(grossProfit).ToString("N2"), netClr, netSub)
        Dim c4 = MakeKpiCard("Inventory Value", Peso & _inventoryValue.ToString("N2"), AccentBlue, "Current stock at cost")

        c1.Margin = New Padding(0, 0, 6, 0)
        c2.Margin = New Padding(6, 0, 6, 0)
        c3.Margin = New Padding(6, 0, 6, 0)
        c4.Margin = New Padding(6, 0, 0, 0)

        kpiRow.Controls.Add(c1, 0, 0)
        kpiRow.Controls.Add(c2, 1, 0)
        kpiRow.Controls.Add(c3, 2, 0)
        kpiRow.Controls.Add(c4, 3, 0)

        kpiBar.Controls.Add(kpiRow)

        ' In WinForms, Dock=Top controls stack so that the LAST added control
        ' appears at the TOP. So we add in reverse visual order:
        ' waitBar first (bottom), kpiBar second (middle), titleBar last (top).
        region.Controls.Add(waitBar)
        region.Controls.Add(kpiBar)
        region.Controls.Add(titleBar)

        ' Each row grows if its text is taller under Windows display scaling.
        ' The title row also fits the From / To fields and the Live note.
        titleBar.Height = Math.Max(Math.Max(If(shortScreen, 52, 72), lblTitle.PreferredHeight + 2 * lblTitle.Top),
                                   If(shortScreen, 8, 12) + period.Height + 4 + live.Height + 4)
        Dim kpiText As Integer = Theme.Regular(11).Height + Theme.Bold(Theme.KpiValueSize).Height +
                                 Theme.Regular(10).Height
        kpiBar.Height = Math.Max(If(shortScreen, 140, 165) - Theme.KpiSaved, kpiText + 14 + 4 + 18 + kpiBar.Padding.Vertical)
        region.Height = titleBar.Height + kpiBar.Height + waitBar.Height

        Return region
    End Function

    ' =========================================================================
    '  WAITING ON YOU
    ' =========================================================================
    Private Shared Function BuildWaitingRow() As Control
        Dim bills As Card
        If _owed <= 0D Then
            bills = LiveKit.WaitTile(Icons.Card, Tone.Warning, "No unpaid supplier bills",
                "Goods received are paid for", False, Sub() Navigate("payables"))
        Else
            bills = LiveKit.WaitTile(Icons.Card, Tone.Warning, Peso & _owed.ToString("N2") & " owed to suppliers",
                "Unpaid bills for goods received, " & _owedPos & If(_owedPos = 1, " order", " orders"),
                True, Sub() Navigate("payables"))
        End If

        Dim deleted As Card
        If _deletedN = 0 Then
            deleted = LiveKit.WaitTile(Icons.Delete, Tone.Danger, "No deleted ledger entries",
                "Nothing taken out of the books this period", False, Sub() Navigate("ledger"))
        Else
            deleted = LiveKit.WaitTile(Icons.Delete, Tone.Danger,
                _deletedN & If(_deletedN = 1, " deleted ledger entry", " deleted ledger entries"),
                "Kept out of this period's totals", True, Sub() Navigate("deleted"))
        End If

        Dim export As Card
        If _exported Then
            export = LiveKit.WaitTile(Icons.Page, Tone.Info, "Income Statement exported",
                "Saved or printed for this period", False, Sub() Navigate("reports"))
        Else
            export = LiveKit.WaitTile(Icons.Page, Tone.Info, "Income Statement not exported",
                "Save or print it for " & AccountantPeriod.Text(), True, Sub() Navigate("reports"))
        End If
        Return LiveKit.WaitRow({bills, deleted, export})
    End Function

    Private Shared Sub Navigate(target As String)
        Try
            If _container Is Nothing OrElse _container.IsDisposed Then Return
            Dim frm = TryCast(_container.FindForm(), ACCOUNTANT_STAFF)
            If frm Is Nothing Then Return
            StopLive()
            Select Case target
                Case "payables" : ScreenHost.Press(frm.payables)
                Case "ledger" : ScreenHost.Press(frm.ledger)
                Case "deleted" : frm.OpenDeletedEntries()
                Case "reports" : ScreenHost.Press(frm.reports)
            End Select
        Catch ex As Exception
            AppModal.Show("Could not open that section:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Navigation Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Function MakeKpiCard(caption As String, value As String,
                                         valueClr As Color, subLabel As String) As Panel
        Dim v As Label = Nothing
        Dim card As KpiCard = PageKit.SummaryCard(caption, valueClr, subLabel, v)
        v.Text = value
        Return card
    End Function
    ' =========================================================================
    '  BODY — 3 equal columns
    ' =========================================================================
    Private Shared Function BuildBody() As Panel
        Dim body As New Panel With {.BackColor = MintBg, .Padding = New Padding(24, 16, 24, 20)}

        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill,
            .ColumnCount = 3, .RowCount = 1,
            .BackColor = Theme.Clear,
            .CellBorderStyle = TableLayoutPanelCellBorderStyle.None
        }
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 33.33F))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 33.33F))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 33.34F))
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100))

        Dim leftCard As Panel = BuildRecentSalesCard()
        leftCard.Margin = New Padding(0, 0, 8, 0)

        Dim centerCard As Panel = BuildRecentPosCard()
        centerCard.Margin = New Padding(8, 0, 8, 0)

        Dim rightCard As Panel = BuildStatsCard()
        rightCard.Margin = New Padding(8, 0, 0, 0)

        grid.Controls.Add(leftCard, 0, 0)
        grid.Controls.Add(centerCard, 1, 0)
        grid.Controls.Add(rightCard, 2, 0)

        body.Controls.Add(grid)
        Return body
    End Function

    ' =========================================================================
    '  LEFT — RECENT SALES
    ' =========================================================================
    Private Shared Function BuildRecentSalesCard() As Panel
        ' Page colour behind the rounded card and contents inset past its border,
        ' so the corners are not square white and the side lines are not covered.
        Dim card As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = MintBg,
                                            .Padding = New Padding(PanelRenderer.ContentInset)}
        AddHandler card.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        ' Same title strip as every other card (icon chip, title, muted count).
        Dim header As Panel = CardHeader.Create("Recent Sales", Icons.History, _recentSales.Count & " shown in this period")
        card.Controls.Add(header)

        Dim colHdr As New Panel With {.Height = 34, .Dock = DockStyle.Top, .BackColor = Theme.Clear}
        Dim chNo As New Label With {.Text = "RECEIPT #", .Font = Theme.FontH3, .ForeColor = Theme.N500, .AutoSize = True, .Location = New Point(18, 9), .BackColor = Theme.Clear}
        Dim chTotal As New Label With {.Text = "NET", .Font = Theme.FontH3, .ForeColor = Theme.N500, .AutoSize = True, .BackColor = Theme.Clear, .Anchor = AnchorStyles.Top Or AnchorStyles.Right}
        colHdr.Controls.AddRange({chNo, chTotal})
        AddHandler colHdr.Resize,
            Sub()
                chTotal.Left = colHdr.Width - chTotal.Width - 18
                chTotal.Top = 9
            End Sub
        AddHandler colHdr.Paint,
            Sub(s, e)
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 16, colHdr.Height - 1, colHdr.Width - 16, colHdr.Height - 1)
                End Using
            End Sub
        card.Controls.Add(colHdr)
        colHdr.BringToFront()

        Dim rowsHost As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear,
            .AutoScroll = True, .Padding = New Padding(0, 2, 0, 8)
        }
        card.Controls.Add(rowsHost)
        rowsHost.BringToFront()

        If _recentSales.Count = 0 Then
            rowsHost.Controls.Add(BuildEmptyRow("No sales for this period."))
        Else
            Dim y As Integer = 4
            For Each sale In _recentSales
                Dim row As Panel = BuildSaleRow(sale, 58)
                row.Location = New Point(0, y)
                row.Width = rowsHost.ClientSize.Width - 4
                row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                rowsHost.Controls.Add(row)
                y += 58
            Next
            Dim onSalesResize As EventHandler = Sub(s, e) ReflowRows(rowsHost)
            AddHandler rowsHost.Resize, onSalesResize
            AddHandler rowsHost.VisibleChanged,
                Sub()
                    If rowsHost.Visible Then ReflowRows(rowsHost)
                End Sub
        End If

        Return card
    End Function

    Private Shared Function BuildSaleRow(sale As SaleRow, height As Integer) As Panel
        Dim row As New BufferedPanel With {.Height = height, .BackColor = Theme.Clear}
        AddHandler row.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                If TypeOf row.Tag Is Boolean AndAlso CBool(row.Tag) Then
                    Dim rect As New Rectangle(8, 3, row.Width - 16, row.Height - 6)
                    Using path As GraphicsPath = RoundRect(rect, Theme.RadiusMd)
                        Using b As New SolidBrush(RowHover)
                            e.Graphics.FillPath(b, path)
                        End Using
                    End Using
                End If
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 16, row.Height - 1, row.Width - 16, row.Height - 1)
                End Using
            End Sub

        Dim lblNo As New Label With {
            .Text = sale.SaleNo,
            .Font = Theme.Bold(13),
            .ForeColor = MintDark, .AutoSize = True, .BackColor = Theme.Clear
        }
        ' The payment method shares the second line: as a pill in its own
        ' column it sat under the total, which ran over it ("P3,500" clipped).
        Dim lblDate As New Label With {
            .Text = sale.SaleDate.ToString("MMM dd  h:mm tt") & "  " & ChrW(183) & "  " & sale.PayMethod,
            .Font = Theme.Regular(10.5F),
            .ForeColor = FaintText, .AutoSize = True, .BackColor = Theme.Clear,
            .UseMnemonic = False
        }

        Dim lblTotal As New Label With {
            .Text = Peso & sale.Total.ToString("N2"),
            .Font = Theme.Bold(13),
            .ForeColor = MintPrimary, .AutoSize = True,
            .BackColor = Theme.Clear,
            .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }

        row.Controls.AddRange({lblNo, lblDate, lblTotal})

        AddHandler row.Resize,
            Sub()
                Dim w As Integer = row.Width
                lblNo.Left = 14 : lblNo.Top = 10
                lblDate.Left = 14 : lblDate.Top = 32
                lblTotal.Left = w - lblTotal.Width - 16 : lblTotal.Top = (height - lblTotal.Height) \ 2
                TextFit.Clamp(lblDate, lblTotal.Left - lblDate.Left - 10)
            End Sub

        PropagateHover(row)
        Return row
    End Function

    ' =========================================================================
    '  CENTER — RECENT POs
    ' =========================================================================
    Private Shared Function BuildRecentPosCard() As Panel
        ' Page colour behind the rounded card and contents inset past its border,
        ' so the corners are not square white and the side lines are not covered.
        Dim card As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = MintBg,
                                            .Padding = New Padding(PanelRenderer.ContentInset)}
        AddHandler card.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        ' Same title strip as every other card (icon chip, title, muted count).
        Dim header As Panel = CardHeader.Create("Recent Purchase Orders", Icons.Truck, _recentPos.Count & " shown in this period")
        card.Controls.Add(header)

        Dim colHdr As New Panel With {.Height = 34, .Dock = DockStyle.Top, .BackColor = Theme.Clear}
        Dim chPo As New Label With {.Text = "PO NO. / SUPPLIER", .Font = Theme.FontH3, .ForeColor = Theme.N500, .AutoSize = True, .Location = New Point(18, 9), .BackColor = Theme.Clear}
        Dim chStat As New Label With {.Text = "STATUS", .Font = Theme.FontH3, .ForeColor = Theme.N500, .AutoSize = True, .BackColor = Theme.Clear, .Anchor = AnchorStyles.Top Or AnchorStyles.Right}
        colHdr.Controls.AddRange({chPo, chStat})
        AddHandler colHdr.Resize,
            Sub()
                chStat.Left = colHdr.Width - chStat.Width - 18
                chStat.Top = 9
            End Sub
        AddHandler colHdr.Paint,
            Sub(s, e)
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 16, colHdr.Height - 1, colHdr.Width - 16, colHdr.Height - 1)
                End Using
            End Sub
        card.Controls.Add(colHdr)
        colHdr.BringToFront()

        Dim rowsHost As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear,
            .AutoScroll = True, .Padding = New Padding(0, 2, 0, 8)
        }
        card.Controls.Add(rowsHost)
        rowsHost.BringToFront()

        If _recentPos.Count = 0 Then
            rowsHost.Controls.Add(BuildEmptyRow("No purchase orders for this period."))
        Else
            Dim y As Integer = 4
            For Each po In _recentPos
                Dim row As Panel = BuildPoRow(po, 58)
                row.Location = New Point(0, y)
                row.Width = rowsHost.ClientSize.Width - 4
                row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                rowsHost.Controls.Add(row)
                y += 58
            Next
            Dim onPosResize As EventHandler = Sub(s, e) ReflowRows(rowsHost)
            AddHandler rowsHost.Resize, onPosResize
            AddHandler rowsHost.VisibleChanged,
                Sub()
                    If rowsHost.Visible Then ReflowRows(rowsHost)
                End Sub
        End If

        Return card
    End Function

    Private Shared Function BuildPoRow(po As PoRow, height As Integer) As Panel
        Dim row As New BufferedPanel With {.Height = height, .BackColor = Theme.Clear}
        AddHandler row.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                If TypeOf row.Tag Is Boolean AndAlso CBool(row.Tag) Then
                    Dim rect As New Rectangle(8, 3, row.Width - 16, row.Height - 6)
                    Using path As GraphicsPath = RoundRect(rect, Theme.RadiusMd)
                        Using b As New SolidBrush(RowHover)
                            e.Graphics.FillPath(b, path)
                        End Using
                    End Using
                End If
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 16, row.Height - 1, row.Width - 16, row.Height - 1)
                End Using
            End Sub

        Dim lblPo As New Label With {
            .Text = po.PoNo,
            .Font = Theme.Bold(13),
            .ForeColor = MintDark, .AutoSize = True, .BackColor = Theme.Clear
        }
        ' The card is about a quarter of the screen wide: a separate Supplier
        ' column got ~50px ("Nippo...") and the "Partially Received" pill ran
        ' over it. The supplier now shares the second line with the date.
        Dim lblDate As New Label With {
            .Text = po.Supplier & "  " & ChrW(183) & "  " & po.OrderDate.ToString("MMM dd"),
            .Font = Theme.Regular(9.5F),
            .ForeColor = FaintText, .AutoSize = True, .BackColor = Theme.Clear,
            .UseMnemonic = False
        }

        Dim badgeInfo = GetPoBadge(po.Status)
        Dim badge As New Label With {
            .Text = If(po.Status = "Partially Received", "Partial", po.Status),
            .Font = Theme.Bold(10.0F),
            .ForeColor = badgeInfo.fore,
            .BackColor = badgeInfo.back,
            .AutoSize = True,
            .Padding = New Padding(8, 3, 8, 3),
            .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }
        RoundLabel(badge, Theme.RadiusMd)

        row.Controls.AddRange({lblPo, lblDate, badge})
        If badge.Text <> po.Status Then
            Dim tip As New ToolTip()
            tip.SetToolTip(badge, po.Status)
            AddHandler row.Disposed, Sub() tip.Dispose()
        End If

        AddHandler row.Resize,
            Sub()
                Dim w As Integer = row.Width
                badge.Left = w - badge.Width - 14 : badge.Top = (height - badge.Height) \ 2
                lblPo.Left = 14 : lblPo.Top = 8
                lblDate.Left = 14 : lblDate.Top = 33
                TextFit.Clamp(lblDate, badge.Left - lblDate.Left - 12)
            End Sub

        PropagateHover(row)
        Return row
    End Function

    Private Shared Function GetPoBadge(status As String) As (fore As Color, back As Color)
        Select Case status
            Case "Draft" : Return (Theme.N600, Theme.N100)
            Case "Ordered" : Return (AccentOrange, Theme.WarningBg)
            Case "Partially Received" : Return (AccentBlue, Theme.InfoBg)
            Case "Received" : Return (MintDeep, Theme.Brand100)
            Case "Cancelled" : Return (AccentRed, Theme.DangerBg)
            Case Else : Return (SubText, Theme.N100)
        End Select
    End Function

    ' =========================================================================
    '  RIGHT — PERIOD SUMMARY
    '
    '  Only what the KPI cards above do NOT already show (owner: the card was
    '  too crowded). Revenue, Cost of sales and Inventory value are on the KPI
    '  row, so here: activity (transactions, top payment method), profit
    '  (pay-outs, net profit, VAT) and stock purchases. Values are plain ink;
    '  only Net profit carries a colour, because only it has a good/bad sign.
    '
    '  Everything is placed from measured heights and re-fitted on resize:
    '  normal spacing when there is room, tighter spacing next, and the card
    '  scrolls only if even that does not fit (laptop at 125-150% scaling).
    ' =========================================================================
    Private Shared Function BuildStatsCard() As Panel
        Dim card As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = MintBg,
                                            .Padding = New Padding(PanelRenderer.ContentInset)}
        AddHandler card.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        Dim header As Panel = CardHeader.Create("Period Summary", Icons.Chart, AccountantPeriod.Text())
        Dim content As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .AutoScroll = True}
        card.Controls.Add(content)
        card.Controls.Add(header)
        content.BringToFront()

        ' Net Profit = revenue - cost of what was SOLD, the Income Statement's
        ' figure. Goods received are booked to Inventory (Ledger: Dr Inventory /
        ' Cr Accounts Payable) and only become cost when sold, so subtracting
        ' every delivery here showed restocking as a loss and disagreed with
        ' the Gross Profit card above and with Reports > Income Statement.
        ' Less the drawer pay-outs (operating expenses), plus old pay-ins.
        Dim netProfit As Decimal = _revenue - _cogs - _payOuts + _payIns
        Dim netClr As Color = If(netProfit > 0, Theme.SuccessText, If(netProfit < 0, Theme.DangerText, Theme.N900))
        Dim netSign As String = If(netProfit > 0, "+", If(netProfit < 0, "-", ""))

        Dim capFont As Font = Theme.FontH3          ' section caption
        Dim rowFont As Font = Theme.FontBody
        Dim valFont As Font = Theme.FontBodyStrong
        Dim statFont As Font = Theme.FontH1         ' the two activity figures

        Dim MakeLbl As Func(Of String, Font, Color, Label) =
            Function(text, fnt, clr) New Label With {
                .Text = text, .Font = fnt, .ForeColor = clr,
                .AutoSize = True, .BackColor = Theme.Clear, .UseMnemonic = False}

        ' Activity: two figures side by side.
        Dim lblCapTxn = MakeLbl("Transactions", Theme.FontSmall, Theme.N500)
        Dim lblTxn = MakeLbl(_txnCount.ToString("N0"), statFont, Theme.N900)
        Dim lblCapMethod = MakeLbl("Top payment method", Theme.FontSmall, Theme.N500)
        Dim lblMethod = MakeLbl(If(String.IsNullOrWhiteSpace(_topMethod) OrElse _topMethod = "N/A", "—", _topMethod),
                                statFont, Theme.N900)

        ' Profit.
        Dim lblCapProfit = MakeLbl("PROFIT", capFont, Theme.N500)
        Dim lblPayLbl = MakeLbl("Cash pay-outs", rowFont, Theme.N600)
        Dim lblPayVal = MakeLbl(If(_payOuts > 0D, "-", "") & Peso & _payOuts.ToString("N2"), valFont, Theme.N900)
        Dim lblVatLbl = MakeLbl("VAT collected", rowFont, Theme.N600)
        Dim lblVatVal = MakeLbl(Peso & _vatCollected.ToString("N2"), valFont, Theme.N900)
        Dim lblNetLbl = MakeLbl("Net profit", Theme.FontBodyStrong, Theme.N900)
        Dim lblNetVal = MakeLbl(netSign & Peso & Math.Abs(netProfit).ToString("N2"), Theme.FontLargeBold, netClr)

        ' Stock bought from suppliers: received in the period (added to
        ' Inventory) and still on order. Money spent on stock, not profit or
        ' loss; committed-but-undelivered is kept apart so it is never read
        ' as spent.
        Dim lblCapStock = MakeLbl("STOCK PURCHASES", capFont, Theme.N500)
        Dim lblRecvLbl = MakeLbl("Received", rowFont, Theme.N600)
        Dim lblRecvVal = MakeLbl(Peso & _expenses.ToString("N2"), valFont, Theme.N900)
        Dim lblOpenLbl = MakeLbl("On order", rowFont, Theme.N600)
        Dim lblOpenVal = MakeLbl(Peso & _openCommitted.ToString("N2"), valFont, Theme.N900)
        Dim lblStockNote = MakeLbl("Goes to Inventory; a cost only once sold.", Theme.FontSmall, Theme.N400)

        Dim tips As New ToolTip()
        tips.SetToolTip(lblRecvLbl, "Goods suppliers delivered in the period (accepted units x PO unit cost). Booked to Inventory, not to profit.")
        tips.SetToolTip(lblOpenLbl, "What Ordered and Partially Received purchase orders will still cost when the rest arrives.")
        tips.SetToolTip(lblNetLbl, "Revenue less cost of sales and cash pay-outs - the same figure as Reports > Income Statement.")
        tips.SetToolTip(lblVatLbl, "Output VAT on the period's sales less the VAT given back in refunds - the Ledger's Output Tax.")
        tips.SetToolTip(lblPayLbl, "Cash taken out of the drawer for store expenses (Cash Drawer > Pay Out).")
        AddHandler card.Disposed, Sub() tips.Dispose()

        content.Controls.AddRange({lblCapTxn, lblTxn, lblCapMethod, lblMethod,
                                   lblCapProfit, lblPayLbl, lblPayVal, lblVatLbl, lblVatVal, lblNetLbl, lblNetVal,
                                   lblCapStock, lblRecvLbl, lblRecvVal, lblOpenLbl, lblOpenVal, lblStockNote})

        Dim dividers As New List(Of Integer)     ' y of each section divider, unscrolled
        Dim netBand As Integer() = {0, 0}         ' top / height of the Net profit band
        Dim padX As Integer = Theme.S4

        ' Places everything top to bottom and returns the height used.
        Dim Place As Func(Of Integer, Integer) =
            Function(gap)
                dividers.Clear()
                Dim oy As Integer = content.AutoScrollPosition.Y
                Dim w As Integer = content.ClientSize.Width
                Dim right As Integer = w - padX
                Dim y As Integer = gap

                Dim PutLeft As Action(Of Label, Integer, Integer) =
                    Sub(l, x, top) l.Location = New Point(x, top + oy)
                ' Label + value on one line, value right-aligned, centred on the taller.
                Dim PutRow As Func(Of Label, Label, Integer, Integer) =
                    Function(l, v, top)
                        Dim h As Integer = Math.Max(l.Height, v.Height)
                        PutLeft(l, padX, top + (h - l.Height) \ 2)
                        v.Location = New Point(Math.Max(l.Right + 8, right - v.Width), top + (h - v.Height) \ 2 + oy)
                        Return top + h
                    End Function

                ' Activity
                Dim x2 As Integer = w \ 2 + 4
                PutLeft(lblCapTxn, padX, y) : PutLeft(lblCapMethod, x2, y)
                y += lblCapTxn.Height + 2
                PutLeft(lblTxn, padX - 1, y) : PutLeft(lblMethod, x2 - 1, y)
                y += Math.Max(lblTxn.Height, lblMethod.Height) + gap
                dividers.Add(y) : y += gap

                ' Profit
                PutLeft(lblCapProfit, padX, y) : y += lblCapProfit.Height + gap \ 2
                y = PutRow(lblPayLbl, lblPayVal, y) + gap \ 2
                y = PutRow(lblVatLbl, lblVatVal, y) + gap \ 2 + 2
                netBand(0) = y
                y += 6
                y = PutRow(lblNetLbl, lblNetVal, y) + 6
                netBand(1) = y - netBand(0)
                y += gap
                dividers.Add(y) : y += gap

                ' Stock purchases
                PutLeft(lblCapStock, padX, y) : y += lblCapStock.Height + gap \ 2
                y = PutRow(lblRecvLbl, lblRecvVal, y) + gap \ 2
                y = PutRow(lblOpenLbl, lblOpenVal, y) + 4
                PutLeft(lblStockNote, padX, y) : y += lblStockNote.Height + gap
                Return y
            End Function

        Dim fitting As Boolean = False
        Dim Fit As Action =
            Sub()
                If fitting OrElse content.ClientSize.Width <= 0 Then Return
                fitting = True
                content.SuspendLayout()
                Dim avail As Integer = content.ClientSize.Height
                Dim used As Integer = 0
                Dim fits As Boolean = False
                For Each gap In {16, 12, 10, 8, 6}
                    used = Place(gap)
                    If used <= avail Then fits = True : Exit For
                Next
                ' Last resort: tightest spacing, and let the card scroll.
                content.AutoScrollMinSize = If(fits, Size.Empty, New Size(0, used))
                If Not fits Then Place(6)
                content.ResumeLayout()
                content.Invalidate()
                fitting = False
            End Sub
        AddHandler content.Resize, Sub() Fit()
        AddHandler content.Scroll, Sub() content.Invalidate()

        AddHandler content.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                g.TranslateTransform(0, content.AutoScrollPosition.Y)
                Dim w As Integer = content.ClientSize.Width
                g.SmoothingMode = SmoothingMode.AntiAlias
                ' A soft band behind Net profit: the one figure to read first.
                Using br As New SolidBrush(Theme.N25)
                    g.FillRoundedRectangle(br, New Rectangle(padX - 8, netBand(0), w - (padX - 8) * 2, netBand(1)), Theme.RadiusMd)
                End Using
                Using pen As New Pen(Theme.N150, 1)
                    For Each dy In dividers
                        g.DrawLine(pen, padX, dy, w - padX, dy)
                    Next
                End Using
            End Sub

        Return card
    End Function

    ' =========================================================================
    '  SHARED HELPERS
    ' =========================================================================
    Private Shared Function BuildEmptyRow(message As String) As Panel
        Return PageKit.EmptyHost(message, Icons.Chart)
    End Function
    Private Shared Sub ReflowRows(host As Panel)
        If host Is Nothing Then Return
        Dim w As Integer = host.ClientSize.Width - 4
        For Each c As Control In host.Controls
            c.Width = w
        Next
    End Sub

    Private Shared Function RoundRect(rect As Rectangle, radius As Integer) As GraphicsPath
        Dim path As New GraphicsPath()
        Dim r As Integer = radius
        path.AddArc(rect.X, rect.Y, r, r, 180, 90)
        path.AddArc(rect.Right - r, rect.Y, r, r, 270, 90)
        path.AddArc(rect.Right - r, rect.Bottom - r, r, r, 0, 90)
        path.AddArc(rect.X, rect.Bottom - r, r, r, 90, 90)
        path.CloseFigure()
        Return path
    End Function

    Private Shared Sub RoundLabel(lbl As Label, radius As Integer)
        AddHandler lbl.Resize,
            Sub()
                Dim path As New GraphicsPath()
                Dim r As Integer = radius
                path.AddArc(0, 0, r, r, 180, 90)
                path.AddArc(lbl.Width - r, 0, r, r, 270, 90)
                path.AddArc(lbl.Width - r, lbl.Height - r, r, r, 0, 90)
                path.AddArc(0, lbl.Height - r, r, r, 90, 90)
                path.CloseFigure()
                lbl.Region = New Region(path)
            End Sub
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