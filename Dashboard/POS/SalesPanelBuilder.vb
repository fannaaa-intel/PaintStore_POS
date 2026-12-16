Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports System.Linq
Imports MySql.Data.MySqlClient

Public Class SalesPanelBuilder

    Public Structure SalesRecord
        Public SaleId As Long
        Public DbStatus As String
        Public Payment As String
        Public TxnNo As String
        Public Products As String
        Public SwatchColor As Color
        Public Cashier As String
        Public Time As String
        Public Status As String
        Public Amount As Decimal
        Public Refunded As Decimal     ' sum of returns.total_refund for the sale
    End Structure

    ' ── SHARED STATE (live filtering / chart data) ─────────────────────────────
    Private Shared _txnRowList As CardTableBody
    Private Shared _txnColGrid As TableLayoutPanel
    Private Shared _activeFilter As String = "All"
    Private Shared _container As Panel
    Private Shared _lblPaging As Label
    Private Shared _barAreaRef As Panel
    Private Shared _pieAreaRef As Panel

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadSales(container As Panel)

        _activeFilter = "All"
        _container = container

        container.SuspendLayout()
        container.Controls.Clear()
        container.BackColor = Theme.PageBg

        ' ── Pre-load today's stats from DB ────────────────────────────────────
        Dim dbRevenue As Decimal = 0
        Dim dbTxns As Integer = 0
        Dim dbItems As Integer = 0
        Dim dbAvg As Decimal = 0
        ' Set when the summary query fails, so the tiles can show "--" instead of
        ' a zero that reads as a genuine total.
        Dim summaryFailed As Boolean = False

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(" & ReceiptDocs.NetSaleSql & "),0) AS rev, COUNT(*) AS txns " &
                    "FROM sales s WHERE " & ReceiptDocs.MySalesTodayWhere, conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            dbRevenue = CDec(rdr("rev"))
                            dbTxns = CInt(rdr("txns"))
                            dbAvg = If(dbTxns > 0, dbRevenue / dbTxns, 0D)
                        End If
                    End Using
                End Using
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(si.qty - COALESCE((SELECT SUM(ri.qty_returned) FROM return_items ri " &
                    "WHERE ri.sale_item_id = si.sale_item_id), 0)),0) FROM sale_items si " &
                    "JOIN sales s ON si.sale_id=s.sale_id " &
                    "WHERE " & ReceiptDocs.MySalesTodayWhere, conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    dbItems = CInt(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            ' Previously swallowed, which left every figure at its 0 initial value:
            ' a failed read rendered as a real, confident "P 0.00 sold today"
            ' rather than as an error. Flag it so the cashier knows the summary
            ' is unavailable instead of believing they have sold nothing.
            ErrorLog.Write("Sales summary load error", ex)
            summaryFailed = True
        End Try

        ' ── Page: actions, KPI row, transactions, charts ─────────────────────
        ' The shell's top bar already shows the title and the clock.
        Dim inset As Integer = Card.Inset
        Dim pad As Integer = Math.Max(0, Theme.PagePad - inset)
        Dim scroll As New Panel With {
            .Dock = DockStyle.Fill, .AutoScroll = True, .BackColor = Theme.PageBg,
            .Padding = New Padding(pad, Math.Max(0, Theme.Dense(Theme.S5, Theme.S3) - inset), pad, pad)}
        container.Controls.Add(scroll)

        Dim actionH As Integer = Theme.ControlH + Theme.S2
        Dim kpiH As Integer = Theme.KpiH + inset * 2
        Dim paySplit As New PaymentSplitCard With {.Dock = DockStyle.Fill, .Margin = New Padding(0)}
        Dim splitH As Integer = paySplit.Height
        Dim tableH As Integer = Theme.Dense(470, 430)
        Dim chartH As Integer = Theme.Dense(300, 270)
        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Top, .ColumnCount = 1, .RowCount = 5, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0),
            .Height = actionH + kpiH + splitH + tableH + chartH}
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        For Each h In {actionH, kpiH, splitH, tableH, chartH}
            grid.RowStyles.Add(New RowStyle(SizeType.Absolute, h))
        Next
        scroll.Controls.Add(grid)

        ' 1. Action row -------------------------------------------------------
        Dim actionRow As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.PageBg, .Margin = New Padding(inset, 0, inset, 0)}
        Dim lblScope As New Label With {
            .Text = "Your sales today  ·  " & Fmt.Date(DateTime.Now), .Font = Theme.FontBody,
            .ForeColor = Theme.N600, .AutoSize = True, .BackColor = Theme.Clear}
        ' Export the currently shown (filtered) transactions to a CSV file.
        Dim btnExport = AppButton.Create("Export", ButtonVariant.Secondary, Icons.Download, Sub() ExportTransactions())
        Tips.Set(btnExport, "Save the transactions shown below as a CSV file")
        ' Print today's summary: totals by payment method and the transactions
        ' in the current tab (preview first, like every other printout).
        Dim btnPrint = AppButton.Create("Print", ButtonVariant.Secondary, Icons.Print, Sub() PrintTransactions())
        Tips.Set(btnPrint, "Preview and print today's sales by payment method and the transactions listed below")
        ' Start a new transaction — swap the main panel to the POS builder.
        Dim btnNew = AppButton.Create("New Transaction", ButtonVariant.Primary, Icons.Add, Sub() StartNewTransaction())
        actionRow.Controls.AddRange({lblScope, btnPrint, btnExport, btnNew})
        AddHandler actionRow.Resize,
            Sub()
                btnNew.Location = New Point(actionRow.Width - btnNew.Width, 0)
                btnExport.Location = New Point(btnNew.Left - Theme.S2 - btnExport.Width, 0)
                btnPrint.Location = New Point(btnExport.Left - Theme.S2 - btnPrint.Width, 0)
                lblScope.Location = New Point(0, (Theme.ControlH - lblScope.Height) \ 2)
            End Sub
        grid.Controls.Add(actionRow, 0, 0)

        ' 2. KPI row ----------------------------------------------------------
        Dim kpiRow As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 4, .RowCount = 1, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        For i = 0 To 3
            kpiRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25.0F))
        Next
        kpiRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        Dim peso As Func(Of Decimal, String) = If(summaryFailed, Function(v As Decimal) "--", Function(v As Decimal) Fmt.Peso(v))
        Dim count As Func(Of Decimal, String) = If(summaryFailed, Function(v As Decimal) "--", Function(v As Decimal) v.ToString("N0"))
        Dim kpis() As KpiCard = {
            New KpiCard With {.Caption = "Total revenue", .Glyph = Icons.Chart, .ChipTone = Tone.Brand, .Formatter = peso,
                              .Footnote = If(summaryFailed, "Unavailable", "Today, net of refunds"), .Value = dbRevenue},
            New KpiCard With {.Caption = "Transactions", .Glyph = Icons.Document, .ChipTone = Tone.Info, .Formatter = count,
                              .Footnote = If(summaryFailed, "Unavailable", "Today"), .Value = dbTxns},
            New KpiCard With {.Caption = "Avg. order value", .Glyph = Icons.Calculator, .ChipTone = Tone.Neutral, .Formatter = peso,
                              .Footnote = If(summaryFailed, "Unavailable", "Today average"), .Value = dbAvg},
            New KpiCard With {.Caption = "Items sold", .Glyph = Icons.Box, .ChipTone = Tone.Warning, .Formatter = count,
                              .Footnote = If(summaryFailed, "Unavailable", "Units today, less returns"), .Value = dbItems}}
        For i = 0 To 3
            kpis(i).Dock = DockStyle.Fill
            kpis(i).Margin = New Padding(0)
            kpiRow.Controls.Add(kpis(i), i, 0)
        Next
        grid.Controls.Add(kpiRow, 0, 1)

        ' 2b. Total revenue split into Cash / E-Wallet / Cheque ----------------
        grid.Controls.Add(paySplit, 0, 2)
        Try
            paySplit.SetBuckets(PaymentTotals.MyToday())
        Catch ex As Exception
            ErrorLog.Write("SalesPanelBuilder payment split", ex)
            paySplit.SetFailed()
        End Try

        ' 3. Transactions -----------------------------------------------------
        Dim tableCard As New Card With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Title = "Recent transactions"}
        BuildTransactionTable(tableCard)
        grid.Controls.Add(tableCard, 0, 3)

        ' 4. Charts -----------------------------------------------------------
        Dim botRow As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        botRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 58.0F))
        botRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 42.0F))
        botRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        botRow.Controls.Add(BuildTopProductsCard(), 0, 0)
        botRow.Controls.Add(BuildCategoryCard(), 1, 0)
        grid.Controls.Add(botRow, 0, 4)

        container.ResumeLayout()
        container.Refresh()
    End Sub

    ' =========================================================================
    '  TRANSACTION TABLE
    ' =========================================================================
    Private Shared Sub BuildTransactionTable(card As Card)
        Dim layout As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 4, .BackColor = Theme.N0,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        layout.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.ControlH + Theme.S3))   ' filters + search
        layout.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.HeaderRowH))            ' column headers
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))                       ' rows
        layout.RowStyles.Add(New RowStyle(SizeType.Absolute, 30))                          ' footer
        card.Controls.Add(layout)

        ' ── Filter tabs + search ──
        ' Cashier view (Dec 2026): All / Completed / Refunded. Refunded takes in
        ' partially refunded sales too. Held and voided sales are not listed
        ' here at all (see StatusesFor); their database statuses are unchanged.
        Dim filters() As String = {"All", "Completed", "Refunded"}
        Dim toolRow As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0, .Margin = New Padding(0)}
        Dim tabs As New FilterTabs(filters)
        AddHandler tabs.SelectedChanged,
            Sub(s, i)
                _activeFilter = tabs.SelectedText
                RefreshTransactionRows()
            End Sub

        Dim search As New AppTextBox With {.Glyph = Icons.Search, .Placeholder = "Search receipt or product", .Width = Theme.Dense(240, 210)}
        Dim txtSearch As TextBox = search.Field
        AddHandler txtSearch.TextChanged, Sub() RefreshTransactionRowsWithSearch(txtSearch.Text.Trim())
        AddHandler txtSearch.KeyDown,
            Sub(s, e)
                If CType(e, KeyEventArgs).KeyCode = Keys.Escape Then
                    txtSearch.Text = ""
                    RefreshTransactionRows()
                End If
            End Sub
        toolRow.Controls.AddRange({tabs, search})
        AddHandler toolRow.Resize,
            Sub()
                tabs.Location = New Point(0, (Theme.ControlH - tabs.Height) \ 2)
                search.Location = New Point(toolRow.Width - search.Width, 0)
            End Sub
        layout.Controls.Add(toolRow, 0, 0)

        ' ── Column headers ──
        Dim colHeader As New Panel With {.Dock = DockStyle.Fill, .Margin = New Padding(0)}
        _txnColGrid = New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 6, .RowCount = 1,
            .BackColor = Theme.Clear, .Padding = New Padding(Theme.S3, 0, Theme.S3, 0)}
        _txnColGrid.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        For Each cs In ColumnStyles()
            _txnColGrid.ColumnStyles.Add(cs)
        Next
        Dim hdrTxts() As String = {"Receipt #", "Products", "Payment", "Time", "Status", "Amount"}
        Dim hdrAligns() As ContentAlignment = {
            ContentAlignment.MiddleLeft, ContentAlignment.MiddleLeft, ContentAlignment.MiddleLeft,
            ContentAlignment.MiddleLeft, ContentAlignment.MiddleCenter, ContentAlignment.MiddleRight}
        For idx = 0 To hdrTxts.Length - 1
            Dim h = TableStyle.HeaderLabel(hdrTxts(idx), hdrAligns(idx))
            h.Dock = DockStyle.Fill
            _txnColGrid.Controls.Add(h, idx, 0)
        Next
        colHeader.Controls.Add(_txnColGrid)
        TableStyle.StyleHeader(colHeader)
        layout.Controls.Add(colHeader, 0, 1)

        ' ── Data rows ──
        _txnRowList = New CardTableBody With {
            .Dock = DockStyle.Fill, .Margin = New Padding(0),
            .EmptyText = "No transactions yet today.",
            .EmptyGlyph = Icons.History,
            .EmptyHint = "Completed and refunded sales appear here."}
        Dim SyncHeaderGutter As Action =
            Sub()
                Dim sbw As Integer = If(_txnRowList.VerticalScroll.Visible, SystemInformation.VerticalScrollBarWidth, 0)
                If _txnColGrid IsNot Nothing Then _txnColGrid.Padding = New Padding(Theme.S3, 0, Theme.S3 + sbw, 0)
            End Sub
        AddHandler _txnRowList.Layout, Sub() SyncHeaderGutter()
        layout.Controls.Add(_txnRowList, 0, 2)

        ' ── Footer ──
        _lblPaging = New Label With {
            .Text = "Loading transactions...", .Font = Theme.FontSmall, .Dock = DockStyle.Fill,
            .ForeColor = Theme.N500, .TextAlign = ContentAlignment.BottomLeft, .Margin = New Padding(0),
            .BackColor = Theme.N0}
        layout.Controls.Add(_lblPaging, 0, 3)

        ' Load first batch of rows
        RefreshTransactionRows()
    End Sub

    ' Same widths for the header and every row.
    Private Shared Function ColumnStyles() As ColumnStyle()
        Return {
            New ColumnStyle(SizeType.Absolute, 150),
            New ColumnStyle(SizeType.Percent, 100.0F),
            New ColumnStyle(SizeType.Absolute, 100),
            New ColumnStyle(SizeType.Absolute, 90),
            New ColumnStyle(SizeType.Absolute, 120),
            New ColumnStyle(SizeType.Absolute, 130)}
    End Function

    Private Shared Sub RefreshTransactionRowsWithSearch(searchTerm As String)
        If _txnRowList Is Nothing Then Return
        If String.IsNullOrWhiteSpace(searchTerm) Then
            RefreshTransactionRows() : Return
        End If

        _txnRowList.SuspendLayout()
        _txnRowList.Controls.Clear()

        Dim data = LoadSalesFromDb(_activeFilter)
        Dim filtered = data.Where(Function(r)
                                      Return r.TxnNo.IndexOf(searchTerm, StringComparison.OrdinalIgnoreCase) >= 0 OrElse
                   r.Products.IndexOf(searchTerm, StringComparison.OrdinalIgnoreCase) >= 0
                                  End Function).ToArray()

        For Each rd In filtered
            _txnRowList.Controls.Add(BuildSalesRow(rd))
        Next
        For i = _txnRowList.Controls.Count - 1 To 0 Step -1
            _txnRowList.Controls.SetChildIndex(_txnRowList.Controls(i), _txnRowList.Controls.Count - 1 - i)
        Next

        _txnRowList.ResumeLayout()
        _txnRowList.Invalidate(True)

        If _lblPaging IsNot Nothing Then
            _lblPaging.Text = $"Showing {filtered.Length} of {data.Length} transaction(s) matching ""{searchTerm}"""
        End If
    End Sub

    ' ── Refresh rows from DB based on current filter ──────────────────────────
    Private Shared Sub RefreshTransactionRows()
        If _txnRowList Is Nothing Then Return

        _txnRowList.SuspendLayout()
        _txnRowList.Controls.Clear()

        Dim data = LoadSalesFromDb(_activeFilter)

        For Each rd In data
            _txnRowList.Controls.Add(BuildSalesRow(rd))
        Next
        ' Reverse z-order so first item paints on top
        For i = _txnRowList.Controls.Count - 1 To 0 Step -1
            _txnRowList.Controls.SetChildIndex(_txnRowList.Controls(i), _txnRowList.Controls.Count - 1 - i)
        Next

        _txnRowList.ResumeLayout()
        _txnRowList.Invalidate(True)
        TableStyle.RevealRows(_txnRowList)

        If _lblPaging IsNot Nothing Then
            Dim filterSuffix As String = If(_activeFilter = "All", "", " (" & _activeFilter & ")")
            _lblPaging.Text = $"Showing {data.Length} transaction(s){filterSuffix}"
        End If
    End Sub

    ' ── Query sales from DB ───────────────────────────────────────────────────
    ' maxRows: the table shows the latest 50; the printout passes 0 for all.
    Private Shared Function LoadSalesFromDb(Optional statusFilter As String = "All",
                                            Optional maxRows As Integer = 50) As SalesRecord()
        Dim list As New List(Of SalesRecord)
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Dim whereClause As String = "WHERE DATE(s.sale_datetime)=CURDATE() AND s.user_id=@uid " &
                                            "AND s.status IN (" & StatusesFor(statusFilter) & ")"

                Dim sql As String =
                    "SELECT s.sale_id, s.sale_no, s.sale_datetime, s.status, s.total, " &
                    "MAX(pm.name) AS method_name, " &
                    "GROUP_CONCAT(p.name ORDER BY si.line_total DESC SEPARATOR ', ') AS products, " &
                    "MIN(p.color_hex) AS color_hex, " &
                    "COALESCE((SELECT SUM(r.total_refund) FROM returns r WHERE r.sale_id=s.sale_id),0) AS refunded " &
                    "FROM sales s " &
                    "LEFT JOIN payment_methods pm ON pm.method_id=s.method_id " &
                    "JOIN sale_items si ON s.sale_id=si.sale_id " &
                    "JOIN products p ON si.product_id=p.product_id " &
                    whereClause & " GROUP BY s.sale_id ORDER BY s.sale_datetime DESC" &
                    If(maxRows > 0, " LIMIT " & maxRows.ToString(), "")
                Using cmd As New MySqlCommand(sql, conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim colorHex As String = If(IsDBNull(rdr("color_hex")), "", rdr("color_hex").ToString().Trim())
                            Dim swatch As Color = Theme.InfoBorder
                            Try
                                If colorHex.StartsWith("#") Then swatch = ColorTranslator.FromHtml(colorHex)
                            Catch : End Try

                            Dim productNames As String = If(IsDBNull(rdr("products")), "—", rdr("products").ToString())
                            If productNames.Length > 40 Then productNames = productNames.Substring(0, 37) & "..."

                            list.Add(New SalesRecord With {
                                .SaleId = Convert.ToInt64(rdr("sale_id")),
                                .DbStatus = rdr("status").ToString(),
                                .Payment = If(IsDBNull(rdr("method_name")), "—", rdr("method_name").ToString()),
                                .TxnNo = "#" & rdr("sale_no").ToString(),
                                .Products = productNames,
                                .SwatchColor = swatch,
                                .Cashier = "",
                                .Time = CDate(rdr("sale_datetime")).ToString("hh:mm tt"),
                                .Status = DbStatusToDisplay(rdr("status").ToString()),
                                .Amount = CDec(rdr("total")),
                                .Refunded = CDec(rdr("refunded"))
                            })
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ' Return empty list on DB error, but leave a trace.
            ErrorLog.Write("SalesPanelBuilder.LoadSalesFromDb", ex)
        End Try
        Return list.ToArray()
    End Function

    ' ── Status name mapping ───────────────────────────────────────────────────
    ' The UI uses friendly labels ("On Hold") while the database stores compact
    ' codes ("OnHold"). These two helpers keep the two worlds in sync so the
    ' filters actually match rows and the status pill shows the right text.
    ' The statuses each tab lists, as a fixed SQL list (no user input). OnHold
    ' and Voided are never listed on the cashier side.
    Private Shared Function StatusesFor(tab As String) As String
        Select Case tab
            Case "Completed" : Return "'Completed'"
            Case "Refunded" : Return "'Refunded','Partially Refunded'"
            Case Else : Return "'Completed','Partially Refunded','Refunded'"
        End Select
    End Function

    Private Shared Function DbStatusToDisplay(dbStatus As String) As String
        Select Case dbStatus
            Case "OnHold" : Return "On Hold"
            Case "Partially Refunded" : Return "Returned"   ' some items came back; all of them = "Refunded"
            Case Else : Return dbStatus
        End Select
    End Function

    ' ── Export current (filtered) transactions to CSV ─────────────────────────
    Private Shared Sub ExportTransactions()
        Dim data = LoadSalesFromDb(_activeFilter)
        If data.Length = 0 Then
            AppModal.Show("There are no transactions to export for this filter.",
                          "Export", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If

        ' Confirm before exporting.
        If AppModal.Show($"Export {data.Length} transaction(s) shown in this view to a CSV file?",
                         "Export Transactions", MessageBoxButtons.YesNo,
                         MessageBoxIcon.Information) <> DialogResult.Yes Then
            Return
        End If

        Using sfd As New SaveFileDialog()
            sfd.Title = "Export Transactions"
            sfd.RestoreDirectory = True
            sfd.Filter = "CSV file (*.csv)|*.csv"
            sfd.FileName = "transactions_" & DateTime.Now.ToString("yyyyMMdd_HHmm") & ".csv"
            If sfd.ShowDialog() <> DialogResult.OK Then Return

            Try
                Dim sb As New System.Text.StringBuilder()
                sb.AppendLine("Receipt #,Products,Payment,Time,Status,Amount")
                For Each rd In data
                    sb.Append(CsvCell(rd.TxnNo)).Append(","c)
                    sb.Append(CsvCell(rd.Products)).Append(","c)
                    sb.Append(CsvCell(rd.Payment)).Append(","c)
                    sb.Append(CsvCell(rd.Time)).Append(","c)
                    sb.Append(CsvCell(rd.Status)).Append(","c)
                    sb.AppendLine(CsvCell(rd.Amount.ToString("F2")))
                Next
                IO.File.WriteAllText(sfd.FileName, sb.ToString(), System.Text.Encoding.UTF8)

                If AppModal.Show($"Exported {data.Length} transaction(s) to:" &
                                   Environment.NewLine & sfd.FileName & Environment.NewLine &
                                   Environment.NewLine & "Open the file now?",
                                   "Export complete", MessageBoxButtons.YesNo,
                                   MessageBoxIcon.Information) = DialogResult.Yes Then
                    System.Diagnostics.Process.Start(New System.Diagnostics.ProcessStartInfo(sfd.FileName) With {.UseShellExecute = True})
                End If
            Catch ex As Exception
                AppModal.Show("Could not export the file:" & Environment.NewLine & ErrorLog.ForUser(ex), "Export Error",
                                MessageBoxButtons.OK, MessageBoxIcon.Error)
            End Try
        End Using
    End Sub

    ' Quote a CSV field if it contains a comma, quote or line break.
    Private Shared Function CsvCell(value As String) As String
        If value Is Nothing Then Return ""
        If value.IndexOfAny(New Char() {","c, """"c, ChrW(10), ChrW(13)}) >= 0 Then
            Return """" & value.Replace("""", """""") & """"
        End If
        Return value
    End Function

    ' ── Print today's summary + the transactions in the current tab ───────────
    ' Thermal layout through ReceiptPrinter (preview, then print), like the
    ' cash count. Every transaction of the day in the tab is listed, not just
    ' the 50 the table shows.
    Private Shared Sub PrintTransactions()
        Dim buckets As List(Of PaymentTotals.Bucket)
        Try
            buckets = PaymentTotals.MyToday()
        Catch ex As Exception
            AppModal.Show("Could not load today's sales:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Print", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End Try
        Dim data = LoadSalesFromDb(_activeFilter, 0)
        ReceiptPrinter.Preview("Sales Summary", BuildSummaryLines(buckets, data, _activeFilter, Session.CurrentFullName, DateTime.Now),
                               storeName:=StoreSettings.StoreName.ToUpper(),
                               storeTagline:="Sales Summary",
                               [internal]:=True,
                               signers:={"Prepared by", "Verified by"})
    End Sub

    ' The printout's lines (no database or UI, so it can be checked alone).
    Friend Shared Function BuildSummaryLines(buckets As List(Of PaymentTotals.Bucket), data As SalesRecord(),
                                             filter As String, cashier As String, now As DateTime) As List(Of ReceiptPrinter.RLine)
        Dim p As Func(Of Decimal, String) = Function(v) "₱ " & v.ToString("N2")
        Dim lines As New List(Of ReceiptPrinter.RLine)
        lines.Add(New ReceiptPrinter.RLine("Cashier:", cashier))
        lines.Add(New ReceiptPrinter.RLine("Date:", now.ToString("MMM d, yyyy")))
        lines.Add(New ReceiptPrinter.RLine("Printed:", now.ToString("h:mm tt")))
        lines.Add(ReceiptPrinter.Divider())

        ' Same figures as the Sales today card and the breakdown on screen.
        lines.Add(ReceiptPrinter.Section("Sales by payment"))
        Dim net As Decimal = 0D
        For Each b In buckets
            lines.Add(New ReceiptPrinter.RLine(b.Label & " (" & b.Count & ")", p(b.Amount)))
            net += b.Amount
        Next
        lines.Add(ReceiptPrinter.DoubleDivider())
        lines.Add(ReceiptPrinter.Total("NET SALES", p(net)))
        lines.Add(ReceiptPrinter.DoubleDivider())
        lines.Add(New ReceiptPrinter.RLine("Net of refunds. Fully refunded sales are not counted.", , ReceiptPrinter.LineStyle.Muted))
        lines.Add(ReceiptPrinter.Divider())

        ' The transactions in the tab the cashier is looking at.
        Dim tabName As String = If(String.IsNullOrWhiteSpace(filter), "All", filter)
        lines.Add(ReceiptPrinter.Section("Transactions - " & tabName & " (" & data.Length & ")"))
        If data.Length = 0 Then
            lines.Add(New ReceiptPrinter.RLine("(no transactions)", , ReceiptPrinter.LineStyle.Muted))
        Else
            Dim gross As Decimal = 0D, refunds As Decimal = 0D
            ' Oldest first, the order they happened.
            For i = data.Length - 1 To 0 Step -1
                Dim rd = data(i)
                lines.Add(New ReceiptPrinter.RLine(rd.Time & "  " & rd.TxnNo, p(rd.Amount)))
                Dim detail As String = "  " & rd.Payment & " - " & rd.Status
                lines.Add(New ReceiptPrinter.RLine(detail, If(rd.Refunded > 0D, "- " & p(rd.Refunded), "")))
                gross += rd.Amount
                refunds += rd.Refunded
            Next
            lines.Add(ReceiptPrinter.Divider())
            lines.Add(New ReceiptPrinter.RLine("Total of listed", p(gross)))
            lines.Add(New ReceiptPrinter.RLine("Less refunds", "- " & p(refunds)))
            lines.Add(New ReceiptPrinter.RLine("Net of listed", p(gross - refunds), ReceiptPrinter.LineStyle.Bold))
        End If
        Return lines
    End Function

    ' ── New Transaction → swap the main panel to the POS builder ──────────────
    Private Shared Sub StartNewTransaction()
        If _container Is Nothing Then Return

        ' Route through the sidebar's New Transaction button so the active-highlight
        ' moves off "Sales History" and onto "New Transaction" (SetActive runs there).
        Dim frm = TryCast(_container.FindForm(), POS_STAFF)
        If frm IsNot Nothing Then
            ScreenHost.Press(frm.transaction)
            Return
        End If

        ' Fallback if the form can't be resolved — load the panel directly.
        _container.SuspendLayout()
        _container.Controls.Clear()
        TransactionPanelBuilder.LoadTransaction(_container)
        _container.ResumeLayout()
        _container.Refresh()
    End Sub

    ' ── Single transaction row ────────────────────────────────────────────────
    Private Shared Function BuildSalesRow(rd As SalesRecord) As Panel
        Dim rowPanel As New Panel With {
            .Height = Theme.RowH, .Dock = DockStyle.Top, .BackColor = Theme.N0,
            .Margin = New Padding(0), .Padding = New Padding(Theme.S3, 0, Theme.S3, 0)}
        TableStyle.AttachDivider(rowPanel)

        Dim rowGrid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear, .ColumnCount = 6, .RowCount = 1, .Margin = New Padding(0)}
        rowGrid.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        For Each cs In ColumnStyles()
            rowGrid.ColumnStyles.Add(cs)
        Next

        rowGrid.Controls.Add(New Label With {
            .Text = rd.TxnNo, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .Font = Theme.FontBodyStrong, .ForeColor = Theme.Brand700, .BackColor = Theme.Clear,
            .AutoEllipsis = True, .UseMnemonic = False}, 0, 0)

        ' Products, led by a swatch of the first product's colour.
        Dim prodCell As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear}
        Dim swatch As Color = rd.SwatchColor
        AddHandler prodCell.Paint,
            Sub(s, e)
                Surface.HighQuality(e.Graphics)
                Dim r As New Rectangle(0, (prodCell.Height - 12) \ 2, 12, 12)
                Surface.Fill(e.Graphics, r, Theme.RadiusXs, swatch)
                Surface.Stroke(e.Graphics, r, Theme.RadiusXs, Theme.N300)
            End Sub
        prodCell.Controls.Add(New Label With {
            .Text = rd.Products, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .Font = Theme.FontBody, .ForeColor = Theme.N800, .BackColor = Theme.Clear,
            .Padding = New Padding(18, 0, 0, 0), .AutoEllipsis = True, .UseMnemonic = False})
        rowGrid.Controls.Add(prodCell, 1, 0)

        rowGrid.Controls.Add(New Label With {
            .Text = rd.Payment, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .Font = Theme.FontBody, .ForeColor = Theme.N700, .BackColor = Theme.Clear,
            .AutoEllipsis = True, .UseMnemonic = False}, 2, 0)

        rowGrid.Controls.Add(New Label With {
            .Text = rd.Time, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .Font = Theme.FontBody, .ForeColor = Theme.N600, .BackColor = Theme.Clear}, 3, 0)

        ' Status pill (one mapping for the whole app: StatusBadge.ToneFor).
        Dim pillWrap As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear}
        Dim badge As New StatusBadge With {.Text = rd.Status}
        If rd.Status = "Returned" Then badge.BadgeTone = Tone.Info   ' blue, apart from Refunded
        pillWrap.Controls.Add(badge)
        AddHandler pillWrap.Resize, Sub() badge.Location = New Point((pillWrap.Width - badge.Width) \ 2, (pillWrap.Height - badge.Height) \ 2)
        rowGrid.Controls.Add(pillWrap, 4, 0)

        Dim isVoided As Boolean = (rd.Status = "Voided")
        rowGrid.Controls.Add(New Label With {
            .Text = Fmt.Peso(rd.Amount), .Dock = DockStyle.Fill,
            .TextAlign = ContentAlignment.MiddleRight,
            .Font = If(isVoided, Theme.GetFont("Segoe UI", 9.5F, FontStyle.Strikeout), Theme.FontBodyStrong),
            .ForeColor = If(isVoided, Theme.N500, Theme.N900), .BackColor = Theme.Clear}, 5, 0)

        rowPanel.Controls.Add(rowGrid)
        TableStyle.AttachRowHover(rowPanel)
        Return rowPanel
    End Function

    ' =========================================================================
    '  TOP PRODUCTS BAR CHART CARD  (DB-backed)
    ' =========================================================================
    Private Shared Function BuildTopProductsCard() As Panel
        Dim card As New Card With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Title = "Top products today",
                                   .Subtitle = "By revenue, all registers"}

        ' Load top products from DB
        Dim bars As New List(Of (name As String, pct As Double, label As String, clr As Color))
        Dim palette() As Color = Theme.ChartSeries

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT p.name, COALESCE(SUM(si.line_total),0) AS rev " &
                    "FROM sale_items si " &
                    "JOIN products p ON si.product_id=p.product_id " &
                    "JOIN sales s ON si.sale_id=s.sale_id " &
                    "WHERE DATE(s.sale_datetime)=CURDATE() AND s.status IN ('Completed','Partially Refunded') " &
                    "GROUP BY p.product_id ORDER BY rev DESC LIMIT 4", conn)
                    Using rdr = cmd.ExecuteReader()
                        Dim maxRev As Decimal = 1
                        Dim rows As New List(Of (String, Decimal))
                        While rdr.Read()
                            Dim rev = CDec(rdr("rev"))
                            rows.Add((rdr("name").ToString(), rev))
                            If rev > maxRev Then maxRev = rev
                        End While
                        For i = 0 To rows.Count - 1
                            bars.Add((rows(i).Item1, CDbl(rows(i).Item2 / maxRev), Fmt.Peso(rows(i).Item2), palette(Math.Min(i, palette.Length - 1))))
                        Next
                    End Using
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.WarnUser("SalesPanelBuilder.BuildTopProductsCard", swallowed)
        End Try

        Dim barArea As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0}
        Dim capBars = bars
        Dim rowHOf As Func(Of Integer) = Function() Math.Min(Theme.Dense(44, 38), Math.Max(24, barArea.Height \ Math.Max(1, capBars.Count)))
        AddHandler barArea.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                If capBars.Count = 0 Then
                    ChartStyle.DrawEmpty(g, barArea.ClientRectangle, "No sales today")
                    Return
                End If
                Surface.HighQuality(g)
                Dim prog As Double = ChartStyle.Progress(barArea)
                Dim hover As Integer = ChartStyle.HoverIndex(barArea)
                Dim rowH As Integer = rowHOf()
                Dim labelW As Integer = 120
                Dim valW As Integer = 96
                Dim trackX As Integer = labelW + Theme.S2
                Dim trackW As Integer = Math.Max(10, barArea.Width - labelW - valW - Theme.S4)
                For i = 0 To capBars.Count - 1
                    Dim b = capBars(i)
                    Dim midY As Integer = i * rowH + rowH \ 2
                    TextRenderer.DrawText(g, b.name, Theme.FontBody, New Rectangle(0, midY - 10, labelW, 20),
                                          If(i = hover, Theme.N900, Theme.N700), Surface.TextLeft)
                    Dim trackRect As New Rectangle(trackX, midY - 5, trackW, 10)
                    Surface.Fill(g, trackRect, Theme.RadiusXs, Theme.N100)
                    Dim fillW As Integer = CInt(trackW * b.pct * prog)
                    If fillW > 1 Then
                        Surface.Fill(g, New Rectangle(trackX, midY - 5, fillW, 10), Theme.RadiusXs,
                                     If(hover >= 0 AndAlso i <> hover, Theme.Mix(b.clr, Theme.N0, 0.45), b.clr))
                    End If
                    TextRenderer.DrawText(g, b.label, Theme.FontBodyStrong,
                        New Rectangle(trackX + trackW + Theme.S2, midY - 10, valW, 20), Theme.N900, Surface.TextRight)
                Next
                If hover >= 0 AndAlso hover < capBars.Count Then
                    Dim b = capBars(hover)
                    Dim midY As Integer = hover * rowH + rowH \ 2
                    ChartStyle.Tooltip(g, New Point(trackX + CInt(trackW * b.pct), midY - 6), b.name, b.label,
                                       barArea.ClientRectangle, b.clr)
                End If
            End Sub
        ChartStyle.TrackHover(barArea, Function(p) If(capBars.Count = 0, -1, If(p.Y \ rowHOf() < capBars.Count, p.Y \ rowHOf(), -1)))
        ChartStyle.GrowIn(barArea)

        card.Controls.Add(barArea)
        Return card
    End Function

    ' =========================================================================
    '  SALES BY CATEGORY DONUT CARD  (DB-backed)
    ' =========================================================================
    Private Shared Function BuildCategoryCard() As Panel
        Dim card As New Card With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Title = "Sales by category",
                                   .Subtitle = "Share of items sold today"}

        Dim palette() As Color = Theme.ChartSeries
        Dim cats As New List(Of (name As String, pct As Integer, clr As Color))

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT c.name, COUNT(si.sale_item_id) AS cnt " &
                    "FROM sale_items si " &
                    "JOIN products p ON si.product_id=p.product_id " &
                    "JOIN categories c ON p.category_id=c.category_id " &
                    "JOIN sales s ON si.sale_id=s.sale_id " &
                    "WHERE DATE(s.sale_datetime)=CURDATE() AND s.status IN ('Completed','Partially Refunded') " &
                    "GROUP BY c.category_id ORDER BY cnt DESC LIMIT 4", conn)
                    Using rdr = cmd.ExecuteReader()
                        Dim total As Integer = 0
                        Dim rows As New List(Of (String, Integer))
                        While rdr.Read()
                            Dim cnt = CInt(rdr("cnt"))
                            rows.Add((rdr("name").ToString(), cnt))
                            total += cnt
                        End While
                        For i = 0 To rows.Count - 1
                            Dim pct = If(total > 0, CInt(rows(i).Item2 * 100 / total), 0)
                            cats.Add((rows(i).Item1, pct, palette(Math.Min(i, palette.Length - 1))))
                        Next
                    End Using
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.WarnUser("SalesPanelBuilder.BuildCategoryCard", swallowed)
        End Try

        Dim area As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0}
        Dim capCats = cats
        Dim donutRect As Func(Of Rectangle) =
            Function()
                Dim d As Integer = Math.Max(40, Math.Min(area.Height - 8, 150))
                Return New Rectangle(area.Width - d - Theme.S2, (area.Height - d) \ 2, d, d)
            End Function
        AddHandler area.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                If capCats.Count = 0 Then
                    ChartStyle.DrawEmpty(g, area.ClientRectangle, "No sales today")
                    Return
                End If
                Surface.HighQuality(g)
                Dim prog As Double = ChartStyle.Progress(area)
                Dim hover As Integer = ChartStyle.HoverIndex(area)
                Dim r = donutRect()
                Dim startAngle As Single = -90
                For i = 0 To capCats.Count - 1
                    Dim sweep = CSng(capCats(i).pct / 100.0 * 360 * prog)
                    Dim pr As Rectangle = r
                    If i = hover Then pr.Inflate(4, 4)
                    Using br As New SolidBrush(capCats(i).clr) : g.FillPie(br, pr, startAngle, sweep) : End Using
                    startAngle += sweep
                Next
                Dim hole As Rectangle = r
                hole.Inflate(-r.Width \ 4, -r.Height \ 4)
                Using br As New SolidBrush(Theme.N0) : g.FillEllipse(br, hole) : End Using
                ' Legend, left of the donut.
                Dim ly As Integer = (area.Height - capCats.Count * 26) \ 2
                For i = 0 To capCats.Count - 1
                    Using br As New SolidBrush(capCats(i).clr) : g.FillEllipse(br, 0, ly + 7, 9, 9) : End Using
                    TextRenderer.DrawText(g, capCats(i).name, Theme.FontBody, New Rectangle(16, ly, r.Left - 70, 22),
                                          If(i = hover, Theme.N900, Theme.N700), Surface.TextLeft)
                    TextRenderer.DrawText(g, capCats(i).pct & "%", Theme.FontBodyStrong, New Rectangle(r.Left - 60, ly, 44, 22),
                                          Theme.N900, Surface.TextRight)
                    ly += 26
                Next
            End Sub
        ' Hover a legend line or a slice.
        ChartStyle.TrackHover(area,
            Function(p)
                If capCats.Count = 0 Then Return -1
                Dim r = donutRect()
                If p.X < r.Left - 8 Then
                    Dim ly As Integer = (area.Height - capCats.Count * 26) \ 2
                    Dim i As Integer = (p.Y - ly) \ 26
                    Return If(p.Y >= ly AndAlso i < capCats.Count, i, -1)
                End If
                Dim dx = p.X - (r.X + r.Width / 2.0), dy = p.Y - (r.Y + r.Height / 2.0)
                If Math.Sqrt(dx * dx + dy * dy) > r.Width / 2.0 Then Return -1
                Dim ang As Double = (Math.Atan2(dy, dx) * 180 / Math.PI + 90 + 360) Mod 360
                Dim acc As Double = 0
                For i = 0 To capCats.Count - 1
                    acc += capCats(i).pct / 100.0 * 360
                    If ang <= acc Then Return i
                Next
                Return -1
            End Function)
        ChartStyle.GrowIn(area)

        card.Controls.Add(area)
        Return card
    End Function
End Class
