Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports System.Linq
Imports MySql.Data.MySqlClient

Public Class AccountantLedgerPanelBuilder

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

    Private Shared ReadOnly BadgePOS As (fore As Color, back As Color) =
        (Theme.Brand700, Theme.Brand100)
    Private Shared ReadOnly BadgeCash As (fore As Color, back As Color) =
        (Theme.WarningText, Theme.CautionBg)
    Private Shared ReadOnly BadgeProcurement As (fore As Color, back As Color) =
        (Theme.Info, Theme.InfoBg)


    Private Const TAB_JOURNAL As String = "journal"
    Private Const TAB_LEDGER As String = "ledger"

    Private Shared ReadOnly AccountOrder() As String = {
        "Cash", "Sales Revenue", "Output Tax", "Sales Returns", "Inventory",
        "Input Tax", "Accounts Payable", "COS", "Expense", "Other Income", "Bank"
    }

    ' Accounts whose balance is normally on the credit side. All others
    ' normally carry a debit balance.
    Private Shared ReadOnly CreditNormal As New HashSet(Of String) From {
        "Sales Revenue", "Output Tax", "Accounts Payable", "Other Income"}

    ' A balance (debits less credits) as an accountant reads it: the amount
    ' with its side, "₱11,375.01 Cr". normal = False when it sits on the
    ' opposite side from the account's usual one; only those show in red.
    Friend Shared Function BalanceText(account As String, net As Decimal) As (text As String, normal As Boolean)
        If net = 0D Then Return (Peso & "0.00", True)
        Dim isCredit As Boolean = net < 0D
        Return (Peso & Math.Abs(net).ToString("N2") & If(isCredit, " Cr", " Dr"),
                isCredit = CreditNormal.Contains(account))
    End Function

    ' General Ledger column positions, as shares of the width (header + rows).
    Private Const GL_REF As Double = 0.16
    Private Const GL_TXN As Double = 0.35
    Private Const GL_DR As Double = 0.5
    Private Const GL_CR As Double = 0.65
    Private Const GL_BAL As Double = 0.8

    Private Class LedgerLine
        Public Account As String
        Public Debit As Decimal = 0
        Public Credit As Decimal = 0
    End Class

    Private Class LedgerTxn
        Public TxnDate As DateTime
        Public Ref As String
        Public SourceKey As String
        Public SourceLabel As String
        Public Lines As New List(Of LedgerLine)
        ' What the entry was generated from (LedgerExclusions.Type* + id), so
        ' the whole entry can be deleted from the books and restored.
        Public SourceType As String
        Public SourceId As Integer
        Public Excluded As Boolean
    End Class

    Private Class FlatLine
        Public TxnDate As DateTime
        Public Ref As String
        Public SourceKey As String
        Public SourceLabel As String
        Public Debit As Decimal
        Public Credit As Decimal
    End Class

    Private Shared _container As Panel
    Private Shared _contentArea As Panel
    Private Shared _activeMainTab As String = TAB_JOURNAL
    Private Shared _sourceFilter As String = "all"
    Private Shared _kpiPanels(3) As Panel
    Private Shared _mainTabButtons(1) As Button

    Private Shared _allTxns As New List(Of LedgerTxn)
    ' True: Journal Entries lists the DELETED entries (with Restore) instead.
    Private Shared _showExcluded As Boolean = False
    Private Shared _visibleTxns As New List(Of LedgerTxn)

    Private Shared _scrollHost As Panel
    Private Shared _reflowAttached As Boolean = False

    Private Shared _visibleHandler As EventHandler = Nothing

    Private Const PAGE_SIZE As Integer = 50
    Private Shared _currentPage As Integer = 0
    Private Shared _lblPageInfo As Label
    Private Shared _btnPrev As Button
    Private Shared _btnNext As Button

    ' showDeleted opens straight on "Deleted entries" (the Dashboard's
    ' waiting tile), for those who may restore them and when there are any.
    Public Shared Sub LoadLedger(container As Panel,
                                 Optional mainTab As String = TAB_JOURNAL,
                                 Optional showDeleted As Boolean = False)
        _container = container
        _activeMainTab = If(mainTab = TAB_LEDGER, TAB_LEDGER, TAB_JOURNAL)
        _sourceFilter = "all"
        _showExcluded = showDeleted AndAlso _activeMainTab = TAB_JOURNAL AndAlso Permissions.Can(Permissions.EditLedger)
        _reflowAttached = False
        _currentPage = 0

        LoadData()
        If _showExcluded AndAlso Not _allTxns.Any(Function(x) x.Excluded) Then
            _showExcluded = False
            ApplyFilters()
        End If
        Render()
    End Sub

    Private Shared Sub LoadData()
        _allTxns.Clear()

        ' Cost of each sale and each return, by the one COGS rule in
        ' AccountantPeriod (captured line cost, else average purchase cost).
        Dim saleCost As New Dictionary(Of Integer, Decimal)
        Dim returnCost As New Dictionary(Of Integer, Decimal)

        Try
            Using conn = Db.GetConnection()
                conn.Open()

                LoadLineCosts(conn, saleCost, returnCost)
                LoadSalesTxns(conn, saleCost)
                LoadReturnTxns(conn, returnCost)
                LoadPurchaseOrderTxns(conn)
                LoadCashMovementTxns(conn)

                ' Entries the accountant deleted from the books stay loaded
                ' (for the Deleted entries view) but are flagged.
                Dim excluded = LedgerExclusions.LoadKeys(conn)
                For Each t In _allTxns
                    t.Excluded = t.SourceType IsNot Nothing AndAlso
                                 excluded.Contains(LedgerExclusions.KeyOf(t.SourceType, t.SourceId))
                Next
            End Using
        Catch ex As Exception
            ErrorLog.Write("Ledger LoadData connection error", ex)
        End Try

        _allTxns.Sort(Function(a, b) b.TxnDate.CompareTo(a.TxnDate))
        ApplyFilters()
    End Sub

    Private Shared Sub LoadLineCosts(conn As MySqlConnection,
                                     saleCost As Dictionary(Of Integer, Decimal),
                                     returnCost As Dictionary(Of Integer, Decimal))
        Try
            Using cmd As New MySqlCommand(
                "SELECT si.sale_id, SUM(si.qty * " & AccountantPeriod.SaleLineCostSql & ") AS cost " &
                "FROM sale_items si " & AccountantPeriod.AvgCostJoinSql & "GROUP BY si.sale_id", conn)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        saleCost(Convert.ToInt32(rdr("sale_id"))) =
                            If(IsDBNull(rdr("cost")), 0D, Convert.ToDecimal(rdr("cost")))
                    End While
                End Using
            End Using
            Using cmd As New MySqlCommand(
                "SELECT ri.return_id, SUM(ri.qty_returned * " & AccountantPeriod.SaleLineCostSql & ") AS cost " &
                "FROM return_items ri JOIN sale_items si ON si.sale_item_id = ri.sale_item_id " &
                AccountantPeriod.AvgCostJoinSql & "GROUP BY ri.return_id", conn)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        returnCost(Convert.ToInt32(rdr("return_id"))) =
                            If(IsDBNull(rdr("cost")), 0D, Convert.ToDecimal(rdr("cost")))
                    End While
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("Ledger LoadLineCosts error", ex)
        End Try
    End Sub

    Private Shared Sub LoadSalesTxns(conn As MySqlConnection, saleCost As Dictionary(Of Integer, Decimal))
        Try
            Using cmd As New MySqlCommand(
                "SELECT s.sale_id, s.sale_no, s.sale_datetime, s.total, s.vat_amount " &
                "FROM sales s WHERE s.status IN " & AccountantPeriod.RevenueStatusesSql & " " &
                BuildDateWhereCol("s.sale_datetime").Replace("WHERE ", "AND "), conn)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        If IsDBNull(rdr("sale_datetime")) Then Continue While

                        Dim saleId As Integer = Convert.ToInt32(rdr("sale_id"))
                        Dim total As Decimal = Convert.ToDecimal(rdr("total"))
                        Dim vat As Decimal = Convert.ToDecimal(rdr("vat_amount"))
                        ' Back VAT out of the VAT-inclusive total when the stored
                        ' amount is missing/zero (older seeded sales).
                        If vat <= 0D AndAlso total > 0D Then
                            vat = StoreSettings.ExtractInclusiveVat(total)
                        End If

                        Dim txn As New LedgerTxn With {
                            .TxnDate = Convert.ToDateTime(rdr("sale_datetime")),
                            .Ref = rdr("sale_no").ToString(),
                            .SourceKey = "POS",
                            .SourceLabel = "Sale",
                            .SourceType = LedgerExclusions.TypeSale,
                            .SourceId = saleId
                        }

                        Dim revenue As Decimal = total - vat
                        Dim cogs As Decimal = 0D
                        saleCost.TryGetValue(saleId, cogs)

                        txn.Lines.Add(New LedgerLine With {.Account = "Cash", .Debit = total})
                        txn.Lines.Add(New LedgerLine With {.Account = "Sales Revenue", .Credit = revenue})
                        txn.Lines.Add(New LedgerLine With {.Account = "Output Tax", .Credit = vat})
                        If cogs <> 0D Then
                            txn.Lines.Add(New LedgerLine With {.Account = "COS", .Debit = cogs})
                            txn.Lines.Add(New LedgerLine With {.Account = "Inventory", .Credit = cogs})
                        End If

                        _allTxns.Add(txn)
                    End While
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("Ledger LoadSalesTxns error", ex)
        End Try
    End Sub

    ' Output Tax inside each refund, by return_id: the refund's share of the
    ' VAT its sale posted. Worked out on the running total of the sale's
    ' refunds, so centavo rounding never builds up and a fully returned sale
    ' takes back exactly the Output Tax it posted. Every return is read, not
    ' just the period's, because an earlier one affects the running total.
    Friend Shared Function ReturnVat(conn As MySqlConnection) As Dictionary(Of Integer, Decimal)
        Dim result As New Dictionary(Of Integer, Decimal)
        Dim curSale As Integer = -1
        Dim refunded As Decimal = 0D, taken As Decimal = 0D
        Using cmd As New MySqlCommand(
            "SELECT r.return_id, r.sale_id, r.total_refund, s.total, s.vat_amount " &
            "FROM returns r JOIN sales s ON s.sale_id = r.sale_id " &
            "ORDER BY r.sale_id, r.return_datetime, r.return_id", conn)
            Using rdr = cmd.ExecuteReader()
                While rdr.Read()
                    Dim saleId As Integer = Convert.ToInt32(rdr("sale_id"))
                    If saleId <> curSale Then
                        curSale = saleId : refunded = 0D : taken = 0D
                    End If
                    Dim total As Decimal = Convert.ToDecimal(rdr("total"))
                    Dim vat As Decimal = Convert.ToDecimal(rdr("vat_amount"))
                    ' Same fallback as the sale's own entry (LoadSalesTxns).
                    If vat <= 0D AndAlso total > 0D Then vat = StoreSettings.ExtractInclusiveVat(total)

                    refunded += Convert.ToDecimal(rdr("total_refund"))
                    Dim upToNow As Decimal = 0D
                    If total > 0D Then
                        upToNow = Math.Round(vat * Math.Min(refunded, total) / total, 2, MidpointRounding.AwayFromZero)
                    End If
                    result(Convert.ToInt32(rdr("return_id"))) = upToNow - taken
                    taken = upToNow
                End While
            End Using
        End Using
        Return result
    End Function

    ' A return reverses its sale: Dr Sales Returns (net) + Dr Output Tax /
    ' Cr Cash (what was paid back), and the goods' cost moves from COS back to
    ' Inventory.
    Private Shared Sub LoadReturnTxns(conn As MySqlConnection, returnCost As Dictionary(Of Integer, Decimal))
        Try
            Dim returnTax = ReturnVat(conn)
            Using cmd As New MySqlCommand(
                "SELECT rt.return_id, rt.return_no, rt.return_datetime, rt.total_refund " &
                "FROM returns rt " & BuildDateWhereCol("rt.return_datetime"), conn)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        If IsDBNull(rdr("return_datetime")) Then Continue While

                        Dim refund As Decimal = Convert.ToDecimal(rdr("total_refund"))
                        Dim txn As New LedgerTxn With {
                            .TxnDate = Convert.ToDateTime(rdr("return_datetime")),
                            .Ref = rdr("return_no").ToString(),
                            .SourceKey = "POS",
                            .SourceLabel = "Return",
                            .SourceType = LedgerExclusions.TypeReturn,
                            .SourceId = Convert.ToInt32(rdr("return_id"))
                        }
                        Dim tax As Decimal = 0D
                        returnTax.TryGetValue(txn.SourceId, tax)
                        txn.Lines.Add(New LedgerLine With {.Account = "Sales Returns", .Debit = refund - tax})
                        If tax <> 0D Then
                            txn.Lines.Add(New LedgerLine With {.Account = "Output Tax", .Debit = tax})
                        End If
                        txn.Lines.Add(New LedgerLine With {.Account = "Cash", .Credit = refund})
                        ' The returned units go back on the shelf: their cost leaves COGS.
                        Dim cost As Decimal = 0D
                        returnCost.TryGetValue(Convert.ToInt32(rdr("return_id")), cost)
                        If cost <> 0D Then
                            txn.Lines.Add(New LedgerLine With {.Account = "Inventory", .Debit = cost})
                            txn.Lines.Add(New LedgerLine With {.Account = "COS", .Credit = cost})
                        End If
                        _allTxns.Add(txn)
                    End While
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("Ledger LoadReturnTxns error", ex)
        End Try
    End Sub

    ' One journal entry per DELIVERY Inventory received (PurchaseCost.Receipts):
    '   Dr Inventory (net) + Dr Input VAT / Cr Accounts Payable (gross)
    ' for the accepted units at the PO unit cost, dated when received. This
    ' used to post the whole PO total once, on received_at - so a partial
    ' delivery posted nothing, and units sent back or never delivered were
    ' posted anyway.
    Private Shared Sub LoadPurchaseOrderTxns(conn As MySqlConnection)
        Try
            For Each rc In PurchaseCost.Receipts(conn, AccountantPeriod.FromDate, AccountantPeriod.ToDate)
                ' Supplier prices are VAT-inclusive: split into net inventory
                ' cost + recoverable Input VAT at the store's rate.
                Dim parts = PurchaseCost.Split(rc.Value)
                Dim txn As New LedgerTxn With {
                    .TxnDate = rc.ReceivedAt,
                    .Ref = rc.PoNo,
                    .SourceKey = "Procurement",
                    .SourceLabel = "Goods Received",
                    .SourceType = LedgerExclusions.TypeReceipt,
                    .SourceId = rc.FirstMovementId
                }
                txn.Lines.Add(New LedgerLine With {.Account = "Inventory", .Debit = parts.Net})
                txn.Lines.Add(New LedgerLine With {.Account = "Input Tax", .Debit = parts.Vat})
                txn.Lines.Add(New LedgerLine With {.Account = "Accounts Payable", .Credit = rc.Value})
                _allTxns.Add(txn)
            Next
        Catch ex As Exception
            ErrorLog.Write("Ledger LoadPurchaseOrderTxns error", ex)
        End Try
    End Sub

    Private Shared Sub LoadCashMovementTxns(conn As MySqlConnection)
        Try
            Using cmd As New MySqlCommand(
                "SELECT cm.movement_id, cm.movement_type, cm.created_at, cm.amount " &
                "FROM cash_movements cm " & BuildDateWhereCol("cm.created_at"), conn)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        If IsDBNull(rdr("created_at")) Then Continue While

                        Dim amt As Decimal = Convert.ToDecimal(rdr("amount"))
                        Dim mtype As String = rdr("movement_type").ToString()
                        Dim txn As New LedgerTxn With {
                            .TxnDate = Convert.ToDateTime(rdr("created_at")),
                            .Ref = "CM-" & rdr("movement_id").ToString(),
                            .SourceKey = "Cash",
                            .SourceLabel = "Cash " & ChrW(183) & " " & mtype,
                            .SourceType = LedgerExclusions.TypeCash,
                            .SourceId = Convert.ToInt32(rdr("movement_id"))
                        }

                        Select Case mtype
                            Case "PayIn"
                                txn.Lines.Add(New LedgerLine With {.Account = "Cash", .Debit = amt})
                                txn.Lines.Add(New LedgerLine With {.Account = "Other Income", .Credit = amt})
                            Case "PayOut"
                                txn.Lines.Add(New LedgerLine With {.Account = "Expense", .Debit = amt})
                                txn.Lines.Add(New LedgerLine With {.Account = "Cash", .Credit = amt})
                            Case "Drop"
                                txn.Lines.Add(New LedgerLine With {.Account = "Bank", .Debit = amt})
                                txn.Lines.Add(New LedgerLine With {.Account = "Cash", .Credit = amt})
                            Case "Refund"
                                txn.Lines.Add(New LedgerLine With {.Account = "Sales Returns", .Debit = amt})
                                txn.Lines.Add(New LedgerLine With {.Account = "Cash", .Credit = amt})
                            Case Else
                                Continue While
                        End Select

                        _allTxns.Add(txn)
                    End While
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("Ledger LoadCashMovementTxns error", ex)
        End Try
    End Sub

    ' =====================================================================
    '  TRIAL BALANCE (public) — account-level debit/credit totals for an
    '  explicit date range, posted with the SAME rules as the journal above,
    '  so Reports' Trial Balance always reconciles with this ledger.
    ' =====================================================================
    Public Shared Function GetTrialBalance(fromDate As DateTime, toDate As DateTime) _
            As List(Of (Account As String, Debit As Decimal, Credit As Decimal))

        Dim drTotals As New Dictionary(Of String, Decimal)
        Dim crTotals As New Dictionary(Of String, Decimal)
        For Each a In AccountOrder
            drTotals(a) = 0D : crTotals(a) = 0D
        Next

        Dim postDr = Sub(acct As String, amt As Decimal)
                         If Not drTotals.ContainsKey(acct) Then drTotals(acct) = 0D : crTotals(acct) = 0D
                         drTotals(acct) += amt
                     End Sub
        Dim postCr = Sub(acct As String, amt As Decimal)
                         If Not crTotals.ContainsKey(acct) Then drTotals(acct) = 0D : crTotals(acct) = 0D
                         crTotals(acct) += amt
                     End Sub

        Dim fromVal As DateTime = fromDate.Date
        Dim toVal As DateTime = toDate.Date.AddDays(1).AddSeconds(-1)

        Try
            Using conn = Db.GetConnection()
                conn.Open()

                ' ── SALES: Dr Cash / Cr Sales Revenue (net) / Cr Output VAT ──
                ' 'Partially Refunded' counts as a sale: the original revenue
                ' stands and the refund is posted separately under Sales Returns
                ' below. Filtering to 'Completed' alone dropped the revenue while
                ' still deducting the refund, so the books did not balance.
                ' The same holds for a fully 'Refunded' sale: the sale is posted
                ' here and its return is posted below as Sales Returns.
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(total),0) AS t, " &
                    "COALESCE(SUM(CASE WHEN vat_amount <= 0 THEN ROUND(total*12/112,2) ELSE vat_amount END),0) AS v " &
                    "FROM sales s WHERE status IN ('Completed','Partially Refunded','Refunded') AND sale_datetime BETWEEN @from AND @to" &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeSale, "s.sale_id"), conn)
                    cmd.Parameters.AddWithValue("@from", fromVal)
                    cmd.Parameters.AddWithValue("@to", toVal)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            Dim t As Decimal = Convert.ToDecimal(rdr("t"))
                            Dim v As Decimal = Convert.ToDecimal(rdr("v"))
                            postDr("Cash", t)
                            postCr("Sales Revenue", t - v)
                            postCr("Output Tax", v)
                        End If
                    End Using
                End Using

                ' ── COGS: Dr COGS / Cr Inventory (cost of items SOLD) ──
                ' Net of returned units (they go back to Inventory), the one rule
                ' shared with the Dashboard and the Income Statement.
                Dim periodCogs As Decimal = AccountantPeriod.CostOfGoodsSold(conn, fromDate, toDate, booksOnly:=True)
                postDr("COS", periodCogs)
                postCr("Inventory", periodCogs)

                ' ── RETURNS: Dr Sales Returns (net) + Dr Output Tax / Cr Cash ──
                ' The same tax split as the journal (ReturnVat).
                Dim returnTax = ReturnVat(conn)
                Using cmd As New MySqlCommand(
                    "SELECT r.return_id, r.total_refund FROM returns r " &
                    "WHERE return_datetime BETWEEN @from AND @to" &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeReturn, "r.return_id"), conn)
                    cmd.Parameters.AddWithValue("@from", fromVal)
                    cmd.Parameters.AddWithValue("@to", toVal)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim refund As Decimal = Convert.ToDecimal(rdr("total_refund"))
                            Dim tax As Decimal = 0D
                            returnTax.TryGetValue(Convert.ToInt32(rdr("return_id")), tax)
                            postDr("Sales Returns", refund - tax)
                            postDr("Output Tax", tax)
                            postCr("Cash", refund)
                        End While
                    End Using
                End Using

                ' ── GOODS RECEIVED: Dr Inventory (net) + Dr Input VAT / Cr AP ──
                ' Per delivery, the same entries as the journal (PurchaseCost).
                For Each rc In PurchaseCost.Receipts(conn, fromDate, toDate, booksOnly:=True)
                    Dim parts = PurchaseCost.Split(rc.Value)
                    postDr("Inventory", parts.Net)
                    postDr("Input Tax", parts.Vat)
                    postCr("Accounts Payable", rc.Value)
                Next

                ' ── CASH MOVEMENTS ──
                Using cmd As New MySqlCommand(
                    "SELECT movement_type, COALESCE(SUM(amount),0) AS amt FROM cash_movements cm " &
                    "WHERE created_at BETWEEN @from AND @to" &
                    LedgerExclusions.AndNotExcluded(conn, LedgerExclusions.TypeCash, "cm.movement_id") &
                    " GROUP BY movement_type", conn)
                    cmd.Parameters.AddWithValue("@from", fromVal)
                    cmd.Parameters.AddWithValue("@to", toVal)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim amt As Decimal = Convert.ToDecimal(rdr("amt"))
                            Select Case rdr("movement_type").ToString()
                                Case "PayIn" : postDr("Cash", amt) : postCr("Other Income", amt)
                                Case "PayOut" : postDr("Expense", amt) : postCr("Cash", amt)
                                Case "Drop" : postDr("Bank", amt) : postCr("Cash", amt)
                                Case "Refund" : postDr("Sales Returns", amt) : postCr("Cash", amt)
                            End Select
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("GetTrialBalance error", ex)
        End Try

        ' Net each account into its normal-balance column.
        Dim ordered As New List(Of String)(AccountOrder)
        For Each acct In drTotals.Keys
            If Not ordered.Contains(acct) Then ordered.Add(acct)
        Next

        Dim result As New List(Of (Account As String, Debit As Decimal, Credit As Decimal))
        For Each acct In ordered
            Dim net As Decimal = drTotals(acct) - crTotals(acct)
            If net = 0D Then Continue For
            If net > 0D Then
                result.Add((acct, net, 0D))
            Else
                result.Add((acct, 0D, -net))
            End If
        Next
        Return result
    End Function

    ' The From / To period shared by the Accountant screens.
    Private Shared Function BuildDateWhereCol(col As String) As String
        Return "WHERE " & AccountantPeriod.SqlRange(col) & " "
    End Function

    Private Shared Sub ApplyFilters()
        _visibleTxns.Clear()
        For Each t In _allTxns
            ' Deleted entries are out of the books; the Deleted entries view
            ' shows only them.
            If t.Excluded <> _showExcluded Then Continue For
            If _sourceFilter <> "all" AndAlso t.SourceKey <> _sourceFilter Then Continue For
            _visibleTxns.Add(t)
        Next
    End Sub

    Private Shared Sub Render()
        _container.SuspendLayout()
        _container.Controls.Clear()
        _container.BackColor = MintBg

        _contentArea = New Panel With {
    .Dock = DockStyle.Fill,
    .BackColor = MintBg,
    .Padding = New Padding(24, 16, 24, 16)
}

        ' TitleBar -> TabRow (Journal / General Ledger tabs + From / To) -> KpiBar.
        Dim titleBar As Panel = BuildTitleBar()
        titleBar.Dock = DockStyle.Top
        titleBar.Height = 72

        Dim tabRow As Panel = BuildMainTabRow()
        tabRow.Dock = DockStyle.Top
        tabRow.Height = 56

        Dim kpiBar As Panel = BuildKpiBar()
        kpiBar.Dock = DockStyle.Top
        kpiBar.Height = 165 - Theme.KpiSaved

        Dim topRegion As New Panel With {
            .BackColor = MintBg,
            .AutoSize = False,
            .Dock = DockStyle.Top,
            .Height = 72 + 56 + 165 - Theme.KpiSaved
        }

        ' Add order: later-added docks closer to the parent edge (topmost),
        ' so kpiBar first, titleBar last gives Title -> Tabs -> KPI
        ' top-to-bottom.
        topRegion.Controls.Add(kpiBar)
        topRegion.Controls.Add(tabRow)
        topRegion.Controls.Add(titleBar)

        _container.Controls.Add(_contentArea)
        _container.Controls.Add(topRegion)

        _container.ResumeLayout()

        If _visibleHandler IsNot Nothing Then
            RemoveHandler _container.VisibleChanged, _visibleHandler
            _visibleHandler = Nothing
        End If

        If _container.Visible Then
            RenderTabContent()
        Else
            _visibleHandler = Sub(s, e)
                                  If _container.Visible Then
                                      RenderTabContent()
                                      RemoveHandler _container.VisibleChanged, _visibleHandler
                                      _visibleHandler = Nothing
                                  End If
                              End Sub
            AddHandler _container.VisibleChanged, _visibleHandler
            RenderTabContent()
        End If
    End Sub

    Private Shared Function BuildTitleBar() As Panel
        Const SIDE_PAD As Integer = 24

        Dim titleBar As New Panel With {
            .Height = 72,
            .Dock = DockStyle.Top,
            .BackColor = Theme.Clear
        }

        Dim lblTitle As New Label With {
            .Text = "Ledger",
            .Font = Theme.Bold(28),
            .ForeColor = MintDark,
            .AutoSize = True,
            .Location = New Point(SIDE_PAD, 16)
        }

        titleBar.Controls.Add(lblTitle)

        ' Deleted entries: only on Journal Entries, for those who may restore
        ' them, and only when there is something to see (or we are in it).
        Dim deletedN As Integer = _allTxns.Where(Function(t) t.Excluded).Count()
        If _activeMainTab = TAB_JOURNAL AndAlso Permissions.Can(Permissions.EditLedger) AndAlso
           (deletedN > 0 OrElse _showExcluded) Then
            Dim btnDeleted As AppButton = AppButton.Create(
                If(_showExcluded, "Back to Journal Entries", "Deleted entries (" & deletedN & ")"),
                If(_showExcluded, ButtonVariant.Secondary, ButtonVariant.Ghost), Icons.History,
                Sub()
                    _showExcluded = Not _showExcluded
                    _sourceFilter = "all"
                    _currentPage = 0
                    ApplyFilters()
                    Render()
                End Sub)
            btnDeleted.Anchor = AnchorStyles.Top Or AnchorStyles.Right
            titleBar.Controls.Add(btnDeleted)
            Dim place As Action = Sub() btnDeleted.Location = New Point(
                Math.Max(lblTitle.Right + 16, titleBar.Width - SIDE_PAD - btnDeleted.Width),
                (titleBar.Height - btnDeleted.Height) \ 2)
            AddHandler titleBar.Resize, Sub() place()
            place()
        End If

        If _showExcluded Then lblTitle.Text = "Ledger " & ChrW(183) & " Deleted entries"

        Return titleBar
    End Function

    Private Shared Function BuildMainTabRow() As Panel
        Const SIDE_PAD As Integer = 24

        Dim bar As New Panel With {
            .BackColor = Theme.Clear,
            .Height = 56
        }

        Dim tabs() As (key As String, label As String) = {
            (TAB_JOURNAL, "Journal Entries"),
            (TAB_LEDGER, "General Ledger")
        }

        Dim host As New FlowLayoutPanel With {
            .FlowDirection = FlowDirection.LeftToRight,
            .AutoSize = True,
            .BackColor = Theme.Clear,
            .WrapContents = False,
            .Location = New Point(SIDE_PAD, 11)
        }

        For tabIdx As Integer = 0 To tabs.Length - 1
            Dim capKey As String = tabs(tabIdx).key
            Dim capLabel As String = tabs(tabIdx).label
            Dim isActive As Boolean = (_activeMainTab = capKey)

            Dim b As New Button With {
                .Text = capLabel,
                .FlatStyle = FlatStyle.Flat,
                .Cursor = Cursors.Hand,
                .Size = New Size(148, 36),
                .Margin = New Padding(0, 0, 8, 0),
                .Tag = capKey
            }
            b.FlatAppearance.BorderSize = 0

            Dim applyTabStyle As Action(Of Boolean) =
                Sub(active As Boolean)
                    If active Then
                        b.BackColor = MintPrimary
                        b.ForeColor = Theme.White
                        b.Font = Theme.SemiboldBold(9.5F)
                    Else
                        b.BackColor = Theme.N200
                        b.ForeColor = SubText
                        b.Font = Theme.Regular(9.5F)
                    End If
                    b.Invalidate()
                End Sub
            applyTabStyle(isActive)

            AddHandler b.Paint,
                Sub(s, e)
                    Dim bb = CType(s, Button)
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                    Dim rect = bb.ClientRectangle : rect.Inflate(-1, -1)
                    Using br As New SolidBrush(bb.BackColor)
                        e.Graphics.FillRoundedRectangle(br, rect, Theme.RadiusMd)
                    End Using
                    TextRenderer.DrawText(e.Graphics, bb.Text, bb.Font,
                        bb.ClientRectangle, bb.ForeColor,
                        TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
                End Sub

            AddHandler b.MouseEnter,
                Sub()
                    If capKey <> _activeMainTab Then
                        b.BackColor = Theme.Brand100
                        b.ForeColor = MintDark
                        b.Invalidate()
                    End If
                End Sub
            AddHandler b.MouseLeave,
                Sub()
                    If capKey <> _activeMainTab Then
                        b.BackColor = Theme.N200
                        b.ForeColor = SubText
                        b.Invalidate()
                    End If
                End Sub

            AddHandler b.Click,
                Sub()
                    If _activeMainTab = capKey Then Return
                    _activeMainTab = capKey
                    For Each btn2 As Button In _mainTabButtons
                        If btn2 Is Nothing Then Continue For
                        Dim nowActive As Boolean = (CStr(btn2.Tag) = _activeMainTab)
                        If nowActive Then
                            btn2.BackColor = MintPrimary
                            btn2.ForeColor = Theme.White
                            btn2.Font = Theme.SemiboldBold(9.5F)
                        Else
                            btn2.BackColor = Theme.N200
                            btn2.ForeColor = SubText
                            btn2.Font = Theme.Regular(9.5F)
                        End If
                        btn2.Invalidate()
                    Next
                    _currentPage = 0
                    RenderTabContent()
                End Sub

            _mainTabButtons(tabIdx) = b
            host.Controls.Add(b)
        Next

        ' From / To on the right; picking a date reloads the entries.
        Dim period As Panel = AccountantPeriod.BuildFields(Sub() LoadLedger(_container, _activeMainTab))
        AddHandler bar.Resize,
            Sub()
                period.Location = New Point(bar.Width - period.Width - SIDE_PAD,
                                            (bar.Height - period.Height) \ 2)
            End Sub

        bar.Controls.Add(host)
        bar.Controls.Add(period)
        Return bar
    End Function

    Private Shared Function BuildKpiBar() As Panel
        Const SIDE_PAD As Integer = 24

        Dim totalCount As Integer = _visibleTxns.Count
        Dim posCount As Integer = _visibleTxns.Where(Function(t) t.SourceKey = "POS").Count()
        Dim procCount As Integer = _visibleTxns.Where(Function(t) t.SourceKey = "Procurement").Count()
        Dim cashCount As Integer = _visibleTxns.Where(Function(t) t.SourceKey = "Cash").Count()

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

        Dim kpiDef() As (caption As String, value As String, clr As Color, sub1 As String, srcKey As String) = {
            ("Total Entries", totalCount.ToString("N0"), MintPrimary, "All entries in this period", "all"),
            ("Sales & Returns", posCount.ToString("N0"), MintDeep, "Sales and processed returns", "POS"),
            ("Purchase Orders", procCount.ToString("N0"), Theme.Info, "Received purchase orders", "Procurement"),
            ("Cash Movements", cashCount.ToString("N0"), Theme.WarningText, "Cash in/out, drops & refunds", "Cash")
        }

        For i As Integer = 0 To 3
            Dim kd = kpiDef(i)
            Dim capSrcKey As String = kd.srcKey
            Dim capIdx As Integer = i

            Dim card As New BufferedPanel With {
                .Dock = DockStyle.Fill,
                .BackColor = CardBg,
                .Cursor = Cursors.Hand,
                .Margin = New Padding(If(i = 0, 0, 6), 0, If(i = 3, 0, 6), 0)
            }

            AddHandler card.Paint,
                Sub(s, e)
                    Dim p = CType(s, Panel)
                    Dim g = e.Graphics
                    g.SmoothingMode = SmoothingMode.AntiAlias
                    Dim isActive As Boolean = (_sourceFilter = capSrcKey)
                    Dim rect As New Rectangle(1, 1, p.Width - 3, p.Height - 3)
                    Dim shadowRect As New Rectangle(rect.X + 1, rect.Y + 2, rect.Width - 2, rect.Height - 2)
                    Using shadowBrush As New SolidBrush(Theme.Alpha(Theme.Shadow, 14))
                        Using sp = RoundRect(shadowRect, Theme.RadiusLg)
                            g.FillPath(shadowBrush, sp)
                        End Using
                    End Using
                    Using path = RoundRect(rect, Theme.RadiusLg)
                        Using br As New SolidBrush(If(isActive, Theme.Brand50, CardBg))
                            g.FillPath(br, path)
                        End Using
                        Using pen As New Pen(If(isActive, MintPrimary, Theme.N200),
                                             If(isActive, 2.0F, 1.0F))
                            g.DrawPath(pen, path)
                        End Using
                    End Using
                End Sub

            Dim lblCap As New Label With {
                .Text = kd.caption,
                .UseMnemonic = False,
                .Font = Theme.Regular(11),
                .ForeColor = SubText,
                .AutoSize = True,
                .Location = New Point(22, Theme.KpiCaptionTop),
                .BackColor = Theme.Clear
            }
            Dim lblVal As New Label With {
                .Text = kd.value,
                .Font = Theme.Bold(Theme.KpiValueSize),
                .ForeColor = kd.clr,
                .AutoSize = True,
                .Location = New Point(20, Theme.KpiValueTop),
                .BackColor = Theme.Clear
            }
            Dim lblSub As New Label With {
                .Text = kd.sub1,
                .UseMnemonic = False,
                .Font = Theme.Regular(10),
                .ForeColor = SubText,
                .AutoSize = False, .AutoEllipsis = True, .Size = New Size(164, 20),
                .Anchor = AnchorStyles.Left Or AnchorStyles.Top Or AnchorStyles.Right,
                .Location = New Point(22, Theme.KpiSubTop),
                .BackColor = Theme.Clear
            }
            card.Controls.AddRange({lblCap, lblVal, lblSub})
            TextFit.FitWidth(lblVal, card)

            Dim onClick As EventHandler =
                Sub(s, e)
                    _sourceFilter = If(_sourceFilter = capSrcKey, "all", capSrcKey)
                    For j As Integer = 0 To 3
                        If _kpiPanels(j) IsNot Nothing Then _kpiPanels(j).Invalidate()
                    Next
                    _currentPage = 0
                    ApplyFilters()
                    RenderTabContent()
                End Sub

            AddHandler card.Click, onClick
            For Each child As Control In card.Controls
                child.Cursor = Cursors.Hand
                AddHandler child.Click, onClick
            Next

            _kpiPanels(capIdx) = card
            kpiRow.Controls.Add(card, i, 0)
        Next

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
    Private Shared Sub RenderTabContent()
        If _contentArea Is Nothing Then Return

        If _reflowAttached AndAlso _scrollHost IsNot Nothing Then
            RemoveHandler _scrollHost.Resize, AddressOf ReflowScrollHost
        End If
        _reflowAttached = False
        _scrollHost = Nothing

        _contentArea.SuspendLayout()
        _contentArea.Controls.Clear()

        Dim content As Panel
        If _activeMainTab = TAB_LEDGER Then
            content = BuildGeneralLedgerContent()
        Else
            content = BuildJournalContent()
        End If
        content.Dock = DockStyle.Fill
        _contentArea.Controls.Add(content)

        _contentArea.ResumeLayout()
    End Sub

    Private Shared Function BuildJournalContent() As Panel
        Dim wrap As New Panel With {.Dock = DockStyle.Fill, .BackColor = MintBg}

        ' No Region on listArea — Regions are aliased and were clipping
        ' PanelRenderer's anti-aliased rounded border (the "broken corner" look).
        ' BackColor is MintBg so the tiny outside-corner triangles blend into the
        ' background; PanelRenderer paints the white rounded card on top.
        Dim listArea As New BufferedPanel With {
        .Dock = DockStyle.Fill,
        .BackColor = MintBg
    }
        AddHandler listArea.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        _scrollHost = New Panel With {
        .BackColor = CardBg,
        .AutoScroll = True,
        .Padding = New Padding(0, 4, 0, 0)
    }

        ' colHdr is Transparent now (see BuildJournalColHeader) so the card's
        ' white AA fill forms the top corners under it — no colHdr Region needed.
        Dim colHdr As Panel = BuildJournalColHeader()

        Dim pagerBar As Panel = BuildPagerBar()

        ' Children are NOT docked — each is manually inset 2px from every edge
        ' of listArea, mirroring AccountantReportsPanelBuilder.MakeCard's
        ' card.Resize handler.
        listArea.Controls.Add(_scrollHost)
        listArea.Controls.Add(colHdr)
        listArea.Controls.Add(pagerBar)
        ' Z-order matters: pagerBar must be on top so _scrollHost (opaque
        ' white) never paints over it. colHdr also stays above _scrollHost
        ' for the same reason. _scrollHost is brought to front FIRST, then
        ' colHdr and pagerBar are brought to front after, so they end up
        ' above it in the final stack.
        _scrollHost.BringToFront()
        colHdr.BringToFront()
        pagerBar.BringToFront()
        _scrollHost.AutoScrollMinSize = New Size(0, 1)

        Dim layoutChildren As Action =
    Sub()
        colHdr.Left = 2 : colHdr.Top = 2

        _scrollHost.Left = 2
        _scrollHost.Top = colHdr.Bottom
        ' Reserve pagerBar's full height (52) at the bottom so the scroll
        ' host never extends underneath it.
        _scrollHost.Width = Math.Max(0, listArea.Width - 4)
        _scrollHost.Height = Math.Max(0, listArea.Height - colHdr.Bottom - pagerBar.Height - 2)

        ' pagerBar is manually positioned (not Docked) so it can't be fought
        ' over by WinForms' automatic dock-layout pass running after our
        ' manual code — this is what makes it reliably pinned at the very
        ' bottom, on top, regardless of _scrollHost's content length.
        pagerBar.Left = 2
        pagerBar.Width = Math.Max(0, listArea.Width - 4)
        pagerBar.Top = listArea.Height - pagerBar.Height - 2

        ' Header must use the ROWS' usable width (_scrollHost client area,
        ' which excludes the vertical scrollbar) so the percentage-based
        ' DEBIT/CREDIT columns line up whether or not the scrollbar shows.
        colHdr.Width = Math.Max(0, _scrollHost.ClientSize.Width - 4)
    End Sub
        AddHandler listArea.Resize, Sub() layoutChildren()
        ' Re-fit header + rows when the scrollbar appears/disappears (client size
        ' change without a listArea resize).
        AddHandler _scrollHost.ClientSizeChanged,
    Sub()
        colHdr.Width = Math.Max(0, _scrollHost.ClientSize.Width - 4)
        ReflowRows(_scrollHost)
    End Sub
        layoutChildren()

        wrap.Controls.Add(listArea)

        PopulateJournalRows()

        Return wrap
    End Function
    Private Shared Sub ApplyTopRoundedRegionNow(panel As Panel, radius As Integer)
        If panel.Width > 0 AndAlso panel.Height > 0 Then
            Dim r As Integer = radius
            Dim path As New GraphicsPath()
            path.AddArc(0, 0, r, r, 180, 90)
            path.AddArc(panel.Width - r, 0, r, r, 270, 90)
            path.AddLine(panel.Width, r, panel.Width, panel.Height)
            path.AddLine(panel.Width, panel.Height, 0, panel.Height)
            path.AddLine(0, panel.Height, 0, r)
            path.CloseFigure()
            panel.Region = New Region(path)
        End If
    End Sub

    Private Shared Sub ApplyBottomRoundedRegionNow(panel As Panel, radius As Integer)
        If panel.Width > 0 AndAlso panel.Height > 0 Then
            Dim r As Integer = radius
            Dim path As New GraphicsPath()
            path.AddLine(0, 0, panel.Width, 0)
            path.AddLine(panel.Width, 0, panel.Width, panel.Height - r)
            path.AddArc(panel.Width - r, panel.Height - r, r, r, 0, 90)
            path.AddArc(0, panel.Height - r, r, r, 90, 90)
            path.CloseFigure()
            panel.Region = New Region(path)
        End If
    End Sub

    Private Shared Function BuildJournalColHeader() As Panel
        ' Transparent so it composites onto the card's white AA fill (rounds the
        ' top corners). listArea no longer has a Region, so transparency works.
        Dim hdr As New Panel With {.Height = Theme.HeaderRowH, .BackColor = Theme.N100}

        Dim lblDate = MakeColLabel("DATE & TIME", New Point(24, 13))
        Dim lblRef = MakeColLabel("REFERENCE", New Point(0, 13))
        Dim lblSrc = MakeColLabel("TRANSACTION", New Point(0, 13))
        Dim lblAcct = MakeColLabel("ACCOUNT", New Point(0, 13))
        Dim lblDeb = MakeColLabelRight("DEBIT")
        Dim lblCred = MakeColLabelRight("CREDIT")
        hdr.Controls.AddRange({lblDate, lblRef, lblSrc, lblAcct, lblDeb, lblCred})

        AddHandler hdr.Resize,
        Sub()
            Dim w = hdr.Width
            lblDate.Left = 24
            lblRef.Left = CInt(w * 0.16)
            lblSrc.Left = CInt(w * 0.3)
            lblAcct.Left = CInt(w * 0.46)

            Dim drX = CInt(w * 0.68)
            Dim crX = CInt(w * 0.84)
            lblDeb.Top = 0 : lblDeb.Left = drX : lblDeb.Width = Math.Max(80, crX - drX - 12)
            lblCred.Top = 0 : lblCred.Left = crX : lblCred.Width = Math.Max(80, w - crX - 20 - ActionColW())
        End Sub


        Return hdr
    End Function

    Private Shared Function MakeColLabel(text As String, loc As Point) As Label
        Return PageKit.ColLabel(text)
    End Function
    Private Shared Function MakeColLabelRight(text As String) As Label
        ' Full band height, text centred: lines up with the PageKit.ColLabel
        ' captions on the left instead of sitting a few px low.
        Dim l As Label = TableStyle.HeaderLabel(text, ContentAlignment.MiddleRight)
        l.Height = Theme.HeaderRowH
        Return l
    End Function

    Private Shared Sub PopulateJournalRows()
        If _scrollHost Is Nothing Then Return

        _scrollHost.SuspendLayout()
        _scrollHost.Controls.Clear()

        If _reflowAttached Then
            RemoveHandler _scrollHost.Resize, AddressOf ReflowScrollHost
            _reflowAttached = False
        End If

        If _visibleTxns.Count = 0 Then
            _scrollHost.Controls.Add(BuildEmptyRow(
                If(_showExcluded, "No deleted entries in the selected period.",
                If(_sourceFilter = "all",
                   "No ledger entries found for the selected period.",
                   "No entries match the current filter."))))
            UpdatePager(0)
        Else
            Dim pageTxns = _visibleTxns.Skip(_currentPage * PAGE_SIZE).Take(PAGE_SIZE).ToList()
            Dim y As Integer = 4
            For Each t As LedgerTxn In pageTxns
                Dim row As Panel = BuildTxnBlock(t)
                row.Location = New Point(0, y)
                row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                _scrollHost.Controls.Add(row)
                row.Width = _scrollHost.ClientSize.Width - 4
                y += row.Height
            Next

            If Not _reflowAttached Then
                _reflowAttached = True
                AddHandler _scrollHost.Resize, AddressOf ReflowScrollHost
            End If

            ' Trailing filler closes off the card surface right after the
            ' last row, so short content never leaves a tall dead gap
            ' between the data and the pager bar pinned below listArea.
            Dim filler As New Panel With {
                .Height = Math.Max(0, _scrollHost.ClientSize.Height - y),
                .BackColor = CardBg,
                .Location = New Point(0, y),
                .Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
            }
            _scrollHost.Controls.Add(filler)

            _scrollHost.AutoScrollMinSize = New Size(0, y + 8)
            UpdatePager(_visibleTxns.Count)
        End If

        _scrollHost.ResumeLayout()
        _scrollHost.Invalidate(True)
    End Sub

    Private Shared Sub ReflowScrollHost(sender As Object, e As EventArgs)
        ReflowRows(_scrollHost)
    End Sub

    Private Shared Sub ReflowRows(host As Panel)
        If host Is Nothing Then Return
        Dim w As Integer = host.ClientSize.Width - 4
        For Each c As Control In host.Controls
            c.Width = w
        Next
    End Sub

    Private Shared Function BuildTxnBlock(t As LedgerTxn) As Panel
        Const LINE_H As Integer = 28

        Dim srcColors = GetSourceColors(t.SourceKey)

        ' Build the date/time labels FIRST so we can measure their actual
        ' rendered height and size HEADER_H to fit exactly — this is what
        ' prevents the time label from overhanging into row 0's space.
        Dim lblDate As New Label With {
            .Text = t.TxnDate.ToString("MM/dd/yy"),
            .Font = Theme.Bold(11),
            .ForeColor = Theme.N800,
            .AutoSize = True,
            .BackColor = Theme.Clear
        }
        Dim lblTime As New Label With {
            .Text = t.TxnDate.ToString("h:mm tt"),
            .Font = Theme.Regular(9),
            .ForeColor = FaintText,
            .AutoSize = True,
            .BackColor = Theme.Clear
        }

        Dim HEADER_H As Integer = Math.Max(34, 8 + lblDate.Height + lblTime.Height)
        ' Row 0 starts centered in the header band; each subsequent row is a
        ' uniform LINE_H step below it. Total height must reach past the
        ' last row's bottom edge.
        Dim row0YCalc As Integer = Math.Max(0, (HEADER_H - LINE_H) \ 2)
        Dim totalH As Integer = row0YCalc + (t.Lines.Count * LINE_H) + 8

        Dim block As New BufferedPanel With {
            .Height = totalH,
            .BackColor = Theme.Clear,
            .Cursor = Cursors.Hand
        }

        AddHandler block.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                If TypeOf block.Tag Is Boolean AndAlso CBool(block.Tag) Then
                    Dim rect As New Rectangle(8, 3, block.Width - 16, totalH - 6)
                    Using path As GraphicsPath = RoundRect(rect, Theme.RadiusMd)
                        Using b As New SolidBrush(RowHover)
                            e.Graphics.FillPath(b, path)
                        End Using
                    End Using
                End If
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 20, totalH - 1, block.Width - 20, totalH - 1)
                End Using
            End Sub

        Dim lblRef As New Label With {
            .Text = t.Ref,
            .Font = Theme.Bold(11),
            .ForeColor = Theme.N800,
            .AutoSize = True,
            .BackColor = Theme.Clear
        }
        Dim badge As New Label With {
            .Text = t.SourceLabel,
            .Font = Theme.Bold(9),
            .ForeColor = srcColors.fore,
            .BackColor = Theme.Clear,
            .AutoSize = True,
            .Padding = New Padding(10, 4, 10, 4)
        }
        AddHandler badge.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Dim rc = badge.ClientRectangle : rc.Inflate(-1, -1)
                Using br As New SolidBrush(srcColors.back)
                    e.Graphics.FillRoundedRectangle(br, rc, Theme.RadiusMd)
                End Using
                Using p As New Pen(srcColors.fore, 0.7F)
                    e.Graphics.DrawRoundedRectangle(p, rc, Theme.RadiusMd)
                End Using
                TextRenderer.DrawText(e.Graphics, badge.Text, badge.Font, badge.ClientRectangle,
                    badge.ForeColor,
                    TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End Sub

        block.Controls.AddRange({lblDate, lblTime, lblRef, badge})

        Dim lineCtrls As New List(Of (acct As Label, dr As Label, cr As Label))
        For Each ln In t.Lines
            Dim hasAcct As Boolean = Not String.IsNullOrEmpty(ln.Account)
            Dim hasDr As Boolean = ln.Debit > 0
            Dim hasCr As Boolean = ln.Credit > 0
            Dim lineIsEmpty As Boolean = Not hasDr AndAlso Not hasCr

            Dim lblAcct As New Label With {
        .Text = If(hasAcct, ln.Account, "—"),
        .Font = Theme.Regular(11),
        .ForeColor = If(Not hasAcct OrElse lineIsEmpty, FaintText, MintDeep),
        .AutoSize = True,
        .BackColor = Theme.Clear
    }
            Dim lblDr As New Label With {
        .Text = If(hasDr, Peso & ln.Debit.ToString("N2"), ChrW(8212)),
        .Font = Theme.Regular(11),
        .ForeColor = If(hasDr, Theme.N700, FaintText),
        .AutoSize = False,
        .TextAlign = ContentAlignment.MiddleRight,
        .BackColor = Theme.Clear,
        .Height = LINE_H
    }
            Dim lblCr As New Label With {
        .Text = If(hasCr, Peso & ln.Credit.ToString("N2"), ChrW(8212)),
        .Font = Theme.Regular(11),
        .ForeColor = If(hasCr, Theme.N700, FaintText),
        .AutoSize = False,
        .TextAlign = ContentAlignment.MiddleRight,
        .BackColor = Theme.Clear,
        .Height = LINE_H
    }
            block.Controls.AddRange({lblAcct, lblDr, lblCr})
            lineCtrls.Add((lblAcct, lblDr, lblCr))
        Next

        ' Delete (or, in Deleted entries, Restore) the WHOLE entry. Added to
        ' the block after the click-to-open handlers below are wired, so it
        ' never also opens the detail.
        Dim btnAction As AppButton = Nothing
        If Permissions.Can(Permissions.EditLedger) AndAlso t.SourceType IsNot Nothing Then
            If t.Excluded Then
                btnAction = AppButton.IconOnly(Icons.History, "Restore this entry to the books",
                                               ButtonVariant.Ghost, Sub() RestoreEntry(t), 28)
            Else
                btnAction = AppButton.IconOnly(Icons.Delete, "Delete this whole entry from the books",
                                               ButtonVariant.DangerGhost, Sub() DeleteEntry(t), 28)
            End If
        End If

        Dim doLayout As Action =
            Sub()
                Dim w = block.Width
                lblDate.Left = 24 : lblDate.Top = 5
                lblTime.Left = 24 : lblTime.Top = 5 + lblDate.Height

                lblRef.Left = CInt(w * 0.16) : lblRef.Top = (HEADER_H - lblRef.Height) \ 2

                Dim badgeX = CInt(w * 0.3)
                badge.Location = New Point(badgeX, Math.Max(0, (HEADER_H - badge.Height) \ 2))

                Dim acctX = CInt(w * 0.46)
                Dim drX = CInt(w * 0.68)
                Dim crX = CInt(w * 0.84)
                Dim drWidth = Math.Max(80, crX - drX - 12)
                Dim crWidth = Math.Max(80, w - crX - 20 - ActionColW())
                If btnAction IsNot Nothing Then
                    btnAction.Location = New Point(w - 16 - btnAction.Width,
                                                   Math.Max(0, (HEADER_H - btnAction.Height) \ 2))
                End If

                ' Row 0 (first account line) starts vertically centered
                ' within the header band, aligned beside the badge.
                ' Every row AFTER that steps by a uniform LINE_H from row 0's
                ' own position — not from HEADER_H — so the gap between row 0
                ' and row 1 matches the gap between row 1 and row 2, etc.
                Dim row0Y As Integer = (HEADER_H - LINE_H) \ 2
                If row0Y < 0 Then row0Y = 0

                For i As Integer = 0 To lineCtrls.Count - 1
                    Dim rowY As Integer = row0Y + (i * LINE_H)
                    lineCtrls(i).acct.Left = acctX
                    lineCtrls(i).acct.Top = rowY + (LINE_H - lineCtrls(i).acct.Height) \ 2
                    lineCtrls(i).dr.Left = drX : lineCtrls(i).dr.Top = rowY : lineCtrls(i).dr.Width = drWidth
                    lineCtrls(i).cr.Left = crX : lineCtrls(i).cr.Top = rowY : lineCtrls(i).cr.Width = crWidth
                Next
            End Sub

        AddHandler block.Resize, Sub() doLayout()
        doLayout()

        Dim openDetail As Action =
            Sub()
                Dim sb As New System.Text.StringBuilder()
                sb.AppendLine($"Date   : {t.TxnDate:MMM dd, yyyy  hh:mm tt}")
                sb.AppendLine($"Ref    : {t.Ref}")
                sb.AppendLine($"Transaction : {t.SourceLabel}")
                sb.AppendLine()
                For Each ln In t.Lines
                    If ln.Debit > 0 Then
                        sb.AppendLine($"  Dr   {ln.Account,-20} {Peso}{ln.Debit:N2}")
                    Else
                        sb.AppendLine($"  Cr   {ln.Account,-20} {Peso}{ln.Credit:N2}")
                    End If
                Next
                AppModal.Show(sb.ToString(),
                              caption:=$"Journal Entry - {t.Ref}",
                              buttons:=MessageBoxButtons.OK,
                              icon:=MessageBoxIcon.Information)
            End Sub

        AddHandler block.Click, Sub() openDetail()
        For Each ctrl As Control In block.Controls
            AddHandler ctrl.Click, Sub() openDetail()
        Next
        If btnAction IsNot Nothing Then
            block.Controls.Add(btnAction)
            btnAction.BringToFront()
            doLayout()
        End If

        PropagateHover(block)
        Return block
    End Function

    ' Room kept at the right of each entry for its Delete / Restore button.
    Private Shared Function ActionColW() As Integer
        Return If(Permissions.Can(Permissions.EditLedger), 36, 0)
    End Function

    ' ── DELETE / RESTORE A WHOLE ENTRY (LedgerExclusions) ────────────────────
    Private Shared Function RecordWord(sourceType As String) As String
        Select Case sourceType
            Case LedgerExclusions.TypeSale : Return "sale"
            Case LedgerExclusions.TypeReturn : Return "return"
            Case LedgerExclusions.TypeReceipt : Return "delivery and its purchase order"
            Case Else : Return "cash movement"
        End Select
    End Function

    Private Shared Sub DeleteEntry(t As LedgerTxn)
        If Not Permissions.Require(Permissions.EditLedger, "delete ledger entries") Then Return
        Dim nl As String = Environment.NewLine
        Dim amount As Decimal = t.Lines.Sum(Function(l) l.Debit)
        Dim reason As String = AppModal.Prompt(
            "Delete " & t.SourceLabel & " " & t.Ref & " (" & Peso & amount.ToString("N2") & ") and all " &
            t.Lines.Count & " of its lines from the books?" & nl & nl &
            "It leaves the Journal, General Ledger, Trial Balance, Income Statement, Balance Sheet " &
            "and Dashboard totals. The " & RecordWord(t.SourceType) & " itself is not deleted, and " &
            "the entry can be restored from Deleted entries." & nl & nl &
            "Reason (optional):",
            caption:="Delete Ledger Entry",
            placeholder:="e.g. not this entity's transaction",
            okText:="Delete Entry")
        If reason Is Nothing Then Return   ' cancelled

        Dim err As String = LedgerExclusions.Exclude(t.SourceType, t.SourceId, t.Ref, reason)
        If err <> "" Then
            AppModal.Show(err, "Delete Ledger Entry", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        ReloadKeepingPage()
    End Sub

    Private Shared Sub RestoreEntry(t As LedgerTxn)
        If Not Permissions.Require(Permissions.EditLedger, "restore ledger entries") Then Return
        If Not AppModal.Confirm(
            "Put " & t.SourceLabel & " " & t.Ref & " back in the books? All its lines return to the " &
            "Journal, General Ledger, Trial Balance, Income Statement, Balance Sheet and Dashboard totals.",
            caption:="Restore Ledger Entry", confirmText:="Restore", danger:=False) Then Return

        Dim err As String = LedgerExclusions.Restore(t.SourceType, t.SourceId, t.Ref)
        If err <> "" Then
            AppModal.Show(err, "Restore Ledger Entry", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        ReloadKeepingPage()
    End Sub

    Private Shared Sub ReloadKeepingPage()
        LoadData()
        ' Leaving Deleted entries once the last one is restored.
        If _showExcluded AndAlso Not _allTxns.Any(Function(x) x.Excluded) Then
            _showExcluded = False
            ApplyFilters()
        End If
        Dim lastPage As Integer = Math.Max(0, (_visibleTxns.Count - 1) \ PAGE_SIZE)
        _currentPage = Math.Min(_currentPage, lastPage)
        Render()
    End Sub

    ' =========================================================================
    '  GENERAL LEDGER TAB — restructured to mirror AccountantReportsPanelBuilder's
    '  MakeCard pattern: ONE container (glCard) owns ALL divider-line drawing
    '  for the entire visible list, painted in a single Paint pass from a
    '  shared list of Y-coordinates. Individual rows/section headers are now
    '  plain Panels with solid backgrounds ONLY — they no longer paint their
    '  own divider lines. This eliminates the fragmented/partial-line artifact
    '  that occurred when N independent BufferedPanels each drew their own
    '  inset divider stroke with slightly different endpoints.
    ' =========================================================================
    Private Shared _glDividerYs As New List(Of Integer)
    Private Shared _glCard As Panel

    Private Shared Function BuildGeneralLedgerContent() As Panel
        Dim wrap As New Panel With {.Dock = DockStyle.Fill, .BackColor = MintBg}

        ' No Region — same rationale as BuildJournalContent.
        Dim listArea As New BufferedPanel With {
        .Dock = DockStyle.Fill,
        .BackColor = MintBg
    }
        AddHandler listArea.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        _scrollHost = New Panel With {
        .BackColor = CardBg,
        .AutoScroll = True,
        .Padding = New Padding(0, 4, 0, 0)
    }

        Dim colHdr As Panel = BuildGLColHeader()

        listArea.Controls.Add(_scrollHost)
        listArea.Controls.Add(colHdr)
        colHdr.BringToFront()
        _scrollHost.BringToFront()
        _scrollHost.AutoScrollMinSize = New Size(0, 1)

        Dim layoutChildren As Action =
    Sub()
        colHdr.Left = 2 : colHdr.Top = 2

        _scrollHost.Left = 2
        _scrollHost.Top = colHdr.Bottom
        _scrollHost.Width = Math.Max(0, listArea.Width - 4)
        _scrollHost.Height = Math.Max(0, listArea.Height - colHdr.Bottom - 16)

        ' Match header width to the rows' usable width (client area minus
        ' scrollbar) — otherwise DEBIT/CREDIT/BALANCE headers sit right of
        ' the values once the scrollbar appears.
        colHdr.Width = Math.Max(0, _scrollHost.ClientSize.Width - 4)
    End Sub
        AddHandler listArea.Resize, Sub() layoutChildren()
        AddHandler _scrollHost.ClientSizeChanged,
    Sub()
        colHdr.Width = Math.Max(0, _scrollHost.ClientSize.Width - 4)
        ReflowRows(_scrollHost)   ' resizes _glCard (its rows are anchored L/R)
    End Sub
        layoutChildren()

        wrap.Controls.Add(listArea)

        PopulateGeneralLedgerRows()

        Return wrap
    End Function

    Private Shared Function BuildGLColHeader() As Panel
        ' Transparent — see BuildJournalColHeader.
        Dim hdr As New Panel With {.Height = Theme.HeaderRowH, .BackColor = Theme.N100}

        Dim lblDate = MakeColLabel("DATE", New Point(24, 13))
        Dim lblRef = MakeColLabel("REFERENCE", New Point(0, 13))
        Dim lblSrc = MakeColLabel("TRANSACTION", New Point(0, 13))
        Dim lblDeb = MakeColLabelRight("DEBIT")
        Dim lblCred = MakeColLabelRight("CREDIT")
        Dim lblBal = MakeColLabelRight("BALANCE")
        hdr.Controls.AddRange({lblDate, lblRef, lblSrc, lblDeb, lblCred, lblBal})

        AddHandler hdr.Resize,
        Sub()
            Dim w = hdr.Width
            lblDate.Left = 24
            lblRef.Left = CInt(w * GL_REF)
            lblSrc.Left = CInt(w * GL_TXN)

            Dim drX = CInt(w * GL_DR)
            Dim crX = CInt(w * GL_CR)
            Dim balX = CInt(w * GL_BAL)
            lblDeb.Top = 0 : lblDeb.Left = drX : lblDeb.Width = Math.Max(80, crX - drX - 12)
            lblCred.Top = 0 : lblCred.Left = crX : lblCred.Width = Math.Max(80, balX - crX - 12)
            lblBal.Top = 0 : lblBal.Left = balX : lblBal.Width = Math.Max(80, w - balX - 20)
        End Sub


        Return hdr
    End Function

    Private Shared Sub PopulateGeneralLedgerRows()
        If _scrollHost Is Nothing Then Return

        _scrollHost.SuspendLayout()
        _scrollHost.Controls.Clear()

        If _reflowAttached Then
            RemoveHandler _scrollHost.Resize, AddressOf ReflowScrollHost
            _reflowAttached = False
        End If

        If _visibleTxns.Count = 0 Then
            _scrollHost.Controls.Add(BuildEmptyRow(
                If(_sourceFilter = "all",
                   "No ledger entries found for the selected period.",
                   "No entries match the current filter.")))
            _scrollHost.AutoScrollMinSize = New Size(0, 1)
            _scrollHost.ResumeLayout()
            _scrollHost.Invalidate(True)
            Return
        End If

        Dim byAccount As New Dictionary(Of String, List(Of FlatLine))
        For Each acct In AccountOrder
            byAccount(acct) = New List(Of FlatLine)
        Next
        For Each t In _visibleTxns
            For Each ln In t.Lines
                If Not byAccount.ContainsKey(ln.Account) Then
                    byAccount(ln.Account) = New List(Of FlatLine)
                End If
                byAccount(ln.Account).Add(New FlatLine With {
                    .TxnDate = t.TxnDate,
                    .Ref = t.Ref,
                    .SourceKey = t.SourceKey,
                    .SourceLabel = t.SourceLabel,
                    .Debit = ln.Debit,
                    .Credit = ln.Credit
                })
            Next
        Next

        ' ── Build ONE glCard that hosts every section header + row, and owns
        ' ── ALL divider drawing centrally (mirrors Reports' MakeCard).
        _glDividerYs = New List(Of Integer)

        _glCard = New BufferedPanel With {
            .BackColor = CardBg,
            .Location = New Point(0, 4)
        }
        AddHandler _glCard.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Using pen As New Pen(RowDivider, 1)
                    For Each dividerY In _glDividerYs
                        g.DrawLine(pen, 20, dividerY, _glCard.Width - 20, dividerY)
                    Next
                End Using
            End Sub

        Dim y As Integer = 0
        For Each acct In AccountOrder
            Dim lines = byAccount(acct).OrderBy(Function(f) f.TxnDate).ToList()
            Dim endingBalance As Decimal = lines.Sum(Function(f) f.Debit - f.Credit)

            Dim sectionHdr As Panel = BuildAccountSectionHeader(acct, endingBalance)
            sectionHdr.Top = y : sectionHdr.Left = 0
            sectionHdr.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
            _glCard.Controls.Add(sectionHdr)
            If y > 0 Then _glDividerYs.Add(y) ' line above each section (not before the first)
            y += sectionHdr.Height
            _glDividerYs.Add(y - 1) ' line below the section header

            If lines.Count = 0 Then
                Dim emptyRow As Panel = BuildEmptyRow("No activity for this account in the selected period.")
                emptyRow.Height = 50
                emptyRow.Top = y : emptyRow.Left = 0
                emptyRow.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                _glCard.Controls.Add(emptyRow)
                y += emptyRow.Height
            Else
                Dim running As Decimal = 0
                For i As Integer = 0 To lines.Count - 1
                    Dim f = lines(i)
                    running += (f.Debit - f.Credit)
                    Dim lineRow As Panel = BuildGLLineRow(acct, f, running)
                    lineRow.Top = y : lineRow.Left = 0
                    lineRow.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                    _glCard.Controls.Add(lineRow)
                    y += lineRow.Height
                    ' Divider after every data row except the very last row overall
                    _glDividerYs.Add(y - 1)
                Next
            End If
        Next

        _glCard.Height = y
        _glCard.Width = _scrollHost.ClientSize.Width - 4
        _glCard.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
        _scrollHost.Controls.Add(_glCard)

        ' Trailing filler closes off the card surface right after _glCard,
        ' so short content never leaves a tall dead gap below the last
        ' account section.
        Dim glFiller As New Panel With {
            .Height = Math.Max(0, _scrollHost.ClientSize.Height - y),
            .BackColor = CardBg,
            .Location = New Point(0, y),
            .Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
        }
        _scrollHost.Controls.Add(glFiller)

        If Not _reflowAttached Then
            _reflowAttached = True
            AddHandler _scrollHost.Resize, AddressOf ReflowScrollHost
        End If

        _scrollHost.AutoScrollMinSize = New Size(0, y + 12)
        _scrollHost.ResumeLayout()
        _scrollHost.Invalidate(True)
    End Sub

    Private Shared Function BuildAccountSectionHeader(acctName As String, endingBalance As Decimal) As Panel
        ' Plain Panel now (not BufferedPanel) — no self-painted divider lines.
        ' All divider drawing for the General Ledger tab happens once, centrally,
        ' in _glCard's Paint handler (see PopulateGeneralLedgerRows).
        Dim p As New Panel With {.Height = 46, .BackColor = Theme.N50}

        Dim lblName As New Label With {
            .Text = acctName,
            .Font = Theme.SemiboldBold(11),
            .ForeColor = MintDark,
            .AutoSize = True,
            .Location = New Point(24, 12),
            .BackColor = Theme.Clear
        }

        Dim bal = BalanceText(acctName, endingBalance)
        Dim lblBalance As New Label With {
            .Text = "Balance: " & bal.text,
            .Font = Theme.SemiboldBold(10.5F),
            .ForeColor = If(bal.normal, MintDeep, AccentRed),
            .AutoSize = True,
            .BackColor = Theme.Clear
        }
        Tips.Set(lblBalance, acctName & " normally has a " &
                 If(CreditNormal.Contains(acctName), "credit (Cr)", "debit (Dr)") & " balance." &
                 If(bal.normal, "", " This period it is on the other side."))

        AddHandler p.Resize,
            Sub()
                lblBalance.Left = p.Width - lblBalance.Width - 24
                lblBalance.Top = 12
            End Sub

        p.Controls.Add(lblName)
        p.Controls.Add(lblBalance)
        Return p
    End Function

    Private Shared Function BuildGLLineRow(account As String, f As FlatLine, running As Decimal) As Panel
        Const ROW_H As Integer = 50
        Dim srcColors = GetSourceColors(f.SourceKey)

        ' Plain Panel now (not BufferedPanel) — no self-painted divider line.
        ' Hover highlight still needs custom drawing, so we keep a lightweight
        ' Paint handler for JUST the hover fill; the divider line for this row
        ' is instead contributed to _glCard's shared _glDividerYs list.
        Dim row As New Panel With {.Height = ROW_H, .BackColor = CardBg, .Cursor = Cursors.Hand}

        AddHandler row.Paint,
            Sub(s, e)
                If TypeOf row.Tag Is Boolean AndAlso CBool(row.Tag) Then
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                    Dim rect As New Rectangle(8, 3, row.Width - 16, ROW_H - 6)
                    Using path As GraphicsPath = RoundRect(rect, Theme.RadiusMd)
                        Using b As New SolidBrush(RowHover)
                            e.Graphics.FillPath(b, path)
                        End Using
                    End Using
                End If
            End Sub

        Dim lblDate As New Label With {
            .Text = f.TxnDate.ToString("MM/dd/yy"),
            .Font = Theme.Regular(11),
            .ForeColor = Theme.N800,
            .AutoSize = True,
            .BackColor = Theme.Clear
        }
        Dim lblRef As New Label With {
            .Text = f.Ref,
            .Font = Theme.Regular(11),
            .ForeColor = SubText,
            .AutoSize = True,
            .BackColor = Theme.Clear
        }
        Dim badge As New Label With {
            .Text = f.SourceLabel,
            .Font = Theme.Bold(9),
            .ForeColor = srcColors.fore,
            .BackColor = Theme.Clear,
            .AutoSize = True,
            .Padding = New Padding(8, 3, 8, 3)
        }
        AddHandler badge.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Dim rc = badge.ClientRectangle : rc.Inflate(-1, -1)
                Using br As New SolidBrush(srcColors.back)
                    e.Graphics.FillRoundedRectangle(br, rc, Theme.RadiusMd)
                End Using
                TextRenderer.DrawText(e.Graphics, badge.Text, badge.Font, badge.ClientRectangle,
                    badge.ForeColor, TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End Sub

        Dim hasDr As Boolean = f.Debit > 0
        Dim hasCr As Boolean = f.Credit > 0

        Dim lblDr As New Label With {
    .Text = If(hasDr, Peso & f.Debit.ToString("N2"), ChrW(8212)),
    .Font = Theme.Regular(11),
    .ForeColor = If(hasDr, Theme.N700, FaintText),
    .AutoSize = False,
    .TextAlign = ContentAlignment.MiddleRight,
    .BackColor = Theme.Clear,
    .Height = ROW_H - 10
}
        Dim lblCr As New Label With {
    .Text = If(hasCr, Peso & f.Credit.ToString("N2"), ChrW(8212)),
    .Font = Theme.Regular(11),
    .ForeColor = If(hasCr, Theme.N700, FaintText),
    .AutoSize = False,
    .TextAlign = ContentAlignment.MiddleRight,
    .BackColor = Theme.Clear,
    .Height = ROW_H - 10
}
        Dim bal = BalanceText(account, running)
        Dim lblBal As New Label With {
            .Text = bal.text,
            .Font = Theme.Bold(11),
            .ForeColor = If(bal.normal, MintDark, AccentRed),
            .AutoSize = False,
            .TextAlign = ContentAlignment.MiddleRight,
            .BackColor = Theme.Clear,
            .Height = ROW_H - 10
        }

        row.Controls.AddRange({lblDate, lblRef, badge, lblDr, lblCr, lblBal})

        AddHandler row.Resize,
            Sub()
                Dim w = row.Width
                lblDate.Left = 24 : lblDate.Top = (ROW_H - lblDate.Height) \ 2
                lblRef.Left = CInt(w * GL_REF) : lblRef.Top = (ROW_H - lblRef.Height) \ 2
                badge.Location = New Point(CInt(w * GL_TXN), Math.Max(0, (ROW_H - badge.Height) \ 2))

                Dim drX = CInt(w * GL_DR)
                Dim crX = CInt(w * GL_CR)
                Dim balX = CInt(w * GL_BAL)
                lblDr.Left = drX : lblDr.Top = (ROW_H - lblDr.Height) \ 2 : lblDr.Width = Math.Max(80, crX - drX - 12)
                lblCr.Left = crX : lblCr.Top = (ROW_H - lblCr.Height) \ 2 : lblCr.Width = Math.Max(80, balX - crX - 12)
                lblBal.Left = balX : lblBal.Top = (ROW_H - lblBal.Height) \ 2 : lblBal.Width = Math.Max(80, w - balX - 20)
            End Sub

        PropagateHover(row)
        ' Hovering a row must also repaint glCard (glCard doesn't own the hover
        ' fill, but its bounds encompass all rows — invalidating the row itself
        ' is sufficient since it's a direct child panel above glCard's own paint).
        Return row
    End Function

    Private Shared Function GetSourceColors(sourceKey As String) As (fore As Color, back As Color)
        Select Case sourceKey
            Case "POS" : Return BadgePOS
            Case "Procurement" : Return BadgeProcurement
            Case "Cash" : Return BadgeCash
            Case Else : Return (SubText, Theme.N100)
        End Select
    End Function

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
        .BackColor = Theme.N25,
        .Height = 44,
        .Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Bottom
    }

        AddHandler wrapper.Resize,
        Sub()
            bar.Left = 16
            bar.Width = wrapper.Width - 32
            bar.Top = wrapper.Height - bar.Height - 4
        End Sub

        AddHandler bar.Paint,
        Sub(s, e)
            Dim g = e.Graphics
            g.SmoothingMode = SmoothingMode.AntiAlias
            Dim w = bar.Width
            Dim h = bar.Height
            Dim r As Integer = 10
            If w <= 0 OrElse h <= 0 Then Return

            Using gp As New GraphicsPath()
                gp.AddArc(0, 0, r, r, 180, 90)
                gp.AddArc(w - r, 0, r, r, 270, 90)
                gp.AddArc(w - r, h - r, r, r, 0, 90)
                gp.AddArc(0, h - r, r, r, 90, 90)
                gp.CloseFigure()

                Using fill As New SolidBrush(Theme.N25)
                    g.FillPath(fill, gp)
                End Using
                Using pen As New Pen(RowDivider, 1)
                    g.DrawPath(pen, gp)
                End Using
            End Using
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
                PopulateJournalRows()
            End If
        End Sub
        AddHandler _btnNext.Click,
        Sub()
            Dim totalPages As Integer = Math.Max(1, CInt(Math.Ceiling(_visibleTxns.Count / PAGE_SIZE)))
            If _currentPage < totalPages - 1 Then
                _currentPage += 1
                PopulateJournalRows()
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
        If _lblPageInfo.Parent IsNot Nothing Then _lblPageInfo.Parent.PerformLayout()
    End Sub

    Private Shared Sub ApplyRoundedRegion(panel As Panel)
        Dim applyRegion As Action =
            Sub()
                If panel.Width > 0 AndAlso panel.Height > 0 Then
                    panel.Region = New Region(RoundRect(New Rectangle(0, 0, panel.Width, panel.Height), Theme.RadiusLg))
                End If
            End Sub
        AddHandler panel.Resize, Sub() applyRegion()
        applyRegion()
    End Sub

    Private Shared Sub ApplyTopRoundedRegion(panel As Panel, radius As Integer)
        Dim applyRegion As Action =
            Sub()
                If panel.Width > 0 AndAlso panel.Height > 0 Then
                    Dim r As Integer = radius
                    Dim path As New GraphicsPath()
                    path.AddArc(0, 0, r, r, 180, 90)
                    path.AddArc(panel.Width - r, 0, r, r, 270, 90)
                    path.AddLine(panel.Width, r, panel.Width, panel.Height)
                    path.AddLine(panel.Width, panel.Height, 0, panel.Height)
                    path.AddLine(0, panel.Height, 0, r)
                    path.CloseFigure()
                    panel.Region = New Region(path)
                End If
            End Sub
        AddHandler panel.Resize, Sub() applyRegion()
        applyRegion()
    End Sub

    Private Shared Sub ApplyBottomRoundedRegion(panel As Panel, radius As Integer)
        Dim applyRegion As Action =
            Sub()
                If panel.Width > 0 AndAlso panel.Height > 0 Then
                    Dim r As Integer = radius
                    Dim path As New GraphicsPath()
                    path.AddLine(0, 0, panel.Width, 0)
                    path.AddLine(panel.Width, 0, panel.Width, panel.Height - r)
                    path.AddArc(panel.Width - r, panel.Height - r, r, r, 0, 90)
                    path.AddArc(0, panel.Height - r, r, r, 90, 90)
                    path.CloseFigure()
                    panel.Region = New Region(path)
                End If
            End Sub
        AddHandler panel.Resize, Sub() applyRegion()
        applyRegion()
    End Sub

    Private Shared Function RoundRect(rect As Rectangle, radius As Integer) As GraphicsPath
        Dim r As Integer = radius
        Dim path As New GraphicsPath()
        path.AddArc(rect.X, rect.Y, r, r, 180, 90)
        path.AddArc(rect.Right - r, rect.Y, r, r, 270, 90)
        path.AddArc(rect.Right - r, rect.Bottom - r, r, r, 0, 90)
        path.AddArc(rect.X, rect.Bottom - r, r, r, 90, 90)
        path.CloseFigure()
        Return path
    End Function

    Private Shared Function BuildEmptyRow(message As String) As Panel
        Return PageKit.EmptyHost(message, Icons.List)
    End Function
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

    Private Sub AccountantLedgerPanelBuilder_Load(sender As Object, e As EventArgs) Handles MyBase.Load

    End Sub
End Class