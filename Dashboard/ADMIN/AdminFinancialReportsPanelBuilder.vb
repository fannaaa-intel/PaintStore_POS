Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  AdminFinancialReportsPanelBuilder  —  Admin ▸ Financial Reports (READ-ONLY)
'
'  A consolidated, high-level financial summary over a selectable date range.
'  The Accountant role keeps the detailed working panels (income statement,
'  ledger, payables); this screen is the roll-up, not a second ledger.
'
'  EXPORT reuses Modules/ReportPrinter.vb: build a ReportPrinter.ReportDoc,
'  then Preview() opens the formal preview window. The PDF button previews
'  and then saves a PDF (ReportExport); the Print button previews and prints.
'
'  LAYOUT:
'    TopRegion (Dock = Top, 128px):
'      ├─ TitleBar  (72px) : title + "Read-only" pill + PDF + Print
'      └─ FilterBar (56px) : From / To date range
'    Host (Dock = Fill, AutoScroll):
'      ├─ Summary cards (6, in two rows of three)
'      ├─ Sales by Payment Method
'      ├─ Sales by Day
'      └─ Purchasing Outflow
'
'  "To" is applied as an exclusive upper bound (AddDays(1)) so same-day rows
'  are never dropped — same convention as the other ADMIN panels.
'
'  Dec 2026: Total VAT is after refunds (the refunded share of each sale's
'  VAT comes off, the Ledger's split) and Transactions counts the sales that
'  kept money, like the Sales Overview. A "Waiting on you" strip sits under
'  the figures (refunds -> Sales Overview filtered, drawers short / over,
'  this period's summary not saved or printed yet -> the PDF preview) and a
'  30 s live check redraws the page when the figures changed.
' =============================================================================
Public Class AdminFinancialReportsPanelBuilder

    ' ── PALETTE ───────────────────────────────────────────────────────────────
    Private Shared ReadOnly MintDark As Color = Theme.Dark
    Private Shared ReadOnly MintPrimary As Color = Theme.Primary
    Private Shared ReadOnly MintDeep As Color = Theme.Deep
    Private Shared ReadOnly MintBg As Color = Theme.PageBg
    Private Shared ReadOnly CardBg As Color = Theme.White
    Private Shared ReadOnly SubText As Color = Theme.SubText
    Private Shared ReadOnly FaintText As Color = Theme.FaintText
    Private Shared ReadOnly RowDivider As Color = Theme.RowDivider
    Private Shared ReadOnly AccentRed As Color = Theme.Danger
    Private Shared ReadOnly AccentAmber As Color = Theme.Warning
    Private Shared ReadOnly Peso As String = ChrW(8369)

    ' ── DATA MODEL ────────────────────────────────────────────────────────────
    Private Class MethodRow
        Public Method As String
        Public Count As Integer
        Public Total As Decimal
    End Class

    Private Class DayRow
        Public Day As DateTime
        Public Count As Integer
        Public Total As Decimal
    End Class

    ' ── STATE ─────────────────────────────────────────────────────────────────
    Private Const SIDE_PAD As Integer = 24
    Private Const BREAK_ROW_H As Integer = 46
    Private Const EMPTY_NOTE_H As Integer = 60
    Private Const CARD_HDR_H As Integer = 56
    Private Const PAD_BOTTOM As Integer = 14
    Private Const DAY_CARD_MAX As Integer = 420

    Private Shared _container As Panel
    Private Shared _fromDate As DateTime
    Private Shared _toDate As DateTime

    Private Shared _gross, _vat, _discounts, _refunds As Decimal
    Private Shared _txCount As Integer
    Private Shared _poCount As Integer          ' deliveries received in the period
    Private Shared _openCommitted As Decimal    ' Open POs: committed, not yet received
    Private Shared _poCost As Decimal
    Private Shared _methods As New List(Of MethodRow)

    ' ── Waiting on you / live (Dec 2026) ─────────────────────────────────────
    Private Shared _refundN As Integer
    Private Shared _diffN As Integer
    Private Shared _diffWorst As Decimal
    Private Shared _diffUserId As Integer
    Private Shared _diffName As String = ""
    Private Shared _diffDay As Date
    Private Shared _exported As Boolean
    Private Shared _signature As String = ""
    Private Shared _liveTimer As Timer
    Private Const LIVE_MS As Integer = 30000
    Private Shared _days As New List(Of DayRow)

    Private Shared ReadOnly Property NetSales As Decimal
        Get
            Return _gross - _refunds
        End Get
    End Property

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadFinancialReports(container As Panel)
        _container = container
        ' Default range: this calendar month to date.
        Dim today As DateTime = DateTime.Today
        _fromDate = New DateTime(today.Year, today.Month, 1)
        _toDate = today
        LoadAll()
        Render()
    End Sub

    ' Range change re-queries and re-renders. Unlike the paged panels there are
    ' no filter controls to lose focus from mid-edit — the date pickers are
    ' rebuilt with the current values.
    Private Shared Sub ReloadForRange()
        LoadAll()
        Render()
    End Sub

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Sub AddRangeParams(cmd As MySqlCommand)
        cmd.Parameters.AddWithValue("@fromD", _fromDate.Date)
        ' Exclusive upper bound so same-day rows are included.
        cmd.Parameters.AddWithValue("@toD", _toDate.Date.AddDays(1))
    End Sub

    Private Shared Sub LoadAll()
        _gross = 0D : _vat = 0D : _discounts = 0D : _refunds = 0D
        _txCount = 0 : _poCount = 0 : _poCost = 0D : _openCommitted = 0D
        _refundN = 0 : _signature = ""
        _methods.Clear()
        _days.Clear()

        Try
            Using conn = Db.GetConnection()
                conn.Open()

                ' ── Sales totals ──────────────────────────────────────────────
                ' 'Refunded' sales stay in GROSS because refunds are deducted on
                ' their own line (NetSales); dropping them too counted the same
                ' refund twice.
                ' Transactions = sales that kept money (not fully refunded),
                ' the Sales Overview's count. VAT starts as every sale's VAT;
                ' the VAT inside the period's refunds comes off below.
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(status IN ('Completed','Partially Refunded')),0) AS n, " &
                    "COALESCE(SUM(total),0) AS gross, " &
                    "COALESCE(SUM(CASE WHEN vat_amount <= 0 THEN ROUND(total*12/112,2) ELSE vat_amount END),0) AS vat, " &
                    "COALESCE(SUM(discount_amount),0) AS disc " &
                    "FROM sales " &
                    "WHERE status IN ('Completed','Partially Refunded','Refunded') " &
                    "AND sale_datetime >= @fromD AND sale_datetime < @toD", conn)
                    AddRangeParams(cmd)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            _txCount = SafeInt(rdr("n"))
                            _gross = SafeDec(rdr("gross"))
                            _vat = SafeDec(rdr("vat"))
                            _discounts = SafeDec(rdr("disc"))
                        End If
                    End Using
                End Using

                ' ── Refunds ───────────────────────────────────────────────────
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(total_refund),0) AS refunds FROM returns " &
                    "WHERE return_datetime >= @fromD AND return_datetime < @toD", conn)
                    AddRangeParams(cmd)
                    _refunds = SafeDec(cmd.ExecuteScalar())
                End Using
                ' Output VAT given back with those refunds (AccountantLedger-
                ' PanelBuilder.ReturnVat, the split the Ledger posts).
                Dim returnTax = AccountantLedgerPanelBuilder.ReturnVat(conn)
                Using cmd As New MySqlCommand(
                    "SELECT return_id FROM returns WHERE return_datetime >= @fromD AND return_datetime < @toD", conn)
                    AddRangeParams(cmd)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim tax As Decimal = 0D
                            returnTax.TryGetValue(Convert.ToInt32(rdr("return_id")), tax)
                            _vat -= tax
                            _refundN += 1
                        End While
                    End Using
                End Using

                ' ── Sales by payment method ───────────────────────────────────
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(pm.name,'Unspecified') AS mname, " &
                    "COUNT(*) AS n, COALESCE(SUM(s.total),0) AS t " &
                    "FROM sales s " &
                    "LEFT JOIN payment_methods pm ON pm.method_id = s.method_id " &
                    "WHERE s.status IN ('Completed','Partially Refunded','Refunded') " &
                    "AND s.sale_datetime >= @fromD AND s.sale_datetime < @toD " &
                    "GROUP BY COALESCE(pm.name,'Unspecified') " &
                    "ORDER BY t DESC", conn)
                    AddRangeParams(cmd)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _methods.Add(New MethodRow With {
                                .Method = SafeStr(rdr("mname")),
                                .Count = SafeInt(rdr("n")),
                                .Total = SafeDec(rdr("t"))
                            })
                        End While
                    End Using
                End Using

                ' ── Sales by day ──────────────────────────────────────────────
                Using cmd As New MySqlCommand(
                    "SELECT DATE(sale_datetime) AS d, COUNT(*) AS n, " &
                    "COALESCE(SUM(total),0) AS t " &
                    "FROM sales " &
                    "WHERE status IN ('Completed','Partially Refunded','Refunded') " &
                    "AND sale_datetime >= @fromD AND sale_datetime < @toD " &
                    "GROUP BY DATE(sale_datetime) ORDER BY d DESC", conn)
                    AddRangeParams(cmd)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _days.Add(New DayRow With {
                                .Day = SafeDate(rdr("d")),
                                .Count = SafeInt(rdr("n")),
                                .Total = SafeDec(rdr("t"))
                            })
                        End While
                    End Using
                End Using

                ' ── Purchases received (the expense rule, PurchaseCost.vb) ─────
                ' A purchase costs the store when Inventory receives the goods:
                ' accepted units x PO unit cost, dated when received.
                Dim receipts = PurchaseCost.Receipts(conn, _fromDate, _toDate)
                _poCount = receipts.Count
                _poCost = receipts.Sum(Function(r) r.Value)
                _openCommitted = PurchaseCost.OpenCommitted(conn)

                LoadWaiting(conn)
                _signature = LoadSignature(conn)
            End Using
        Catch ex As Exception
            AppModal.Show("Could not build the financial report: " & ErrorLog.ForUser(ex),
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' Drawers counted short or over at shift close, and whether this period's
    ' summary has been saved or printed (both log REPORT_EXPORT).
    Private Shared Sub LoadWaiting(conn As MySqlConnection)
        _diffN = 0 : _diffWorst = 0D : _diffUserId = 0 : _diffName = "" : _exported = False
        Using cmd As New MySqlCommand(
            "SELECT sh.user_id, COALESCE(u.full_name,'') AS fname, sh.variance, sh.ended_at, COUNT(*) OVER () AS n " &
            "FROM shifts sh LEFT JOIN users u ON u.user_id = sh.user_id " &
            "WHERE sh.ended_at >= @fromD AND sh.ended_at < @toD " &
            "AND sh.variance IS NOT NULL AND ABS(sh.variance) >= 0.01 " &
            "ORDER BY ABS(sh.variance) DESC, sh.ended_at DESC LIMIT 1", conn)
            AddRangeParams(cmd)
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
        Using cmd As New MySqlCommand(
            "SELECT COUNT(*) FROM activity_logs WHERE action = 'REPORT_EXPORT' AND details LIKE @d", conn)
            cmd.Parameters.AddWithValue("@d", "Financial Summary (%) - " & RangeLabel())
            _exported = SafeInt(cmd.ExecuteScalar()) > 0
        End Using
    End Sub

    Private Shared Function LoadSignature(conn As MySqlConnection) As String
        Using cmd As New MySqlCommand(
            "SELECT CONCAT_WS('|', (SELECT COUNT(*) FROM sales), (SELECT COALESCE(MAX(sale_id),0) FROM sales), " &
            "(SELECT COUNT(*) FROM sales WHERE status IN ('Completed','Partially Refunded','Refunded')), " &
            "(SELECT COUNT(*) FROM returns), (SELECT COALESCE(MAX(return_id),0) FROM returns), " &
            "(SELECT COALESCE(MAX(movement_id),0) FROM stock_movements WHERE reference_type = 'receive'), " &
            "(SELECT COUNT(*) FROM purchase_orders), (SELECT COUNT(*) FROM purchase_orders WHERE status IN ('Ordered','Partially Received')), " &
            "(SELECT COUNT(*) FROM shifts WHERE ended_at IS NOT NULL), " &
            "(SELECT COUNT(*) FROM activity_logs WHERE action = 'REPORT_EXPORT'))", conn)
            Return LiveKit.SigText(cmd.ExecuteScalar())
        End Using
    End Function

    Private Shared Function LoadSignature() As String
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Return LoadSignature(conn)
            End Using
        Catch ex As Exception
            ErrorLog.Write("AdminFinancialReports LoadSignature", ex)
            Return ""
        End Try
    End Function

    ' Every 30 s: redraw when the figures changed, keeping the scroll place.
    Private Shared Sub StartLive(root As Panel)
        StopLive()
        If _signature = "" Then Return
        Dim container As Panel = _container
        Dim seen As String = _signature
        Dim t As New Timer With {.Interval = LIVE_MS}
        _liveTimer = t
        AddHandler t.Tick,
            Sub()
                If root.IsDisposed OrElse container.IsDisposed OrElse Not container.Contains(root) Then
                    t.Stop()
                    Return
                End If
                If LiveKit.WindowIdle(container) Then Return
                Dim now As String = LoadSignature()
                If now = "" OrElse now = seen Then Return
                t.Stop()
                Dim y As Integer = -root.AutoScrollPosition.Y
                LoadAll()
                Render()
                Dim fresh = TryCast(If(container.Controls.Count > 0, container.Controls(0), Nothing), Panel)
                If fresh IsNot Nothing AndAlso y > 0 Then fresh.AutoScrollPosition = New Point(0, y)
                Toast.Info(container, "The figures changed - report updated.")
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

    ' =========================================================================
    '  WAITING ON YOU
    ' =========================================================================
    Private Shared Function BuildWaitingRow() As Panel
        Dim refunds As Card
        If _refundN = 0 Then
            refunds = LiveKit.WaitTile(Icons.Returns, Tone.Warning, "No refunds",
                "Nothing returned in this period", False, Sub() OpenSales(False, 0))
        Else
            refunds = LiveKit.WaitTile(Icons.Returns, Tone.Warning,
                _refundN & If(_refundN = 1, " refund", " refunds") & "  " & ChrW(183) & "  " & Money(_refunds),
                "Click to see the refunded sales", True, Sub() OpenSales(True, 0))
        End If

        Dim drawer As Card
        If _diffN = 0 Then
            drawer = LiveKit.WaitTile(Icons.Calculator, Tone.Info, "Drawers balanced",
                "No shift closed short or over", False, Sub() OpenSales(False, 0))
        Else
            drawer = LiveKit.WaitTile(Icons.Calculator, Tone.Info,
                _diffN & If(_diffN = 1, " drawer", " drawers") & " short or over",
                "Largest: " & _diffName.Split(" "c)(0) & " " & If(_diffWorst < 0, "short ", "over ") &
                Money(Math.Abs(_diffWorst)) & " on " & _diffDay.ToString("MMM d"), True,
                Sub() OpenSales(False, _diffUserId, _diffDay))
        End If

        Dim export As Card
        If _exported Then
            export = LiveKit.WaitTile(Icons.Page, Tone.Brand, "Summary saved for this period",
                "Saved or printed - click to do it again", False,
                Sub() ExportReport(ReportPrinter.PreviewAction.SavePdf))
        Else
            export = LiveKit.WaitTile(Icons.Page, Tone.Brand, "Summary not saved yet",
                "Click to save this period as a PDF", True,
                Sub() ExportReport(ReportPrinter.PreviewAction.SavePdf))
        End If

        Dim wrap As New Panel With {
            .Dock = DockStyle.Top, .Height = LiveKit.TileH + Card.Inset * 2, .BackColor = MintBg,
            .Padding = New Padding(0)}
        wrap.Controls.Add(LiveKit.WaitRow({refunds, drawer, export}))
        Return wrap
    End Function

    ' The Sales Overview, filtered to the same dates (and refunds / one cashier's day).
    Private Shared Sub OpenSales(anyRefund As Boolean, cashierId As Integer, Optional day As Date = Nothing)
        Dim frm = TryCast(_container?.FindForm(), ADMIN_STAFF)
        If frm Is Nothing Then Return
        StopLive()
        If cashierId > 0 Then
            frm.OpenSalesOverview(day, day, False, cashierId)
        Else
            frm.OpenSalesOverview(_fromDate, _toDate, anyRefund, 0)
        End If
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

    Private Shared Function SafeDate(o As Object) As DateTime
        If o Is Nothing OrElse IsDBNull(o) Then Return DateTime.MinValue
        Return Convert.ToDateTime(o)
    End Function

    Private Shared Function Money(v As Decimal) As String
        Return Peso & v.ToString("N2")
    End Function

    Private Shared Function RangeLabel() As String
        Return _fromDate.ToString("MMM d, yyyy") & "  to  " & _toDate.ToString("MMM d, yyyy")
    End Function

    ' =========================================================================
    '  RENDER
    ' =========================================================================
    Private Shared Sub Render()
        _container.SuspendLayout()
        ' Dispose the old page (a date change or a live redraw comes from it).
        ScreenHost.Clear(_container)
        _container.BackColor = MintBg

        Dim host As New Panel With {
            .Dock = DockStyle.Fill,
            .BackColor = MintBg,
            .AutoScroll = True,
            .Padding = New Padding(SIDE_PAD, 12, SIDE_PAD, SIDE_PAD)
        }

        ' Docked Top children stack in REVERSE add order — trailing spacer first.
        host.Controls.Add(Spacer())
        host.Controls.Add(BuildOutflowCard())
        host.Controls.Add(Spacer())
        host.Controls.Add(BuildByDayCard())
        host.Controls.Add(Spacer())
        host.Controls.Add(BuildByMethodCard())
        host.Controls.Add(Spacer())
        host.Controls.Add(BuildWaitingRow())
        host.Controls.Add(BuildSummaryCards())

        Dim topRegion As Panel = BuildTopRegion()
        topRegion.Dock = DockStyle.Top

        _container.Controls.Add(host)
        _container.Controls.Add(topRegion)
        _container.ResumeLayout()
        StartLive(host)
    End Sub

    Private Shared Function Spacer() As Panel
        Return New Panel With {.Dock = DockStyle.Top, .Height = 16, .BackColor = MintBg}
    End Function

    ' =========================================================================
    '  TOP REGION
    ' =========================================================================
    Private Shared Function BuildTopRegion() As Panel
        Dim region As New Panel With {.BackColor = MintBg, .AutoSize = False, .Height = 128}

        Dim titleBar As New Panel With {
            .Height = 72, .Dock = DockStyle.Top, .BackColor = Theme.Clear
        }
        titleBar.Controls.Add(New Label With {
            .Text = "Financial Reports",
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

        ' PDF and Print, each opening a preview first (same as every report screen).
        Dim btnPrint As Button = MakePillButton("Print", 100, MintDark, Theme.White, True)
        Dim btnPdf As Button = MakePillButton("PDF", 100, MintPrimary, Theme.White, True)
        AddHandler btnPrint.Click, Sub() ExportReport(ReportPrinter.PreviewAction.Print)
        AddHandler btnPdf.Click, Sub() ExportReport(ReportPrinter.PreviewAction.SavePdf)

        AddHandler titleBar.Resize,
            Sub()
                btnPrint.Left = titleBar.Width - btnPrint.Width - SIDE_PAD
                btnPrint.Top = (titleBar.Height - btnPrint.Height) \ 2
                btnPdf.Left = btnPrint.Left - btnPdf.Width - 8
                btnPdf.Top = btnPrint.Top
                pill.Left = btnPdf.Left - pill.Width - 10
                pill.Top = (titleBar.Height - pill.Height) \ 2
            End Sub

        titleBar.Controls.Add(pill)
        titleBar.Controls.Add(btnPdf)
        titleBar.Controls.Add(btnPrint)

        ' ── Date range ───────────────────────────────────────────────────────
        Dim filterBar As New Panel With {
            .Height = 56, .Dock = DockStyle.Top, .BackColor = Theme.Clear
        }

        Dim lblFrom As New Label With {
            .Text = "From", .Font = Theme.Regular(9.5F), .ForeColor = SubText,
            .AutoSize = True, .Location = New Point(SIDE_PAD, 19), .BackColor = Theme.Clear
        }
        ' Declared first so each picker can nudge the other when the range
        ' inverts; assigned immediately below. The old handlers moved the
        ' backing date but left the other picker showing the stale value.
        Dim boxFrom As Panel = Nothing, boxTo As Panel = Nothing
        Dim setFrom As Action(Of Date) = Nothing, setTo As Action(Of Date) = Nothing

        boxFrom = FilterFields.MakeDateField(132, _fromDate,
            Sub(d As Date)
                _fromDate = d
                If _fromDate > _toDate Then
                    _toDate = _fromDate
                    setTo(_toDate)
                End If
                ReloadForRange()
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
                ReloadForRange()
            End Sub, setTo)
        boxTo.Location = New Point(boxFrom.Right + 44, 11)

        Dim lblRange As New Label With {
            .Text = "Reporting period: " & RangeLabel(),
            .Font = Theme.GetFont("Segoe UI", 9.5F, FontStyle.Italic),
            .ForeColor = FaintText,
            .AutoSize = True,
            .Location = New Point(boxTo.Right + 24, 20),
            .BackColor = Theme.Clear
        }

        ' "Live - updated" at the right end of the date row.
        Dim live = LiveKit.LiveNote(DateTime.Now)
        AddHandler filterBar.Resize,
            Sub()
                live.Location = New Point(Math.Max(lblRange.Right + 16, filterBar.Width - SIDE_PAD - live.Width),
                                          boxTo.Top + (boxTo.Height - live.Height) \ 2)
            End Sub

        filterBar.Controls.AddRange({lblFrom, boxFrom, lblTo, boxTo, lblRange, live})

        region.Controls.Add(filterBar)
        region.Controls.Add(titleBar)
        Return region
    End Function

    ' =========================================================================
    '  SUMMARY CARDS  —  six figures in two rows of three
    ' =========================================================================
    ' Two rows of KpiCards, each row the height of one PageKit KPI strip.

    Private Shared Function BuildSummaryCards() As Panel
        Dim wrap As New Panel With {
            .Dock = DockStyle.Top,
            .Height = (PageKit.KpiStripH - Theme.S2) * 2 + Theme.S2,
            .BackColor = MintBg
        }

        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill,
            .ColumnCount = 3,
            .RowCount = 2,
            .BackColor = Theme.Clear,
            .CellBorderStyle = TableLayoutPanelCellBorderStyle.None
        }
        For i As Integer = 0 To 2
            grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 33.33F))
        Next
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 50))
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 50))

        grid.Controls.Add(SummaryCard("Gross Sales", Money(_gross), MintPrimary,
                               "all sales in range, before refunds"), 0, 0)
        grid.Controls.Add(SummaryCard("Refunds", Money(_refunds), AccentRed,
                               "returns processed in range"), 1, 0)
        grid.Controls.Add(SummaryCard("Net Sales", Money(NetSales), MintDark,
                               "gross less refunds"), 2, 0)
        grid.Controls.Add(SummaryCard("Total VAT", Money(_vat), MintDeep,
                               "in net sales, after refunds"), 0, 1)
        grid.Controls.Add(SummaryCard("Total Discounts", Money(_discounts), AccentAmber,
                               "given away in range"), 1, 1)
        grid.Controls.Add(SummaryCard("Transactions", _txCount.ToString("N0"), MintDeep,
                               "sales that kept money"), 2, 1)

        wrap.Controls.Add(grid)
        Return wrap
    End Function

    ' A KpiCard (icon chip, count-up figure) via PageKit, like the other
    ' Admin summary tiles.
    Private Shared Function SummaryCard(caption As String, value As String,
                                 valueClr As Color, subLabel As String) As Panel
        Dim valueLabel As Label = Nothing
        Dim card As KpiCard = PageKit.SummaryCard(caption, valueClr, subLabel, valueLabel)
        valueLabel.Text = value
        Return card
    End Function

    ' =========================================================================
    '  BREAKDOWN CARDS
    ' =========================================================================
    Private Shared Function BuildByMethodCard() As Panel
        Dim rows As Integer = Math.Max(1, _methods.Count)
        ' Empty: room for the 60px EmptyNote (one 46px row left a scrollbar).
        Dim bodyH As Integer = If(_methods.Count = 0, EMPTY_NOTE_H, rows * BREAK_ROW_H)
        Dim cardH As Integer = CARD_HDR_H + 4 + bodyH + PAD_BOTTOM + 2 + PanelRenderer.ContentInset * 2

        Dim wrap As New Panel With {.Dock = DockStyle.Top, .Height = cardH, .BackColor = MintBg}
        Dim card As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = MintBg, .Padding = New Padding(PanelRenderer.ContentInset)}
        AddHandler card.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        Dim header As Panel = CardHeader("Sales by Payment Method",
                                         "all sales before refunds, grouped by method")
        Dim bottomPad As New Panel With {
            .Dock = DockStyle.Bottom, .Height = PAD_BOTTOM, .BackColor = Theme.Clear
        }
        Dim list As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear, .AutoScroll = True
        }

        If _methods.Count = 0 Then
            list.Controls.Add(EmptyNote("No completed sales in this period."))
        Else
            Dim y As Integer = 4
            For Each m In _methods
                Dim share As Decimal = If(_gross = 0D, 0D, m.Total / _gross * 100D)
                Dim row As Panel = BreakdownRow(m.Method,
                                                m.Count.ToString("N0") & If(m.Count = 1, " txn", " txns"),
                                                Money(m.Total),
                                                share)
                row.Location = New Point(12, y)
                row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                list.Controls.Add(row)
                row.Width = list.ClientSize.Width - 24
                y += BREAK_ROW_H
            Next
            AddHandler list.Resize,
                Sub()
                    For Each c As Control In list.Controls
                        c.Width = list.ClientSize.Width - 24
                    Next
                End Sub
        End If

        card.Controls.Add(bottomPad)
        card.Controls.Add(header)
        card.Controls.Add(list)
        header.BringToFront()
        list.BringToFront()
        list.AutoScrollMinSize = New Size(0, 1)

        wrap.Controls.Add(card)
        Return wrap
    End Function

    Private Shared Function BuildByDayCard() As Panel
        Dim rows As Integer = Math.Max(1, _days.Count)
        ' Empty: room for the 60px EmptyNote (one 46px row left a scrollbar).
        Dim bodyH As Integer = If(_days.Count = 0, EMPTY_NOTE_H, rows * BREAK_ROW_H)
        Dim cardH As Integer = CARD_HDR_H + 4 + bodyH + PAD_BOTTOM + 2 + PanelRenderer.ContentInset * 2
        ' Long ranges would otherwise push the rest of the page off-screen.
        If cardH > DAY_CARD_MAX Then cardH = DAY_CARD_MAX

        Dim wrap As New Panel With {.Dock = DockStyle.Top, .Height = cardH, .BackColor = MintBg}
        Dim card As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = MintBg, .Padding = New Padding(PanelRenderer.ContentInset)}
        AddHandler card.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        Dim header As Panel = CardHeader("Sales by Day", "before refunds, newest first")
        Dim bottomPad As New Panel With {
            .Dock = DockStyle.Bottom, .Height = PAD_BOTTOM, .BackColor = Theme.Clear
        }
        Dim list As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear, .AutoScroll = True
        }

        If _days.Count = 0 Then
            list.Controls.Add(EmptyNote("No completed sales in this period."))
        Else
            Dim peak As Decimal = 0D
            For Each d In _days
                If d.Total > peak Then peak = d.Total
            Next

            Dim y As Integer = 4
            For Each d In _days
                Dim share As Decimal = If(peak = 0D, 0D, d.Total / peak * 100D)
                Dim row As Panel = BreakdownRow(d.Day.ToString("ddd, MMM d, yyyy"),
                                                d.Count.ToString("N0") & If(d.Count = 1, " txn", " txns"),
                                                Money(d.Total),
                                                share)
                row.Location = New Point(12, y)
                row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                list.Controls.Add(row)
                row.Width = list.ClientSize.Width - 24
                y += BREAK_ROW_H
            Next
            AddHandler list.Resize,
                Sub()
                    For Each c As Control In list.Controls
                        c.Width = list.ClientSize.Width - 24
                    Next
                End Sub
        End If

        card.Controls.Add(bottomPad)
        card.Controls.Add(header)
        card.Controls.Add(list)
        header.BringToFront()
        list.BringToFront()
        list.AutoScrollMinSize = New Size(0, 1)

        wrap.Controls.Add(card)
        Return wrap
    End Function

    Private Shared Function BuildOutflowCard() As Panel
        Dim wrap As New Panel With {.Dock = DockStyle.Top, .Height = 168, .BackColor = MintBg}
        Dim card As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = MintBg, .Padding = New Padding(PanelRenderer.ContentInset)}
        AddHandler card.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        Dim header As Panel = CardHeader("Purchases Received",
                                         "goods received from suppliers in this period, at cost")
        header.Dock = DockStyle.Top
        card.Controls.Add(header)

        Dim lblValue As New Label With {
            .Text = Money(_poCost),
            .Font = Theme.Bold(22),
            .ForeColor = AccentAmber,
            .AutoSize = True,
            .Location = New Point(22, 74),
            .BackColor = Theme.Clear
        }
        Dim lblCount As New Label With {
            .Text = "across " & _poCount.ToString("N0") &
                    If(_poCount = 1, " delivery", " deliveries") &
                    "  (accepted units only)",
            .Font = Theme.Regular(10),
            .ForeColor = SubText,
            .AutoSize = True,
            .Location = New Point(24, 116),
            .BackColor = Theme.Clear
        }

        ' Orders not yet delivered are a commitment, not an expense: shown
        ' here on their own so they are never added in.
        Dim lblCaveat As New Label With {
            .Text = "Open purchase orders (committed, not yet received): " & Money(_openCommitted) &
                    " " & ChrW(8212) & " not included above.",
            .Font = Theme.GetFont("Segoe UI", 9, FontStyle.Italic),
            .ForeColor = FaintText,
            .AutoSize = True,
            .BackColor = Theme.Clear
        }
        card.Controls.AddRange({lblValue, lblCount, lblCaveat})

        AddHandler card.Resize,
            Sub()
                lblCaveat.Left = 24
                lblCaveat.Top = card.Height - lblCaveat.Height - 16
            End Sub

        wrap.Controls.Add(card)
        Return wrap
    End Function

    Private Shared Function CardHeader(title As String, subtitle As String) As Panel
        Dim header As New Panel With {
            .Dock = DockStyle.Top, .Height = CARD_HDR_H, .BackColor = Theme.Clear
        }
        Dim lblTitle As New Label With {
            .Text = title,
            .Font = Theme.Semibold(13),
            .ForeColor = MintDark,
            .AutoSize = True,
            .Location = New Point(24, 8),
            .BackColor = Theme.Clear
        }
        ' Placed under the title's measured height: at a fixed y=34 the taller
        ' title label overlapped it and cut off the tops of its letters.
        Dim lblSub As New Label With {
            .Text = subtitle,
            .Font = Theme.Regular(9),
            .ForeColor = FaintText,
            .AutoSize = True,
            .Location = New Point(24, 8 + lblTitle.PreferredHeight),
            .BackColor = Theme.Clear
        }
        header.Controls.Add(lblTitle)
        header.Controls.Add(lblSub)
        AddHandler header.Paint,
            Sub(s, e)
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 22, header.Height - 1, header.Width - 22, header.Height - 1)
                End Using
            End Sub
        Return header
    End Function

    ' A breakdown line: label, sub-figure, amount, and a proportional bar.
    Private Shared Function BreakdownRow(label As String, subFigure As String,
                                         amount As String, sharePct As Decimal) As Panel
        Dim p As New BufferedPanel With {
            .Height = BREAK_ROW_H, .BackColor = Theme.Clear
        }

        Dim lblName As New Label With {
            .Text = label,
            .Font = Theme.Bold(10.5F),
            .ForeColor = MintDark, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblSub As New Label With {
            .Text = subFigure,
            .Font = Theme.Regular(9.5F),
            .ForeColor = FaintText, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblAmount As New Label With {
            .Text = amount,
            .Font = Theme.Bold(11.5F),
            .ForeColor = MintPrimary, .AutoSize = True, .BackColor = Theme.Clear
        }

        Dim pct As Single = CSng(Math.Max(0D, Math.Min(100D, sharePct)))
        AddHandler p.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                ' Proportional bar sitting under the label
                Dim barX As Integer = 10
                Dim barW As Integer = CInt((p.Width * 0.42) - barX)
                If barW > 20 Then
                    Dim track As New Rectangle(barX, BREAK_ROW_H - 14, barW, 5)
                    Using br As New SolidBrush(Theme.N100)
                        g.FillRoundedRectangle(br, track, Theme.RadiusXs)
                    End Using
                    Dim fillW As Integer = CInt(barW * pct / 100.0F)
                    If fillW > 3 Then
                        Dim fill As New Rectangle(barX, BREAK_ROW_H - 14, fillW, 5)
                        Using br As New SolidBrush(MintPrimary)
                            g.FillRoundedRectangle(br, fill, Theme.RadiusXs)
                        End Using
                    End If
                End If
                Using pen As New Pen(RowDivider, 1)
                    g.DrawLine(pen, 10, p.Height - 1, p.Width - 10, p.Height - 1)
                End Using
            End Sub

        p.Controls.AddRange({lblName, lblSub, lblAmount})

        AddHandler p.Resize,
            Sub()
                lblName.Left = 10
                lblName.Top = 6
                lblSub.Left = CInt(p.Width * 0.46)
                lblSub.Top = (BREAK_ROW_H - lblSub.Height) \ 2 - 3
                lblAmount.Left = p.Width - lblAmount.PreferredWidth - 14
                lblAmount.Top = (BREAK_ROW_H - lblAmount.Height) \ 2 - 3
            End Sub

        Return p
    End Function

    Private Shared Function EmptyNote(message As String) As Panel
        Dim p As New Panel With {
            .Height = EMPTY_NOTE_H, .Dock = DockStyle.Top, .BackColor = Theme.Clear
        }
        p.Controls.Add(New Label With {
            .Text = message,
            .Font = Theme.Regular(10.5F),
            .ForeColor = FaintText,
            .AutoSize = True,
            .Location = New Point(22, 18),
            .BackColor = Theme.Clear
        })
        Return p
    End Function

    ' =========================================================================
    '  EXPORT  —  reuses Modules/ReportPrinter.vb (the app's only export path)
    '
    '  The breakdown sections caption their columns with TwoColHeader, whose
    '  row-label caption is now a parameter (it used to be hardcoded to
    '  "ACCOUNT" in DrawRow, which is why these tables previously ran headless).
    ' =========================================================================
    Private Shared Sub ExportReport(action As ReportPrinter.PreviewAction)
        Try
            Dim doc As New ReportPrinter.ReportDoc()
            doc.Title = "Financial Summary"
            doc.PeriodLabel = "Period"
            doc.PeriodValue = RangeLabel()

            ' ── Sales summary ────────────────────────────────────────────────
            doc.Rows.Add(ReportPrinter.Section("Sales Summary"))
            doc.Rows.Add(ReportPrinter.Data("Gross Sales", Money(_gross)))
            doc.Rows.Add(ReportPrinter.Data("Less: Refunds", "(" & Money(_refunds) & ")", True))
            doc.Rows.Add(ReportPrinter.Highlight("NET SALES", Money(NetSales), NetSales < 0D))
            doc.Rows.Add(ReportPrinter.Spacer())
            doc.Rows.Add(ReportPrinter.Data("Total VAT", Money(_vat)))
            doc.Rows.Add(ReportPrinter.Data("Total Discounts", Money(_discounts)))
            doc.Rows.Add(ReportPrinter.Data("Transactions (kept money)", _txCount.ToString("N0")))
            doc.Rows.Add(ReportPrinter.Spacer())

            ' ── By payment method ────────────────────────────────────────────
            doc.Rows.Add(ReportPrinter.Section("Sales by Payment Method"))
            If _methods.Count = 0 Then
                doc.Rows.Add(ReportPrinter.Data("No completed sales in this period", ""))
            Else
                doc.Rows.Add(ReportPrinter.TwoColHeader("TXNS", "AMOUNT", "METHOD"))
                Dim mTotal As Decimal = 0D
                Dim mCount As Integer = 0
                For Each m In _methods
                    doc.Rows.Add(ReportPrinter.TwoCol(m.Method, m.Count.ToString("N0"), Money(m.Total)))
                    mTotal += m.Total
                    mCount += m.Count
                Next
                doc.Rows.Add(ReportPrinter.TwoColTotal("Total", mCount.ToString("N0"), Money(mTotal)))
            End If
            doc.Rows.Add(ReportPrinter.Spacer())

            ' ── By day ───────────────────────────────────────────────────────
            doc.Rows.Add(ReportPrinter.Section("Sales by Day"))
            If _days.Count = 0 Then
                doc.Rows.Add(ReportPrinter.Data("No completed sales in this period", ""))
            Else
                doc.Rows.Add(ReportPrinter.TwoColHeader("TXNS", "AMOUNT", "DATE"))
                Dim dTotal As Decimal = 0D
                Dim dCount As Integer = 0
                For Each d In _days
                    doc.Rows.Add(ReportPrinter.TwoCol(d.Day.ToString("MMM d, yyyy"),
                                                      d.Count.ToString("N0"), Money(d.Total)))
                    dTotal += d.Total
                    dCount += d.Count
                Next
                doc.Rows.Add(ReportPrinter.TwoColTotal("Total", dCount.ToString("N0"), Money(dTotal)))
            End If
            doc.Rows.Add(ReportPrinter.Spacer())

            ' ── Purchasing outflow ───────────────────────────────────────────
            doc.Rows.Add(ReportPrinter.Section("Purchases Received"))
            doc.Rows.Add(ReportPrinter.Data("Deliveries Received", _poCount.ToString("N0")))
            doc.Rows.Add(ReportPrinter.Data("Received Cost (accepted units)", Money(_poCost)))
            doc.Rows.Add(ReportPrinter.Data("Open Purchase Orders (committed, not yet received)", Money(_openCommitted)))

            ' Letterhead follows the configured store name rather than a
            ' hardcoded string.
            ReportPrinter.Preview(doc,
                                  companyName:=StoreSettings.StoreName,
                                  preparedBy:=If(String.IsNullOrWhiteSpace(Session.CurrentFullName),
                                                 "Administrator", Session.CurrentFullName),
                                  action:=action)
            ' REPORT_EXPORT is logged by the preview once it is printed or saved
            ' (it used to be logged here even when the preview was just closed).
        Catch ex As Exception
            AppModal.Show("Could not build the report for export: " & ErrorLog.ForUser(ex),
                          "Export Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' =========================================================================
    '  SHARED HELPERS
    ' =========================================================================
    Private Shared Function MakePillButton(text As String, width As Integer,
                                           backClr As Color, foreClr As Color,
                                           isPrimary As Boolean) As Button
        Dim b As New Button With {
            .Text = text,
            .Size = New Size(width, 34),
            .FlatStyle = FlatStyle.Flat,
            .Font = If(isPrimary, Theme.Semibold(9.5F), Theme.Regular(9.5F)),
            .Cursor = Cursors.Hand,
            .BackColor = backClr,
            .ForeColor = foreClr,
            .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }
        b.FlatAppearance.BorderSize = 0
        Dim normalClr As Color = backClr
        Dim hoverClr As Color = If(isPrimary, MintDark,
            Theme.Darken(backClr, 12))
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

End Class
