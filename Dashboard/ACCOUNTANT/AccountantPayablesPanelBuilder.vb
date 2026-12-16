Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports System.Linq
Imports MySql.Data.MySqlClient

' =============================================================================
'  AccountantPayablesPanelBuilder  —  Screen 3: Payables
'
'  What the store owes its suppliers, in plain words:
'
'    STATUS    Paid / Partial / Unpaid  -- has the supplier been paid? (SupplierPayments)
'    DELIVERY  Ordered / Partially Received / Received
'                                    -- where the goods are (the PO stage)
'
'  The PO stage used to sit in the STATUS column, which read as if "Ordered"
'  or "Received" said something about payment. It does not, so payment and
'  delivery are now two separate columns.
'
'  Which orders count: those actually placed with a supplier (Ordered,
'  Partially Received, Received) whose ORDER date falls in the From / To
'  period. Drafts are not a debt yet and Cancelled orders never will be.
'
'  WHAT IS OWED (Dec 2026): the store owes a supplier only for goods it has
'  RECEIVED (PurchaseCost.vb). Accounts Payable = received value less what
'  was paid, per order. Paying before delivery is allowed; money paid above
'  the received value is shown as "Advance to supplier" (an asset), not as a
'  payable or an expense.
'
'  Paid means purchase_orders.paid_at is set (SupplierPaymentModal writes it
'  together with the supplier_payments row). On a database without paid_at,
'  a Received order is taken as settled -- the behaviour this screen always
'  had there -- so an un-migrated database is never shown a false debt.
' =============================================================================
Public Class AccountantPayablesPanelBuilder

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

    ' ── PAGING ───────────────────────────────────────────────────────────────
    Private Const PAGE_SIZE As Integer = 50
    Private Shared _currentPage As Integer = 0
    Private Shared _lblPageInfo As Label
    Private Shared _btnPrev As Button
    Private Shared _btnNext As Button

    ' ── DATA MODEL ───────────────────────────────────────────────────────────
    Private Class PayableRow
        ' Carried so a payment can be recorded against the order itself rather
        ' than matched back by po_no, which is a display string.
        Public PoId As Integer
        Public PoNo As String
        Public Supplier As String
        Public OrderDate As DateTime
        Public HasExpected As Boolean
        Public ExpectedDate As DateTime
        Public TotalCost As Decimal
        Public Delivery As String          ' purchase_orders.status
        Public IsPaid As Boolean
        Public PaidAt As DateTime?
        Public AmountPaid As Decimal?      ' from supplier_payments, when recorded
        Public Credited As Decimal         ' value of units the supplier credited (not owed)
        Public Received As Decimal         ' accepted units received x PO unit cost

        ' Owed for goods received and not yet paid for.
        Public ReadOnly Property Payable As Decimal
            Get
                If IsPaid Then Return 0D
                Return Math.Max(0D, Received - If(AmountPaid, 0D))
            End Get
        End Property

        ' Paid before the goods came.
        Public ReadOnly Property Advance As Decimal
            Get
                Return Math.Max(0D, If(AmountPaid, If(IsPaid, TotalCost, 0D)) - Received)
            End Get
        End Property

        ' Goods late: expected date passed and not all of it has arrived.
        Public ReadOnly Property IsOverdue As Boolean
            Get
                Return HasExpected AndAlso ExpectedDate.Date < DateTime.Today AndAlso Delivery <> "Received"
            End Get
        End Property
    End Class

    ' ── STATE ────────────────────────────────────────────────────────────────
    Private Const TAB_ALL As String = "All"
    Private Const TAB_UNPAID As String = "Unpaid"
    Private Const TAB_PAID As String = "Paid"
    Private Shared ReadOnly FilterTabs() As String = {TAB_ALL, TAB_UNPAID, TAB_PAID}

    Private Shared _container As Panel
    Private Shared _filter As String = TAB_ALL
    Private Shared _allRows As New List(Of PayableRow)     ' every order in the period
    Private Shared _rows As New List(Of PayableRow)        ' after the Paid / Unpaid tab
    Private Shared _unpaidAllDates As Decimal               ' payable regardless of period
    Private Shared _advanceAllDates As Decimal              ' advances regardless of period
    ' Goods delivered IN the period (by receive date) - the same figure as
    ' Dashboard and Income & Expenses "Purchases received". The list itself
    ' is by ORDER date, so summing its rows gave a different number whenever
    ' an order and its delivery fell in different periods.
    Private Shared _receivedInPeriod As Decimal
    Private Shared _loadError As String = ""

    Private Shared _rowsHost As Panel
    Private Shared _reflowAttached As Boolean = False

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadPayables(container As Panel, Optional filter As String = TAB_ALL)
        _container = container
        _filter = If(Array.IndexOf(FilterTabs, filter) >= 0, filter, TAB_ALL)
        _currentPage = 0
        LoadData()
        Render()
    End Sub

    ' ── SETTLEMENT SUPPORT ───────────────────────────────────────────────────
    Private Shared _hasPaidAt As Boolean = False
    Private Shared _hasPayments As Boolean = False

    ' Public: Reports uses the same test so its "Unpaid Purchase Orders"
    ' figure follows the same Paid / Unpaid rule as this screen.
    Public Shared Function HasPaidAtColumn(conn As MySqlConnection) As Boolean
        Return SchemaHas(conn, "SELECT COUNT(*) FROM information_schema.columns " &
                               "WHERE table_schema = DATABASE() AND table_name = 'purchase_orders' " &
                               "AND column_name = 'paid_at'")
    End Function

    Private Shared Function SchemaHas(conn As MySqlConnection, sql As String) As Boolean
        Try
            Using cmd As New MySqlCommand(sql, conn)
                Return Convert.ToInt32(cmd.ExecuteScalar()) > 0
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("AccountantPayablesPanelBuilder.SchemaHas", swallowed)
            ' No access to information_schema: behave as un-migrated.
            Return False
        End Try
    End Function

    ' Record a payment from the supplier's receipt. SupplierPaymentModal stores
    ' what was actually paid and stamps paid_at in one transaction.
    Private Shared Sub MarkPaid(row As PayableRow)
        If SupplierPaymentModal.Show(row.PoId, row.PoNo, row.Supplier, row.TotalCost) Then
            LoadPayables(_container, _filter)
        End If
    End Sub

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Sub LoadData()
        _allRows.Clear()
        _rows.Clear()
        _unpaidAllDates = 0D
        _advanceAllDates = 0D
        _receivedInPeriod = 0D
        _loadError = ""

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                _hasPaidAt = HasPaidAtColumn(conn)
                ' Orders a supplier credit left fully paid get stamped Paid first.
                SupplierPayments.SettleCoveredOrders(conn)
                _hasPayments = SchemaHas(conn,
                    "SELECT COUNT(*) FROM information_schema.tables " &
                    "WHERE table_schema = DATABASE() AND table_name = 'supplier_payments'")

                Dim paidExpr As String = If(_hasPaidAt, "po.paid_at IS NOT NULL", "po.status = 'Received'")

                Using cmd As New MySqlCommand(
                    "SELECT po.po_id, po.po_no, s.name AS sname, po.order_date, po.expected_date, " &
                    "po.total_cost, po.status, (" & paidExpr & ") AS is_paid, " &
                    PurchaseCost.ReceivedValueSql("po") & " AS received_value, " &
                    SupplierPayments.CreditedValueSql(conn, "po") & " AS credited" &
                    If(_hasPaidAt, ", po.paid_at", ", NULL AS paid_at") &
                    If(_hasPayments, ", sp.amount_paid", ", NULL AS amount_paid") & " " &
                    "FROM purchase_orders po " &
                    "JOIN suppliers s ON po.supplier_id = s.supplier_id " &
                    If(_hasPayments,
                       "LEFT JOIN (SELECT po_id, SUM(amount_paid) AS amount_paid " &
                       "           FROM supplier_payments GROUP BY po_id) sp ON sp.po_id = po.po_id ", "") &
                    "WHERE po.status IN ('Ordered','Partially Received','Received') " &
                    "AND " & AccountantPeriod.SqlRange("po.order_date") & " " &
                    "ORDER BY (" & paidExpr & ") ASC, po.order_date ASC", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim hasExp As Boolean = Not IsDBNull(rdr("expected_date"))
                            _allRows.Add(New PayableRow With {
                                .PoId = Convert.ToInt32(rdr("po_id")),
                                .PoNo = rdr("po_no").ToString(),
                                .Supplier = rdr("sname").ToString(),
                                .OrderDate = Convert.ToDateTime(rdr("order_date")),
                                .HasExpected = hasExp,
                                .ExpectedDate = If(hasExp, Convert.ToDateTime(rdr("expected_date")), DateTime.MinValue),
                                .TotalCost = Convert.ToDecimal(rdr("total_cost")),
                                .Received = Convert.ToDecimal(rdr("received_value")),
                                .Credited = Convert.ToDecimal(rdr("credited")),
                                .Delivery = rdr("status").ToString(),
                                .IsPaid = Convert.ToInt32(rdr("is_paid")) = 1,
                                .PaidAt = If(IsDBNull(rdr("paid_at")), CType(Nothing, DateTime?), Convert.ToDateTime(rdr("paid_at"))),
                                .AmountPaid = If(IsDBNull(rdr("amount_paid")), CType(Nothing, Decimal?), Convert.ToDecimal(rdr("amount_paid")))
                            })
                        End While
                    End Using
                End Using

                ' Owed in total, whatever the period -- so an old unpaid order
                ' outside the chosen dates is never silently out of sight.
                ' Same rule as the Balance Sheet (PurchaseCost.PayablesAsOf).
                Dim ap = PurchaseCost.PayablesAsOf(conn, Date.Today)
                _unpaidAllDates = ap.Payable
                _advanceAllDates = ap.Advance
                _receivedInPeriod = PurchaseCost.ReceivedCost(conn, AccountantPeriod.FromDate, AccountantPeriod.ToDate)
            End Using
        Catch ex As Exception
            _loadError = "Could not load payables: " & ErrorLog.ForUser(ex)
            ErrorLog.Write("AccountantPayables LoadData error", ex)
        End Try

        Select Case _filter
            Case TAB_UNPAID : _rows.AddRange(_allRows.Where(Function(r) Not r.IsPaid))
            Case TAB_PAID : _rows.AddRange(_allRows.Where(Function(r) r.IsPaid))
            Case Else : _rows.AddRange(_allRows)
        End Select
    End Sub

    ' =========================================================================
    '  RENDER
    ' =========================================================================
    Private Shared Sub Render()
        _container.SuspendLayout()
        _container.Controls.Clear()
        _reflowAttached = False
        _container.BackColor = MintBg

        Dim tableWrapper As New Panel With {
            .Dock = DockStyle.Fill,
            .BackColor = MintBg,
            .Padding = New Padding(0)
        }

        Dim listArea As New BufferedPanel With {
            .Dock = DockStyle.Fill,
            .BackColor = MintBg,
            .Padding = New Padding(PanelRenderer.ContentInset)
        }
        ' Page colour behind the card and contents 2px in, so the border and its
        ' rounded corners stay visible (Padding 1 let the header and list cover them).
        AddHandler listArea.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        _rowsHost = New Panel With {
            .Dock = DockStyle.Fill,
            .BackColor = Theme.Clear,
            .AutoScroll = True,
            .Padding = New Padding(0, 4, 0, 8)
        }

        Dim colHdr As Panel = BuildColHeader()
        colHdr.Dock = DockStyle.Top
        PanelRenderer.RoundTopBand(colHdr)

        Dim pagerBar As Panel = BuildPagerBar()
        pagerBar.Dock = DockStyle.Bottom

        listArea.Controls.Add(pagerBar)
        listArea.Controls.Add(colHdr)
        listArea.Controls.Add(_rowsHost)
        colHdr.BringToFront()
        _rowsHost.BringToFront()

        Dim spacerBottom As New Panel With {.Dock = DockStyle.Bottom, .Height = 16, .BackColor = MintBg}
        Dim spacerTop As New Panel With {.Dock = DockStyle.Top, .Height = 16, .BackColor = MintBg}
        Dim spacerLeft As New Panel With {.Dock = DockStyle.Left, .Width = 24, .BackColor = MintBg}
        Dim spacerRight As New Panel With {.Dock = DockStyle.Right, .Width = 24, .BackColor = MintBg}

        tableWrapper.Controls.Add(listArea)
        tableWrapper.Controls.Add(spacerBottom)
        tableWrapper.Controls.Add(spacerTop)
        tableWrapper.Controls.Add(spacerLeft)
        tableWrapper.Controls.Add(spacerRight)

        Dim topRegion As Panel = BuildTopRegion()
        topRegion.Dock = DockStyle.Top

        _container.Controls.Add(tableWrapper)
        _container.Controls.Add(topRegion)

        PopulateRows()
        _container.ResumeLayout()
    End Sub

    ' =========================================================================
    '  TOP REGION  — title (72) + From/To and Paid/Unpaid tabs (52) + KPIs (165)
    ' =========================================================================
    Private Shared Function BuildTopRegion() As Panel
        Const SIDE_PAD As Integer = 24

        Dim region As New Panel With {
            .BackColor = MintBg,
            .AutoSize = False
        }

        Dim titleBar As New Panel With {
            .Height = 72,
            .Dock = DockStyle.Top,
            .BackColor = Theme.Clear
        }
        Dim lblTitle As New Label With {
            .Text = "Payables",
            .Font = Theme.Bold(28),
            .ForeColor = MintDark,
            .AutoSize = True,
            .Location = New Point(SIDE_PAD, 16)
        }
        titleBar.Controls.Add(lblTitle)

        ' ── Row 2: From / To left, All / Unpaid / Paid right ─────────────────
        Dim pillBar As New Panel With {
            .Height = 52,
            .Dock = DockStyle.Top,
            .BackColor = Theme.Clear
        }

        Dim period As Panel = AccountantPeriod.BuildFields(Sub() LoadPayables(_container, _filter))
        period.Location = New Point(SIDE_PAD, 9)

        ' Sized by hand: an AutoSize flow panel has no height yet when the bar
        ' first lays out, which put the tabs above the bar's top edge.
        Dim filterHost As New FlowLayoutPanel With {
            .FlowDirection = FlowDirection.LeftToRight,
            .AutoSize = False,
            .Size = New Size(FilterTabs.Length * 122, 34),
            .Padding = New Padding(0),
            .BackColor = Theme.Clear,
            .WrapContents = False
        }
        For Each tabName In FilterTabs
            Dim capTab As String = tabName
            Dim count As Integer =
                If(capTab = TAB_UNPAID, _allRows.Where(Function(r) Not r.IsPaid).Count(),
                If(capTab = TAB_PAID, _allRows.Where(Function(r) r.IsPaid).Count(), _allRows.Count))
            Dim b As Button = MakePill(capTab & "  (" & count & ")", 116, capTab = _filter)
            AddHandler b.Click, Sub() If capTab <> _filter Then LoadPayables(_container, capTab)
            filterHost.Controls.Add(b)
        Next

        AddHandler pillBar.Resize,
            Sub()
                filterHost.Left = pillBar.Width - filterHost.Width - SIDE_PAD
                filterHost.Top = (pillBar.Height - filterHost.Height) \ 2
            End Sub

        pillBar.Controls.AddRange({period, filterHost})

        Dim kpiBar As Panel = BuildKpiBar()
        kpiBar.Dock = DockStyle.Top

        region.Controls.Add(kpiBar)
        region.Controls.Add(pillBar)
        region.Controls.Add(titleBar)

        region.Height = 72 + 52 + kpiBar.Height
        Return region
    End Function

    Private Shared Function MakePill(text As String, width As Integer, active As Boolean) As Button
        Dim b As New Button With {
            .Text = text,
            .FlatStyle = FlatStyle.Flat,
            .Cursor = Cursors.Hand,
            .Size = New Size(width, 34),
            .Margin = New Padding(6, 0, 0, 0),
            .Font = Theme.GetFont(If(active, "Segoe UI Semibold", "Segoe UI"), 9.5F),
            .BackColor = If(active, MintPrimary, Theme.N200),
            .ForeColor = If(active, Theme.White, SubText)
        }
        b.FlatAppearance.BorderSize = 0
        AddHandler b.Paint,
            Sub(s, e)
                Dim bb = CType(s, Button)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Using bg As New SolidBrush(MintBg)
                    g.FillBackground(bg, bb.ClientRectangle)
                End Using
                Dim rect = bb.ClientRectangle : rect.Inflate(-1, -1)
                Using br As New SolidBrush(bb.BackColor)
                    g.FillRoundedRectangle(br, rect, Theme.RadiusMd)
                End Using
                TextRenderer.DrawText(g, bb.Text, bb.Font, bb.ClientRectangle, bb.ForeColor,
                    TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End Sub
        If Not active Then
            AddHandler b.MouseEnter, Sub()
                                         Motion.FadeBack(b, Theme.Brand100)
                                         b.ForeColor = MintDark
                                         b.Invalidate()
                                     End Sub
            AddHandler b.MouseLeave, Sub()
                                         Motion.FadeBack(b, Theme.N200)
                                         b.ForeColor = SubText
                                         b.Invalidate()
                                     End Sub
        End If
        Return b
    End Function

    ' =========================================================================
    '  KPI BAR — Unpaid / Paid / Total Purchases, for the chosen period
    ' =========================================================================
    Private Shared Function BuildKpiBar() As Panel
        Const SIDE_PAD As Integer = 24

        Dim unpaid = _allRows.Where(Function(r) Not r.IsPaid).ToList()
        Dim paid = _allRows.Where(Function(r) r.IsPaid).ToList()
        ' Owed = goods received and not paid for; paid ahead of delivery is an
        ' advance. Part payments already made are taken off.
        Dim unpaidTotal As Decimal = _allRows.Sum(Function(r) r.Payable)
        Dim advanceTotal As Decimal = _allRows.Sum(Function(r) r.Advance)
        Dim paidTotal As Decimal = paid.Sum(Function(r) If(r.AmountPaid, r.TotalCost))
        ' Goods received counts deliveries made IN the period (PurchaseCost
        ' rule): an order still "Ordered" adds nothing, a partial delivery adds
        ' only the accepted units received so far x PO unit cost.
        Dim allTotal As Decimal = _receivedInPeriod
        Dim overdue As Integer = unpaid.Where(Function(r) r.IsOverdue).Count()
        Dim owingN As Integer = _allRows.Where(Function(r) r.Payable > 0D).Count()

        Dim unpaidSub As String = If(owingN = 0, "nothing owed for goods in",
                                     "goods in, " & owingN & If(owingN = 1, " order", " orders")) &
                                  If(overdue > 0, " · " & overdue & " late", "")
        ' Owed from outside the period too? Say so, so it is never missed.
        If _unpaidAllDates > unpaidTotal Then
            unpaidSub = Peso & _unpaidAllDates.ToString("N2") & " payable across all dates"
        End If
        Dim advanceSub As String = "paid before delivery"
        If _advanceAllDates > advanceTotal Then
            advanceSub = Peso & _advanceAllDates.ToString("N2") & " across all dates"
        End If

        Dim bar As New Panel With {
            .Height = 165 - Theme.KpiSaved,
            .BackColor = Theme.Clear,
            .Padding = New Padding(SIDE_PAD, 16, SIDE_PAD, 0)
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

        Dim c1 = MakeKpiCard("Accounts Payable", Peso & unpaidTotal.ToString("N2"),
                             If(unpaidTotal > 0, AccentOrange, FaintText), unpaidSub)
        Dim c4 = MakeKpiCard("Advance to Supplier", Peso & advanceTotal.ToString("N2"),
                             If(advanceTotal > 0, AccentBlue, FaintText), advanceSub)
        Dim c2 = MakeKpiCard("Paid", Peso & paidTotal.ToString("N2"), MintDeep,
                             paid.Count & If(paid.Count = 1, " order", " orders") & " settled")
        Dim c3 = MakeKpiCard("Goods Received", Peso & allTotal.ToString("N2"), MintPrimary,
                             "delivered " & AccountantPeriod.Text())

        c1.Margin = New Padding(0, 0, 6, 0)
        c4.Margin = New Padding(6, 0, 6, 0)
        c2.Margin = New Padding(6, 0, 6, 0)
        c3.Margin = New Padding(6, 0, 0, 0)

        kpiRow.Controls.Add(c1, 0, 0)
        kpiRow.Controls.Add(c4, 1, 0)
        kpiRow.Controls.Add(c2, 2, 0)
        kpiRow.Controls.Add(c3, 3, 0)

        bar.Controls.Add(kpiRow)
        Return bar
    End Function

    Private Shared Function MakeKpiCard(caption As String, value As String,
                                         valueClr As Color, subLabel As String) As Panel
        Dim v As Label = Nothing
        Dim card As KpiCard = PageKit.SummaryCard(caption, valueClr, subLabel, v)
        v.Text = value
        Return card
    End Function
    ' =========================================================================
    '  COLUMN HEADER — same words as the Procurement screens
    ' =========================================================================
    Private Shared ReadOnly ColX() As Double = {0, 0.15, 0.33, 0.45, 0.57, 0.73}

    Private Shared Function BuildColHeader() As Panel
        Dim hdr As New Panel With {.Height = Theme.HeaderRowH, .BackColor = Theme.N100}

        Dim labels As Label() = {
            MakeColLabel("PO NO."),
            MakeColLabel("SUPPLIER"),
            MakeColLabel("ORDERED"),
            MakeColLabel("EXPECTED"),
            MakeColLabel("DELIVERY"),
            MakeColLabel("STATUS"),
            MakeColLabel("TOTAL COST")
        }
        hdr.Controls.AddRange(labels)

        AddHandler hdr.Resize,
            Sub()
                Dim w = hdr.Width
                labels(0).Left = 24
                For i As Integer = 1 To 5
                    labels(i).Left = CInt(w * ColX(i))
                Next
                labels(6).Left = w - labels(6).Width - 24
            End Sub


        Return hdr
    End Function

    Private Shared Function MakeColLabel(text As String) As Label
        Return PageKit.ColLabel(text)
    End Function
    ' =========================================================================
    '  PAGER BAR
    ' =========================================================================
    Private Shared Function BuildPagerBar() As Panel
        Dim wrapper As New Panel With {
            .Height = 52,
            .BackColor = Theme.Clear
        }

        AddHandler wrapper.Paint,
            Sub(s, e)
                Using dp As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(dp, 0, 0, wrapper.Width, 0)
                End Using
            End Sub

        Dim bar As New Panel With {
            .BackColor = Theme.Clear,
            .Height = 44,
            .Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Bottom
        }

        AddHandler wrapper.Resize,
            Sub()
                bar.Left = 0
                bar.Width = wrapper.Width
                bar.Top = 0
                bar.Height = wrapper.Height
            End Sub

        _btnPrev = PageKit.PagerButton("‹")

        _btnNext = PageKit.PagerButton("›")

        _lblPageInfo = New Label With {
            .Font = Theme.Regular(9.5F),
            .ForeColor = SubText,
            .AutoSize = True,
            .BackColor = Theme.Clear
        }

        AddHandler bar.Resize,
            Sub()
                Dim cx As Integer = bar.Width \ 2
                _btnPrev.Left = cx - _btnPrev.Width - _lblPageInfo.Width \ 2 - 8
                _btnPrev.Top = (bar.Height - _btnPrev.Height) \ 2
                _lblPageInfo.Left = cx - _lblPageInfo.Width \ 2
                _lblPageInfo.Top = (bar.Height - _lblPageInfo.Height) \ 2
                _btnNext.Left = cx + _lblPageInfo.Width \ 2 + 8
                _btnNext.Top = (bar.Height - _btnNext.Height) \ 2
                bar.Invalidate()
            End Sub

        AddHandler _btnPrev.Click,
            Sub()
                If _currentPage > 0 Then
                    _currentPage -= 1
                    PopulateRows()
                End If
            End Sub
        AddHandler _btnNext.Click,
            Sub()
                Dim totalPages As Integer = Math.Max(1, CInt(Math.Ceiling(_rows.Count / PAGE_SIZE)))
                If _currentPage < totalPages - 1 Then
                    _currentPage += 1
                    PopulateRows()
                End If
            End Sub

        bar.Controls.AddRange({_btnPrev, _lblPageInfo, _btnNext})
        wrapper.Controls.Add(bar)
        Return wrapper
    End Function

    Private Shared Sub UpdatePager()
        If _lblPageInfo Is Nothing Then Return
        Dim totalPages As Integer = Math.Max(1, CInt(Math.Ceiling(_rows.Count / PAGE_SIZE)))
        _lblPageInfo.Text = $"Page {_currentPage + 1} of {totalPages}  ({_rows.Count} total)"
        _btnPrev.Enabled = (_currentPage > 0)
        _btnNext.Enabled = (_currentPage < totalPages - 1)
        If _lblPageInfo.Parent IsNot Nothing Then
            _lblPageInfo.Parent.PerformLayout()
        End If
    End Sub

    ' =========================================================================
    '  POPULATE ROWS
    ' =========================================================================
    Private Shared Sub PopulateRows()
        _rowsHost.Controls.Clear()

        If _loadError <> "" Then
            Dim errPanel As New Panel With {
                .Height = 80, .Dock = DockStyle.Top, .BackColor = Theme.DangerBg
            }
            Dim errIcon As New Label With {
                .Text = "⚠", .Font = Theme.Regular(14), .ForeColor = AccentRed,
                .AutoSize = True, .Location = New Point(24, 22), .BackColor = Theme.Clear
            }
            Dim errLbl As New Label With {
                .Text = _loadError, .Font = Theme.Regular(10), .ForeColor = AccentRed,
                .AutoSize = True, .Location = New Point(50, 26), .BackColor = Theme.Clear
            }
            errPanel.Controls.AddRange({errIcon, errLbl})
            _rowsHost.Controls.Add(errPanel)
            UpdatePager()
            Return
        End If

        If _rows.Count = 0 Then
            Dim msg As String
            Select Case _filter
                Case TAB_UNPAID : msg = "No unpaid purchase orders from " & AccountantPeriod.Text() & "."
                Case TAB_PAID : msg = "No paid purchase orders from " & AccountantPeriod.Text() & "."
                Case Else : msg = "No purchase orders were placed from " & AccountantPeriod.Text() &
                                  ". This list goes by order date; deliveries in the period are in Goods Received."
            End Select
            _rowsHost.Controls.Add(BuildEmptyRow(msg))
            UpdatePager()
            Return
        End If

        Dim pageRows = _rows.Skip(_currentPage * PAGE_SIZE).Take(PAGE_SIZE).ToList()
        Dim y As Integer = 4
        For Each row In pageRows
            Dim r As Panel = BuildPayableRow(row, 64)
            r.Location = New Point(0, y)
            r.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
            _rowsHost.Controls.Add(r)
            r.Width = _rowsHost.ClientSize.Width - 4
            y += 64
        Next

        If Not _reflowAttached Then
            _reflowAttached = True
            AddHandler _rowsHost.Resize, Sub() ReflowRows(_rowsHost)
        End If
        UpdatePager()
    End Sub

    ' =========================================================================
    '  PAYABLE ROW
    ' =========================================================================
    Private Shared Function BuildPayableRow(row As PayableRow, height As Integer) As Panel
        Dim p As New BufferedPanel With {.Height = height, .BackColor = Theme.Clear, .Cursor = Cursors.Hand}
        AddHandler p.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                If TypeOf p.Tag Is Boolean AndAlso CBool(p.Tag) Then
                    Dim rect As New Rectangle(8, 3, p.Width - 16, p.Height - 6)
                    Using path As GraphicsPath = RoundRect(rect, Theme.RadiusMd)
                        Using b As New SolidBrush(RowHover)
                            e.Graphics.FillPath(b, path)
                        End Using
                    End Using
                End If
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 20, p.Height - 1, p.Width - 20, p.Height - 1)
                End Using
            End Sub

        ' Styled as a link: clicking the P.O. number shows the items bought.
        Dim lblPo As New Label With {
            .Text = row.PoNo, .Font = Theme.GetFont("Segoe UI", 11, FontStyle.Bold Or FontStyle.Underline),
            .ForeColor = MintPrimary, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim poTip As New ToolTip()
        poTip.SetToolTip(lblPo, "Show the items on " & row.PoNo)
        AddHandler p.Disposed, Sub() poTip.Dispose()
        Dim lblSupplier As New Label With {
            .Text = row.Supplier, .Font = Theme.Regular(11),
            .ForeColor = SubText, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblOrdered As New Label With {
            .Text = row.OrderDate.ToString("MMM dd, yyyy"), .Font = Theme.Regular(11),
            .ForeColor = SubText, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblExpected As New Label With {
            .Text = If(row.HasExpected, row.ExpectedDate.ToString("MMM dd, yyyy"), "—"),
            .Font = Theme.GetFont("Segoe UI", 11, If(row.IsOverdue, FontStyle.Bold, FontStyle.Regular)),
            .ForeColor = If(row.IsOverdue, AccentRed, FaintText),
            .AutoSize = True, .BackColor = Theme.Clear
        }

        Dim delInfo = GetDeliveryBadge(row.Delivery)
        Dim delivery As New Label With {
            .Text = row.Delivery,
            .Font = Theme.Bold(9),
            .ForeColor = delInfo.fore, .BackColor = delInfo.back,
            .AutoSize = True, .Padding = New Padding(10, 4, 10, 4)
        }
        RoundLabel(delivery, Theme.RadiusMd)

        ' Under the delivery stage: how much of the order has arrived, as a thin
        ' bar (green = received, grey = credited by the supplier, not owed).
        Dim ordered As Decimal = Math.Max(row.TotalCost, 0.01D)
        Dim recvText As String = If(row.Credited > 0D,
            Peso & row.Received.ToString("N0") & " in · " & Peso & row.Credited.ToString("N0") & " credited",
            Peso & row.Received.ToString("N0") & " of " & Peso & row.TotalCost.ToString("N0") & " received")
        Dim lblRecv As New Label With {
            .Text = recvText, .Font = Theme.Regular(8.5F), .ForeColor = FaintText,
            .AutoSize = True, .BackColor = Theme.Clear
        }
        Const BAR_W As Integer = 120
        AddHandler p.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim bx As Integer = delivery.Left, by As Integer = lblRecv.Bottom + 3
                Using br As New SolidBrush(Theme.N150)
                    g.FillRoundedRectangle(br, New Rectangle(bx, by, BAR_W, 5), 2)
                End Using
                Dim rw As Integer = CInt(BAR_W * Math.Min(1D, row.Received / ordered))
                Dim cw As Integer = CInt(BAR_W * Math.Min(1D, row.Credited / ordered))
                If cw > 0 Then
                    Using br As New SolidBrush(Theme.N350)
                        g.FillRoundedRectangle(br, New Rectangle(bx + Math.Min(rw, BAR_W - cw), by, cw, 5), 2)
                    End Using
                End If
                If rw >= 4 Then
                    Using br As New SolidBrush(Theme.Success)
                        g.FillRoundedRectangle(br, New Rectangle(bx, by, rw, 5), 2)
                    End Using
                End If
            End Sub

        ' Paid / Partial / Unpaid -- the same rule as Procurement's Payment Records.
        Dim payStatus As String = SupplierPayments.StatusOf(row.IsPaid, If(row.AmountPaid, 0D))
        Dim payClr = SupplierPayments.StatusColors(payStatus)
        Dim status As New Label With {
            .Text = payStatus,
            .Font = Theme.Bold(9.5F),
            .ForeColor = payClr.fore, .BackColor = payClr.back,
            .AutoSize = True, .Padding = New Padding(12, 4, 12, 4)
        }
        RoundLabel(status, Theme.RadiusMd)

        Dim lblAmount As New Label With {
            .Text = Peso & row.TotalCost.ToString("N2"),
            .Font = Theme.Bold(12),
            .ForeColor = If(row.IsPaid, MintDeep, AccentOrange),
            .AutoSize = True, .BackColor = Theme.Clear
        }

        ' Under the total: what is owed for goods received, or paid ahead.
        Dim oweText As String = ""
        If row.Payable > 0D Then
            oweText = "payable " & Peso & row.Payable.ToString("N2")
        ElseIf row.Advance > 0D Then
            oweText = "advance " & Peso & row.Advance.ToString("N2")
        End If
        Dim lblOwe As New Label With {
            .Text = oweText, .Font = Theme.Semibold(9),
            .ForeColor = If(row.Payable > 0D, AccentOrange, AccentBlue),
            .AutoSize = True, .BackColor = Theme.Clear, .Visible = (oweText <> "")
        }

        p.Controls.AddRange({lblPo, lblSupplier, lblOrdered, lblExpected, delivery, lblRecv, status, lblAmount, lblOwe})

        AddHandler p.Resize,
            Sub()
                Dim w = p.Width
                lblPo.Left = 24 : lblPo.Top = (height - lblPo.Height) \ 2
                lblSupplier.Left = CInt(w * ColX(1))
                ' Long supplier names ran into the Ordered date ("...Valley ov 04").
                TextFit.Clamp(lblSupplier, CInt(w * ColX(2)) - lblSupplier.Left - 14)
                lblSupplier.Top = (height - lblSupplier.Height) \ 2
                lblOrdered.Left = CInt(w * ColX(2)) : lblOrdered.Top = (height - lblOrdered.Height) \ 2
                lblExpected.Left = CInt(w * ColX(3)) : lblExpected.Top = (height - lblExpected.Height) \ 2
                delivery.Left = CInt(w * ColX(4))
                Dim blockH As Integer = delivery.Height + 2 + lblRecv.Height + 8
                delivery.Top = (height - blockH) \ 2
                lblRecv.Left = delivery.Left : lblRecv.Top = delivery.Bottom + 2
                TextFit.Clamp(lblRecv, CInt(w * ColX(5)) - delivery.Left - 10)
                status.Left = CInt(w * ColX(5)) : status.Top = (height - status.Height) \ 2
                lblAmount.Left = w - lblAmount.Width - 24
                If lblOwe.Visible Then
                    lblAmount.Top = height \ 2 - lblAmount.Height + 2
                    lblOwe.Left = w - lblOwe.Width - 24 : lblOwe.Top = height \ 2 + 2
                Else
                    lblAmount.Top = (height - lblAmount.Height) \ 2
                End If
            End Sub

        ' Row click: the order's details, including every item bought on it.
        ' An unpaid order whose goods are in offers to record the payment from
        ' the supplier's receipt, straight from the same window.
        Dim openDetail As Action =
            Sub()
                ' Any unpaid order can take a payment (part payments too); the
                ' payment form shows the balance and blocks overpaying.
                Dim canSettle As Boolean = _hasPaidAt AndAlso Not row.IsPaid
                Dim note As String = Nothing
                If canSettle Then
                    Dim balance As Decimal = Math.Max(0D, row.TotalCost - row.Credited - If(row.AmountPaid, 0D))
                    note = Peso & row.Received.ToString("N2") & " of goods received; " &
                           If(row.Payable > 0D, Peso & row.Payable.ToString("N2") & " payable now",
                              If(row.Advance > 0D, Peso & row.Advance.ToString("N2") & " paid in advance", "nothing payable yet")) &
                           ". PO balance " & Peso & balance.ToString("N2") &
                           If(row.Delivery = "Received", ".", " (goods not fully received yet).")
                End If
                If row.IsOverdue Then
                    note = ChrW(9888) & " The delivery is OVERDUE." & If(note Is Nothing, "", "  " & note)
                End If
                If PoDetailsModal.Show(row.PoId,
                                       actionText:=If(canSettle, "Record Payment", Nothing),
                                       footNote:=note) Then
                    MarkPaid(row)
                End If
            End Sub

        AddHandler p.Click, Sub() openDetail()
        For Each ctrl As Control In p.Controls
            AddHandler ctrl.Click, Sub() openDetail()
        Next

        PropagateHover(p)
        Return p
    End Function

    ' =========================================================================
    '  BADGE + HELPERS
    ' =========================================================================
    Private Shared Function GetDeliveryBadge(status As String) As (fore As Color, back As Color)
        Select Case status
            Case "Ordered" : Return (AccentOrange, Theme.WarningBg)
            Case "Partially Received" : Return (AccentBlue, Theme.InfoBg)
            Case "Received" : Return (MintDeep, Theme.Brand100)
            Case Else : Return (SubText, Theme.N100)
        End Select
    End Function

    Private Shared Function BuildEmptyRow(message As String) As Panel
        Return PageKit.EmptyHost(message, Icons.Card)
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

    ' Rounded pill for a status badge.
    '
    ' Clipping with a Region alone gives hard, aliased corners -- a Region is a
    ' 1-bit mask, so the curve comes out visibly stepped. The pill is painted
    ' here instead, antialiased, with the label drawn transparently over it, and
    ' the Region kept only so the row colour shows outside the curve.
    Private Shared Sub RoundLabel(lbl As Label, radius As Integer)
        Dim fill As Color = lbl.BackColor
        lbl.BackColor = Theme.Clear

        Dim buildPath =
            Function(w As Integer, h As Integer) As GraphicsPath
                Dim r As Integer = Math.Min(radius, Math.Min(w, h) \ 2)
                Dim gp As New GraphicsPath()
                If r <= 0 Then
                    gp.AddRectangle(New Rectangle(0, 0, w, h))
                Else
                    gp.AddArc(0, 0, r * 2, r * 2, 180, 90)
                    gp.AddArc(w - r * 2 - 1, 0, r * 2, r * 2, 270, 90)
                    gp.AddArc(w - r * 2 - 1, h - r * 2 - 1, r * 2, r * 2, 0, 90)
                    gp.AddArc(0, h - r * 2 - 1, r * 2, r * 2, 90, 90)
                End If
                gp.CloseFigure()
                Return gp
            End Function

        AddHandler lbl.Paint,
            Sub(sender As Object, e As PaintEventArgs)
                Dim l = CType(sender, Label)
                If l.Width <= 0 OrElse l.Height <= 0 Then Return
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Using gp As GraphicsPath = buildPath(l.Width, l.Height)
                    Using br As New SolidBrush(fill)
                        e.Graphics.FillPath(br, gp)
                    End Using
                End Using
                TextRenderer.DrawText(e.Graphics, l.Text, l.Font, l.ClientRectangle,
                                      l.ForeColor,
                                      TextFormatFlags.HorizontalCenter Or
                                      TextFormatFlags.VerticalCenter Or
                                      TextFormatFlags.NoPadding)
            End Sub

        AddHandler lbl.Resize, Sub() lbl.Invalidate()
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
