Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports System.Linq
Imports MySql.Data.MySqlClient

' =============================================================================
'  AccountantIncomePanelBuilder  —  Screen 2: Income & Expenses
'
'  FIXES APPLIED:
'    1. Row click → AppModal.Show with sale/PO details
'    2. Visible DB error panel instead of silent Debug.WriteLine
'    4. Tab hover state fixed — uses shared _activeTab check, not captured bool
'    5. AddHandler _rowsHost.Resize stacking fixed — RemoveHandler before Add
'    6. Cancelled POs excluded from Expense total and rows
'    7. Pagination added (PAGE_SIZE = 50) for both income and expense lists
' =============================================================================
Public Class AccountantIncomePanelBuilder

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
    Private Shared ReadOnly AccentRed As Color = Theme.Danger
    Private Shared ReadOnly Peso As String = ChrW(8369)

    ' ── PAGING ───────────────────────────────────────────────────────────────
    Private Const PAGE_SIZE As Integer = 50
    Private Shared _currentPage As Integer = 0
    Private Shared _lblPageInfo As Label
    Private Shared _btnPrev As Button
    Private Shared _btnNext As Button

    ' ── DATA MODELS ──────────────────────────────────────────────────────────
    Private Class IncomeRow
        Public SaleNo As String
        Public SaleDate As DateTime
        Public Cashier As String
        Public PayMethod As String
        Public Total As Decimal
    End Class

    ' One delivery received by Inventory (PurchaseCost.Receipts): a purchase
    ' is an expense when the goods arrive, at the accepted units' cost.
    Private Class ExpenseRow
        Public PoNo As String
        Public OrderDate As DateTime          ' the date RECEIVED
        Public Units As Integer
        Public Supplier As String
        Public Status As String
        Public TotalCost As Decimal
    End Class

    ' ── STATE ────────────────────────────────────────────────────────────────
    Private Shared _container As Panel
    Private Shared _activeTab As String = "income"
    Private Shared _loadError As String = ""   ' FIX 2

    Private Shared _incomeRows As New List(Of IncomeRow)
    Private Shared _expenseRows As New List(Of ExpenseRow)
    Private Shared _totalIncome As Decimal
    Private Shared _totalExpenses As Decimal
    ' Money handed back to customers in the period. Sales are recorded gross, so
    ' without this Net Profit ignored refunds entirely.
    Private Shared _totalRefunds As Decimal
    ' Cost of what was SOLD in the period (the Income Statement's rule).
    ' Profit is measured against this, not against purchases received:
    ' received goods go to Inventory and only become cost when sold.
    Private Shared _cogs As Decimal
    ' Drawer pay-outs (operating expenses) and old pay-ins (other income).
    Private Shared _payOuts As Decimal
    Private Shared _payIns As Decimal

    Private Shared _rowsHost As Panel

    ' FIX 5: keep a reference to the reflow handler so we can remove it
    Private Shared _reflowHandler As EventHandler = Nothing

    Private Shared _tabIncome As Button
    Private Shared _tabExpenses As Button

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadIncome(container As Panel,
                                  Optional tab As String = "income")
        _container = container
        _activeTab = tab
        _currentPage = 0
        LoadData()
        Render()
    End Sub

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Sub LoadData()
        _incomeRows.Clear()
        _expenseRows.Clear()
        _totalIncome = 0
        _totalExpenses = 0
        _totalRefunds = 0
        _cogs = 0
        _payOuts = 0 : _payIns = 0
        _loadError = ""   ' FIX 2: reset each load

        Dim dateWhere As String = BuildDateWhere()

        Try
            Using conn = Db.GetConnection()
                conn.Open()

                ' ── Income rows ──
                ' 'Refunded' sales stay in GROSS income: the refund itself is
                ' deducted below, so dropping the sale as well took the same
                ' money off twice (a fully refunded month showed negative income).
                Using cmd As New MySqlCommand(
                    "SELECT s.sale_no, s.sale_datetime, u.full_name, " &
                    "COALESCE(pm.name,'—') AS method, s.total " &
                    "FROM sales s " &
                    "JOIN users u ON s.user_id = u.user_id " &
                    "LEFT JOIN payment_methods pm ON s.method_id = pm.method_id " &
                    "WHERE s.status IN ('Completed','Partially Refunded','Refunded')" & dateWhere &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeSale, "s.sale_id") &
                    " ORDER BY s.sale_datetime DESC", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _incomeRows.Add(New IncomeRow With {
                                .SaleNo = rdr("sale_no").ToString(),
                                .SaleDate = Convert.ToDateTime(rdr("sale_datetime")),
                                .Cashier = rdr("full_name").ToString(),
                                .PayMethod = rdr("method").ToString(),
                                .Total = Convert.ToDecimal(rdr("total"))
                            })
                        End While
                    End Using
                End Using

                ' ── Expense rows: deliveries received in the period ──
                ' A purchase is an expense only once Inventory receives it
                ' (accepted units x PO unit cost, dated when received); a
                ' Draft or Ordered PO costs nothing yet. PurchaseCost.vb.
                ' booksOnly: deliveries deleted in Accountant > Ledger stay out,
                ' as on the Dashboard and in the Income Statement.
                Dim receipts = PurchaseCost.Receipts(conn, AccountantPeriod.FromDate, AccountantPeriod.ToDate, booksOnly:=True)
                For i As Integer = receipts.Count - 1 To 0 Step -1
                    Dim rc = receipts(i)
                    _expenseRows.Add(New ExpenseRow With {
                        .PoNo = rc.PoNo,
                        .OrderDate = rc.ReceivedAt,
                        .Supplier = rc.SupplierName,
                        .Status = rc.PoStatus,
                        .Units = rc.Units,
                        .TotalCost = rc.Value
                    })
                Next

                ' ── Totals ──
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(s.total),0) FROM sales s " &
                    "WHERE s.status IN ('Completed','Partially Refunded','Refunded')" & dateWhere &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeSale, "s.sale_id"), conn)
                    _totalIncome = Convert.ToDecimal(cmd.ExecuteScalar())
                End Using

                ' Received purchase cost - the one rule (PurchaseCost.vb).
                _totalExpenses = PurchaseCost.ReceivedCost(conn, AccountantPeriod.FromDate, AccountantPeriod.ToDate, booksOnly:=True)

                ' Cost of goods sold, less the cost of units returned - the one
                ' rule shared with the Dashboard, Income Statement and Ledger.
                _cogs = AccountantPeriod.CostOfGoodsSold(conn, AccountantPeriod.FromDate, AccountantPeriod.ToDate, booksOnly:=True)
                Dim cash = AccountantPeriod.CashExpenses(conn, AccountantPeriod.FromDate, AccountantPeriod.ToDate, booksOnly:=True)
                _payOuts = cash.PayOuts
                _payIns = cash.PayIns

                ' Refunds for the same period. Sales are stored gross, so money
                ' handed back has to come off the top or Net Profit reports a
                ' store that refunded heavily as having earned just as much.
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(r.total_refund),0) FROM returns r " &
                    "WHERE 1=1" & BuildRefundDateWhere() &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeReturn, "r.return_id"), conn)
                    _totalRefunds = Convert.ToDecimal(cmd.ExecuteScalar())
                End Using

            End Using
        Catch ex As Exception
            ' FIX 2: store error for visible display
            _loadError = "Could not load data: " & ErrorLog.ForUser(ex)
            ErrorLog.Write("AccountantIncome LoadData error", ex)
        End Try
    End Sub

    ' The From / To period shared by the Accountant screens.
    Private Shared Function BuildDateWhere() As String
        Return " AND " & AccountantPeriod.SqlRange("sale_datetime")
    End Function

    ' Same period, against the returns table's own date.
    Private Shared Function BuildRefundDateWhere() As String
        Return " AND " & AccountantPeriod.SqlRange("return_datetime")
    End Function

    Private Shared Function BuildPoDateWhere() As String
        Return " AND " & AccountantPeriod.SqlRange("order_date")
    End Function

    ' =========================================================================
    '  RENDER
    ' =========================================================================
    Private Shared Sub Render()
        _container.SuspendLayout()
        _container.Controls.Clear()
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

        ' FIX 7: pager bar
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
    '  TOP REGION
    ' =========================================================================
    Private Shared Function BuildTopRegion() As Panel
        Const SIDE_PAD As Integer = 24

        Dim region As New Panel With {
            .BackColor = MintBg,
            .AutoSize = False
        }

        ' ── Row 1: Title bar (72px) ─────────────────────────────────────────
        Dim titleBar As New Panel With {
            .Height = 72,
            .Dock = DockStyle.Top,
            .BackColor = Theme.Clear
        }
        Dim lblTitle As New Label With {
            .Text = "Income & Expenses", .UseMnemonic = False,
            .Font = Theme.Bold(28),
            .ForeColor = MintDark,
            .AutoSize = True,
            .Location = New Point(SIDE_PAD, 16)
        }

        titleBar.Controls.Add(lblTitle)

        ' ── Row 2: From / To + Income / Expenses tabs (52px) ────────────────
        Dim pillBar As New Panel With {
            .Height = 52,
            .Dock = DockStyle.Top,
            .BackColor = Theme.Clear
        }

        ' FIX 4: tabs created WITHOUT capturing isActive as a bool —
        '         hover handlers check _activeTab at call time instead
        _tabIncome = MakeTabButton("Income", "income")
        _tabExpenses = MakeTabButton("Purchases received", "expenses")

        AddHandler _tabIncome.Click, Sub() LoadIncome(_container, "income")
        AddHandler _tabExpenses.Click, Sub() LoadIncome(_container, "expenses")

        ' From / To replaces the old Today / This Week / This Month / All Time.
        Dim period As Panel = AccountantPeriod.BuildFields(Sub() LoadIncome(_container, _activeTab))
        period.Location = New Point(SIDE_PAD, 9)

        pillBar.Controls.AddRange({period, _tabIncome, _tabExpenses})

        Dim PositionTabs As Action =
            Sub()
                _tabExpenses.Left = pillBar.Width - _tabExpenses.Width - SIDE_PAD
                _tabExpenses.Top = (pillBar.Height - _tabExpenses.Height) \ 2
                _tabIncome.Left = _tabExpenses.Left - _tabIncome.Width - 6
                _tabIncome.Top = (pillBar.Height - _tabIncome.Height) \ 2
            End Sub

        AddHandler pillBar.Resize, Sub() PositionTabs()

        ' ── Row 3: KPI cards (165px) ─────────────────────────────────────────
        Dim kpiBar As Panel = BuildKpiBar()
        kpiBar.Dock = DockStyle.Top

        region.Controls.Add(kpiBar)
        region.Controls.Add(pillBar)
        region.Controls.Add(titleBar)

        region.Height = 72 + 52 + kpiBar.Height
        Return region
    End Function

    ' =========================================================================
    '  TAB BUTTON FACTORY — FIX 4: no captured isActive bool
    ' =========================================================================
    Private Shared Function MakeTabButton(text As String, tabKey As String) As Button
        Dim isIncome As Boolean = (tabKey = "income")
        Dim activeColor As Color = If(isIncome, MintPrimary, AccentOrange)

        Dim b As New Button With {
            .Text = text,
            .FlatStyle = FlatStyle.Flat,
            .Cursor = Cursors.Hand,
            .Size = New Size(If(tabKey = "income", 110, 160), 32),
            .Margin = New Padding(0)
        }
        b.FlatAppearance.BorderSize = 0

        Dim applyStyle As Action =
            Sub()
                Dim isActive As Boolean = (_activeTab = tabKey)
                If isActive Then
                    b.BackColor = activeColor
                    b.ForeColor = Theme.White
                    b.Font = Theme.Semibold(9.5F)
                Else
                    b.BackColor = Theme.N200
                    b.ForeColor = SubText
                    b.Font = Theme.Regular(9.5F)
                End If
                b.Invalidate()
            End Sub

        applyStyle()

        AddHandler b.Paint,
            Sub(s, e)
                Dim bb = CType(s, Button)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim rect = bb.ClientRectangle
                rect.Inflate(-1, -1)
                Using br As New SolidBrush(bb.BackColor)
                    g.FillRoundedRectangle(br, rect, Theme.RadiusMd)
                End Using
                TextRenderer.DrawText(g, bb.Text, bb.Font, bb.ClientRectangle,
                    bb.ForeColor,
                    TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End Sub

        ' FIX 4: hover checks _activeTab live instead of captured bool
        AddHandler b.MouseEnter,
            Sub()
                If _activeTab <> tabKey Then
                    b.BackColor = Theme.Brand100
                    b.ForeColor = MintDark
                    b.Invalidate()
                End If
            End Sub
        AddHandler b.MouseLeave,
            Sub()
                If _activeTab <> tabKey Then
                    b.BackColor = Theme.N200
                    b.ForeColor = SubText
                    b.Invalidate()
                End If
            End Sub

        Return b
    End Function

    ' =========================================================================
    '  COLUMN HEADER
    ' =========================================================================
    Private Shared Function BuildColHeader() As Panel
        Dim hdr As New Panel With {.Height = Theme.HeaderRowH, .BackColor = Theme.N100}

        Dim labels As Label()
        If _activeTab = "income" Then
            labels = {
                MakeColLabel("RECEIPT #", New Point(24, 13)),
                MakeColLabel("DATE", New Point(0, 13)),
                MakeColLabel("CASHIER", New Point(0, 13)),
                MakeColLabel("METHOD", New Point(0, 13)),
                MakeColLabel("TOTAL", New Point(0, 13), AnchorStyles.Top Or AnchorStyles.Right)
            }
            hdr.Controls.AddRange(labels)
            AddHandler hdr.Resize,
                Sub()
                    Dim w = hdr.Width
                    labels(0).Left = 24
                    labels(1).Left = CInt(w * 0.22)
                    labels(2).Left = CInt(w * 0.38)
                    labels(3).Left = CInt(w * 0.6)
                    labels(4).Left = w - labels(4).Width - 24
                End Sub
        Else
            labels = {
                MakeColLabel("PO NO.", New Point(24, 13)),
                MakeColLabel("RECEIVED", New Point(0, 13)),
                MakeColLabel("SUPPLIER", New Point(0, 13)),
                MakeColLabel("PO STATUS", New Point(0, 13)),
                MakeColLabel("VALUE RECEIVED", New Point(0, 13), AnchorStyles.Top Or AnchorStyles.Right)
            }
            hdr.Controls.AddRange(labels)
            AddHandler hdr.Resize,
                Sub()
                    Dim w = hdr.Width
                    labels(0).Left = 24
                    labels(1).Left = CInt(w * 0.22)
                    labels(2).Left = CInt(w * 0.38)
                    labels(3).Left = CInt(w * 0.62)
                    labels(4).Left = w - labels(4).Width - 24
                End Sub
        End If


        Return hdr
    End Function

    Private Shared Function MakeColLabel(text As String, loc As Point,
                                          Optional anchor As AnchorStyles = AnchorStyles.Top Or AnchorStyles.Left) As Label
        Return PageKit.ColLabel(text)
    End Function
    ' =========================================================================
    '  KPI BAR
    ' =========================================================================
    Private Shared Function BuildKpiBar() As Panel
        Const SIDE_PAD As Integer = 24

        ' Net Profit = income less refunds less the cost of what was sold: the
        ' Income Statement's Net Income. Purchases received are NOT taken off -
        ' they are stock on the shelf (Ledger: Dr Inventory), shown on their
        ' own card. Subtracting them made every restock look like a loss.
        Dim net As Decimal = _totalIncome - _totalRefunds - _cogs - _payOuts + _payIns
        Dim netColor As Color
        Dim netSign As String
        Dim netSub As String

        If net > 0 Then
            netColor = MintDeep
            netSign = "+"
            netSub = If(_payOuts > 0D, "after cost of sales and " & Peso & _payOuts.ToString("N2") & " pay-outs",
                        "Income less cost of what was sold")
        ElseIf net < 0 Then
            netColor = AccentRed
            netSign = "-"
            netSub = If(_payOuts > 0D, "Loss after " & Peso & _payOuts.ToString("N2") & " pay-outs",
                        "Loss: sold below cost")
        Else
            netColor = FaintText
            netSign = ""
            netSub = "Break-even on goods sold"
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

        ' Refunds are shown on the income card rather than as a fourth tile, so
        ' the deduction behind Net Profit is visible without changing the layout.
        Dim incomeSub As String = If(_totalRefunds > 0,
            "Gross sales, less " & Peso & _totalRefunds.ToString("N2") & " refunded",
            "From completed sales")
        Dim c1 = MakeKpiCard("Total Income", Peso & (_totalIncome - _totalRefunds).ToString("N2"), MintPrimary, incomeSub)
        Dim c2 = MakeKpiCard("Cost of Sales", Peso & _cogs.ToString("N2"), AccentOrange, "Cost of the goods sold")
        Dim c3 = MakeKpiCard("Net Profit", netSign & Peso & Math.Abs(net).ToString("N2"), netColor, netSub)
        Dim c4 = MakeKpiCard("Purchases Received", Peso & _totalExpenses.ToString("N2"), Theme.Info,
                             "Stock delivered, added to Inventory")

        c1.Margin = New Padding(0, 0, 6, 0)
        c2.Margin = New Padding(6, 0, 6, 0)
        c3.Margin = New Padding(6, 0, 6, 0)
        c4.Margin = New Padding(6, 0, 0, 0)

        kpiRow.Controls.Add(c1, 0, 0)
        kpiRow.Controls.Add(c2, 1, 0)
        kpiRow.Controls.Add(c3, 2, 0)
        kpiRow.Controls.Add(c4, 3, 0)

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
    '  FIX 7: PAGER BAR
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
                Dim total As Integer = If(_activeTab = "income", _incomeRows.Count, _expenseRows.Count)
                Dim totalPages As Integer = Math.Max(1, CInt(Math.Ceiling(total / PAGE_SIZE)))
                If _currentPage < totalPages - 1 Then
                    _currentPage += 1
                    PopulateRows()
                End If
            End Sub

        bar.Controls.AddRange({_btnPrev, _lblPageInfo, _btnNext})
        wrapper.Controls.Add(bar)
        Return wrapper
    End Function

    Private Shared Sub UpdatePager(totalRows As Integer)
        If _lblPageInfo Is Nothing Then Return
        Dim totalPages As Integer = Math.Max(1, CInt(Math.Ceiling(totalRows / PAGE_SIZE)))
        _lblPageInfo.Text = $"Page {_currentPage + 1} of {totalPages}  ({totalRows} total)"
        _btnPrev.Enabled = (_currentPage > 0)
        _btnNext.Enabled = (_currentPage < totalPages - 1)
        ' Re-layout so button positions recalculate around new label width
        If _lblPageInfo.Parent IsNot Nothing Then
            _lblPageInfo.Parent.PerformLayout()
        End If
    End Sub

    ' =========================================================================
    '  POPULATE ROWS — FIX 2, 5, 7
    ' =========================================================================
    Private Shared Sub PopulateRows()
        _rowsHost.Controls.Clear()

        ' FIX 5: remove previous Resize handler before adding new one
        If _reflowHandler IsNot Nothing Then
            RemoveHandler _rowsHost.Resize, _reflowHandler
            _reflowHandler = Nothing
        End If

        ' FIX 2: show DB error visibly
        If _loadError <> "" Then
            Dim errPanel As New Panel With {
                .Height = 80, .Dock = DockStyle.Top,
                .BackColor = Theme.DangerBg
            }
            Dim errIcon As New Label With {
                .Text = "⚠",
                .Font = Theme.Regular(14),
                .ForeColor = AccentRed, .AutoSize = True,
                .Location = New Point(24, 22), .BackColor = Theme.Clear
            }
            Dim errLbl As New Label With {
                .Text = _loadError,
                .Font = Theme.Regular(10),
                .ForeColor = AccentRed, .AutoSize = True,
                .Location = New Point(50, 26), .BackColor = Theme.Clear
            }
            errPanel.Controls.AddRange({errIcon, errLbl})
            _rowsHost.Controls.Add(errPanel)
            UpdatePager(0)
            Return
        End If

        If _activeTab = "income" Then
            If _incomeRows.Count = 0 Then
                _rowsHost.Controls.Add(BuildEmptyRow("No income records found for this period."))
                UpdatePager(0)
            Else
                Dim pageRows = _incomeRows.Skip(_currentPage * PAGE_SIZE).Take(PAGE_SIZE).ToList()
                Dim y As Integer = 4
                For Each row In pageRows
                    Dim r As Panel = BuildIncomeRow(row, 64)
                    r.Location = New Point(0, y)
                    r.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                    _rowsHost.Controls.Add(r)
                    r.Width = _rowsHost.ClientSize.Width - 4
                    y += 64
                Next
                _reflowHandler = Sub(s, e) ReflowRows(_rowsHost)
                AddHandler _rowsHost.Resize, _reflowHandler
                UpdatePager(_incomeRows.Count)
            End If
        Else
            If _expenseRows.Count = 0 Then
                _rowsHost.Controls.Add(BuildEmptyRow("No goods were received from suppliers in this period."))
                UpdatePager(0)
            Else
                Dim pageRows = _expenseRows.Skip(_currentPage * PAGE_SIZE).Take(PAGE_SIZE).ToList()
                Dim y As Integer = 4
                For Each row In pageRows
                    Dim r As Panel = BuildExpenseRow(row, 64)
                    r.Location = New Point(0, y)
                    r.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                    _rowsHost.Controls.Add(r)
                    r.Width = _rowsHost.ClientSize.Width - 4
                    y += 64
                Next
                _reflowHandler = Sub(s, e) ReflowRows(_rowsHost)
                AddHandler _rowsHost.Resize, _reflowHandler
                UpdatePager(_expenseRows.Count)
            End If
        End If
    End Sub

    ' =========================================================================
    '  INCOME ROW — FIX 1: row click uses AppModal
    ' =========================================================================
    Private Shared Function BuildIncomeRow(row As IncomeRow, height As Integer) As Panel
        Dim p As New BufferedPanel With {
            .Height = height, .BackColor = Theme.Clear, .Cursor = Cursors.Hand
        }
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

        Dim lblNo As New Label With {
    .Text = row.SaleNo, .Font = Theme.Bold(11),
    .ForeColor = MintDark, .AutoSize = True, .BackColor = Theme.Clear
}
        Dim lblDate As New Label With {
            .Text = row.SaleDate.ToString("MMM dd, yyyy"),
            .Font = Theme.Regular(11),
            .ForeColor = SubText, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblCashier As New Label With {
            .Text = row.Cashier, .Font = Theme.Regular(11),
            .ForeColor = SubText, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblMethod As New Label With {
            .Text = row.PayMethod, .Font = Theme.Regular(11),
            .ForeColor = FaintText, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblTotal As New Label With {
            .Text = Peso & row.Total.ToString("N2"),
            .Font = Theme.Bold(12),
            .ForeColor = MintPrimary, .AutoSize = True,
            .BackColor = Theme.Clear,
            .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }

        p.Controls.AddRange({lblNo, lblDate, lblCashier, lblMethod, lblTotal})

        AddHandler p.Resize,
            Sub()
                Dim w = p.Width
                lblNo.Left = 24 : lblNo.Top = (height - lblNo.Height) \ 2
                lblDate.Left = CInt(w * 0.22) : lblDate.Top = (height - lblDate.Height) \ 2
                lblCashier.Left = CInt(w * 0.38) : lblCashier.Top = (height - lblCashier.Height) \ 2
                lblMethod.Left = CInt(w * 0.6) : lblMethod.Top = (height - lblMethod.Height) \ 2
                lblTotal.Left = w - lblTotal.Width - 24 : lblTotal.Top = (height - lblTotal.Height) \ 2
            End Sub

        ' FIX 1: click opens AppModal
        Dim openDetail As Action =
            Sub()
                Dim sb As New System.Text.StringBuilder()
                sb.AppendLine($"Receipt #: {row.SaleNo}")
                sb.AppendLine($"Date     : {row.SaleDate:MMM dd, yyyy  hh:mm tt}")
                sb.AppendLine($"Cashier  : {row.Cashier}")
                sb.AppendLine($"Method   : {row.PayMethod}")
                sb.AppendLine($"Total    : {Peso}{row.Total:N2}")
                AppModal.Show(sb.ToString(),
                              caption:=$"Sale Details — {row.SaleNo}",
                              buttons:=MessageBoxButtons.OK,
                              icon:=MessageBoxIcon.Information)
            End Sub

        AddHandler p.Click, Sub() openDetail()
        For Each ctrl As Control In p.Controls
            AddHandler ctrl.Click, Sub() openDetail()
        Next

        PropagateHover(p)
        Return p
    End Function

    ' =========================================================================
    '  EXPENSE ROW — FIX 1: row click uses AppModal
    ' =========================================================================
    Private Shared Function BuildExpenseRow(row As ExpenseRow, height As Integer) As Panel
        Dim p As New BufferedPanel With {
            .Height = height, .BackColor = Theme.Clear, .Cursor = Cursors.Hand
        }
        AddHandler p.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                If TypeOf p.Tag Is Boolean AndAlso CBool(p.Tag) Then
                    Dim rect As New Rectangle(8, 3, p.Width - 16, p.Height - 6)
                    Using path As GraphicsPath = RoundRect(rect, Theme.RadiusMd)
                        Using b As New SolidBrush(Theme.WarningBg)
                            e.Graphics.FillPath(b, path)
                        End Using
                    End Using
                End If
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 20, p.Height - 1, p.Width - 20, p.Height - 1)
                End Using
            End Sub

        Dim lblPo As New Label With {
            .Text = row.PoNo, .Font = Theme.Bold(11),
            .ForeColor = MintDark, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblDate As New Label With {
            .Text = row.OrderDate.ToString("MMM dd, yyyy"),
            .Font = Theme.Regular(11),
            .ForeColor = SubText, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblSupplier As New Label With {
            .Text = row.Supplier, .Font = Theme.Regular(11),
            .ForeColor = SubText, .AutoSize = True, .BackColor = Theme.Clear
        }

        Dim badgeColors = GetPoBadge(row.Status)
        Dim badge As New Label With {
            .Text = row.Status,
            .Font = Theme.Bold(9),
            .ForeColor = badgeColors.fore,
            .BackColor = badgeColors.back,
            .AutoSize = True,
            .Padding = New Padding(10, 4, 10, 4)
        }
        RoundLabel(badge, Theme.RadiusMd)

        Dim lblAmount As New Label With {
            .Text = Peso & row.TotalCost.ToString("N2"),
            .Font = Theme.Bold(12),
            .ForeColor = AccentOrange, .AutoSize = True,
            .BackColor = Theme.Clear,
            .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }

        p.Controls.AddRange({lblPo, lblDate, lblSupplier, badge, lblAmount})

        AddHandler p.Resize,
            Sub()
                Dim w = p.Width
                lblPo.Left = 24 : lblPo.Top = (height - lblPo.Height) \ 2
                lblDate.Left = CInt(w * 0.22) : lblDate.Top = (height - lblDate.Height) \ 2
                lblSupplier.Left = CInt(w * 0.38) : lblSupplier.Top = (height - lblSupplier.Height) \ 2
                badge.Left = CInt(w * 0.62) : badge.Top = (height - badge.Height) \ 2
                lblAmount.Left = w - lblAmount.Width - 24 : lblAmount.Top = (height - lblAmount.Height) \ 2
            End Sub

        ' FIX 1: click opens AppModal
        Dim openDetail As Action =
            Sub()
                Dim sb As New System.Text.StringBuilder()
                sb.AppendLine($"PO No.     : {row.PoNo}")
                sb.AppendLine($"Received   : {row.OrderDate:MMM dd, yyyy  h:mm tt}")
                sb.AppendLine($"Supplier   : {row.Supplier}")
                sb.AppendLine($"Units      : {row.Units:N0} accepted")
                sb.AppendLine($"PO status  : {row.Status}")
                sb.AppendLine($"Cost       : {Peso}{row.TotalCost:N2}")
                AppModal.Show(sb.ToString(),
                              caption:=$"Delivery — {row.PoNo}",
                              buttons:=MessageBoxButtons.OK,
                              icon:=MessageBoxIcon.Information)
            End Sub

        AddHandler p.Click, Sub() openDetail()
        For Each ctrl As Control In p.Controls
            AddHandler ctrl.Click, Sub() openDetail()
        Next

        PropagateHover(p)
        Return p
    End Function

    ' =========================================================================
    '  SHARED HELPERS
    ' =========================================================================
    Private Shared Function GetPoBadge(status As String) As (fore As Color, back As Color)
        Select Case status
            Case "Draft" : Return (Theme.N500, Theme.N100)
            Case "Ordered" : Return (AccentOrange, Theme.WarningBg)
            Case "Partially Received" : Return (Theme.Info, Theme.InfoBg)
            Case "Received" : Return (MintDeep, Theme.Brand100)
            Case "Cancelled" : Return (AccentRed, Theme.DangerBg)
            Case Else : Return (SubText, Theme.N100)
        End Select
    End Function

    Private Shared Function BuildEmptyRow(message As String) As Panel
        Return PageKit.EmptyHost(message, Icons.Calculator)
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