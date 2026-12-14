Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  InventoryHomePanelBuilder  —  the Inventory dashboard
'
'    1. Greeting + a restock badge (the clock is in the shell's top bar)
'    2. Four KPI cards (Total / In Stock / Low / Out) -> Item List, filtered
'    3. Two charts (owner's revision, Nov 2026 -- they replace the Quick
'       Actions bar and the Low & Out of Stock / Recent Stock Movements lists):
'         Low & Out of Stock      items at or below restock level, worst first;
'                                 click a bar -> Stock Adjustment for that item
'         Stock Movements         stock in / out per day, last 14 days, from the
'                                 stock_movements rows the old list showed;
'                                 click -> Transaction History
'
'  The low / out rule is LowStockAlert.NeedsRestock (at, or within 25%
'  above, the restock level) -- the same rule as the Low Stock Alerts badge,
'  Item List, Stock Levels and Admin -- so the chart lists exactly the items
'  the Low + Out cards count, and the badge number agrees with them. Movement totals leave dock receipts out, like every other
'  movement total (see InventoryMovements).
'
'  Everything sizes to the screen: the chart row takes whatever height is
'  left below the stat cards (never less than CHART_MIN_H), so on a laptop
'  the whole dashboard fits without scrolling.
' =============================================================================
Public Class InventoryHomePanelBuilder

    Private Const MOVE_DAYS As Integer = 14
    Private Const LOW_ROWS As Integer = 8
    Private Const CHART_MIN_H As Integer = 360

    ' Kept for INVENTORY_STAFF, which calls StopTimer before every screen
    ' switch; the clock it drove now lives in the shell's top bar.
    Private Shared clockTimer As Timer
    Private Shared shiftStartTime As DateTime

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Class DashData
        Public Total As Integer
        Public InStock As Integer
        Public Low As Integer
        Public Out As Integer
        Public LowItems As New List(Of LowStockChart.Item)
        Public Days As New List(Of MovementChart.DayPoint)
        Public Failed As Boolean
    End Class

    Private Shared Function LoadData() As DashData
        Dim d As New DashData()
        ' Every day of the window, so a quiet day still gets its slot.
        Dim first As Date = Date.Today.AddDays(-(MOVE_DAYS - 1))
        For i As Integer = 0 To MOVE_DAYS - 1
            d.Days.Add(New MovementChart.DayPoint With {.Day = first.AddDays(i)})
        Next

        Try
            Using conn = Db.GetConnection()
                conn.Open()

                Dim needs As String = LowStockAlert.NeedsRestockSql()
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) AS total, " &
                    " COALESCE(SUM(CASE WHEN NOT " & needs & " THEN 1 ELSE 0 END), 0) AS in_stock, " &
                    " COALESCE(SUM(CASE WHEN " & needs & " AND stock_qty > 0 THEN 1 ELSE 0 END), 0) AS low_stock, " &
                    " COALESCE(SUM(CASE WHEN stock_qty <= 0 THEN 1 ELSE 0 END), 0) AS out_stock " &
                    "FROM products WHERE is_active = 1", conn)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            d.Total = SafeInt(rdr("total"))
                            d.InStock = SafeInt(rdr("in_stock"))
                            d.Low = SafeInt(rdr("low_stock"))
                            d.Out = SafeInt(rdr("out_stock"))
                        End If
                    End Using
                End Using

                ' Worst first: furthest below restock level, then fewest on hand.
                Using cmd As New MySqlCommand(
                    "SELECT product_id, name, sku, stock_qty, reorder_level " &
                    "FROM products WHERE is_active = 1 AND " & needs & " " &
                    "ORDER BY (stock_qty <= 0) DESC, stock_qty / GREATEST(reorder_level, 1) ASC, name ASC " &
                    "LIMIT @lim", conn)
                    cmd.Parameters.AddWithValue("@lim", LOW_ROWS)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            d.LowItems.Add(New LowStockChart.Item With {
                                .ProductId = SafeInt(rdr("product_id")),
                                .Name = rdr("name").ToString(),
                                .Sku = If(IsDBNull(rdr("sku")), "", rdr("sku").ToString()),
                                .Qty = SafeInt(rdr("stock_qty")),
                                .Restock = SafeInt(rdr("reorder_level"))
                            })
                        End While
                    End Using
                End Using

                Using cmd As New MySqlCommand(
                    "SELECT DATE(m.created_at) AS d, " &
                    " COALESCE(SUM(CASE WHEN m.qty_change > 0 THEN m.qty_change END), 0) AS ins, " &
                    " COALESCE(SUM(CASE WHEN m.qty_change < 0 THEN m.qty_change END), 0) AS outs " &
                    "FROM stock_movements m " &
                    "WHERE m.created_at >= @from AND NOT " & InventoryMovements.DOCK_SQL & " " &
                    "GROUP BY DATE(m.created_at)", conn)
                    cmd.Parameters.AddWithValue("@from", first)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim day As Date = Convert.ToDateTime(rdr("d")).Date
                            Dim slot = d.Days.FirstOrDefault(Function(p) p.Day = day)
                            If slot IsNot Nothing Then
                                slot.UnitsIn = SafeInt(rdr("ins"))
                                slot.UnitsOut = SafeInt(rdr("outs"))
                            End If
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            d.Failed = True
            AppModal.Show(
                "Dashboard data could not be loaded." & Environment.NewLine &
                "Check your database connection and try again." & Environment.NewLine & Environment.NewLine &
                ErrorLog.ForUser(ex),
                "Load Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
        Return d
    End Function

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadHome(container As Panel, shiftStart As DateTime)
        shiftStartTime = shiftStart
        StopTimer()

        container.SuspendLayout()
        container.Controls.Clear()
        container.BackColor = Theme.PageBg

        Dim data As DashData = LoadData()

        ' The cards keep Card.Inset round their shape for the shadow, so the
        ' page padding is reduced by it and the insets make the gaps.
        Dim inset As Integer = Card.Inset
        Dim pad As Integer = Math.Max(0, Theme.PagePad - inset)
        Dim scroll As New Panel With {
            .Dock = DockStyle.Fill, .AutoScroll = True, .BackColor = Theme.PageBg,
            .Padding = New Padding(pad, Math.Max(0, Theme.Dense(Theme.S5, Theme.S3) - inset), pad, pad)}
        container.Controls.Add(scroll)

        Dim headerH As Integer = Theme.Dense(68, 60)
        Dim kpiH As Integer = Theme.KpiH + inset * 2
        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Top, .ColumnCount = 1, .RowCount = 3, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0),
            .Height = headerH + kpiH + CHART_MIN_H}
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, headerH))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, kpiH))
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        scroll.Controls.Add(grid)

        ' ── 1. GREETING + RESTOCK BADGE ──────────────────────────────────────
        ' The shell's top bar has the live clock, so the page no longer keeps one.
        Dim firstName As String = If(Session.CurrentFullName, "")
        If firstName.Contains(" ") Then firstName = firstName.Split(" "c)(0)
        Dim header As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.PageBg, .Margin = New Padding(inset, 0, inset, 0)}
        Dim lblGreet As New Label With {
            .Text = Fmt.Greeting() & If(firstName <> "", ", " & firstName, ""),
            .Font = Theme.Semibold(Theme.Dense(18, 16)),
            .ForeColor = Theme.N900, .AutoSize = True, .Location = New Point(0, 0), .UseMnemonic = False}
        Dim lblDate As New Label With {
            .Text = DateTime.Now.ToString("dddd") & ", " & Fmt.Date(DateTime.Now) & "   ·   Inventory",
            .Font = Theme.FontBody, .ForeColor = Theme.N500, .AutoSize = True,
            .Location = New Point(1, lblGreet.Bottom + 2)}
        Dim need As Integer = data.Low + data.Out
        Dim badgeText As String
        Dim badgeTone As Tone
        If data.Failed Then
            badgeText = "Figures unavailable" : badgeTone = Tone.Neutral
        ElseIf need = 0 Then
            badgeText = "All stocked" : badgeTone = Tone.Success
        Else
            badgeText = need & If(need = 1, " item needs", " items need") & " restocking"
            badgeTone = If(data.Out > 0, Tone.Danger, Tone.Warning)
        End If
        Dim stockBadge As New StatusBadge With {.Text = badgeText, .BadgeTone = badgeTone, .Cursor = Cursors.Hand}
        AddHandler stockBadge.Click, Sub() NavigateFromHome(stockBadge, "lowStock")
        header.Controls.AddRange({lblGreet, lblDate, stockBadge})
        AddHandler header.Resize,
            Sub()
                lblDate.Top = lblGreet.Bottom + 2
                stockBadge.Location = New Point(header.Width - stockBadge.Width,
                                                lblGreet.Top + (lblGreet.Height - stockBadge.Height) \ 2)
            End Sub
        grid.Controls.Add(header, 0, 0)

        ' ── 2. KPI ROW -> Item List, filtered ────────────────────────────────
        Dim kpiRow As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 4, .RowCount = 1, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        For i = 0 To 3
            kpiRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25.0F))
        Next
        kpiRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        Dim kpis() As (caption As String, value As Integer, foot As String, glyph As String, tone As Tone, target As String) = {
            ("Total products", data.Total, "Active items", Icons.Box, Tone.Brand, ""),
            ("In stock", data.InStock, "Comfortably above restock", Icons.Completed, Tone.Success, "in"),
            ("Low stock", data.Low, "At or near restock level", Icons.Warning, Tone.Warning, "low"),
            ("Out of stock", data.Out, "Zero on hand", Icons.ErrorBadge, Tone.Danger, "out")
        }
        For i As Integer = 0 To 3
            Dim k = kpis(i)
            Dim card As New KpiCard With {
                .Dock = DockStyle.Fill, .Margin = New Padding(0), .Caption = k.caption,
                .Glyph = k.glyph, .ChipTone = k.tone, .Footnote = k.foot, .Clickable = True}
            If data.Failed Then card.Formatter = Function(v) "—"
            card.Value = k.value
            Tips.Set(card, "Open the Item List" & If(k.target = "", "", " filtered to " & k.caption.ToLowerInvariant()))
            Dim capStatus As String = k.target
            AddHandler card.Click, Sub(s, e) OpenItemListFiltered(CType(s, Control), "", capStatus)
            kpiRow.Controls.Add(card, i, 0)
        Next
        grid.Controls.Add(kpiRow, 0, 1)

        ' ── 3. CHART ROW ─────────────────────────────────────────────────────
        Dim chartRow As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        chartRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        chartRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        chartRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        ' Low & Out of Stock
        Dim lowChart As New LowStockChart With {.Dock = DockStyle.Fill}
        lowChart.SetItems(data.LowItems)
        AddHandler lowChart.ItemClicked, Sub(pid As Integer) OpenStockAdjustment(lowChart, pid)
        Dim lowSub As String
        If need = 0 Then
            lowSub = "Nothing at or near its restock level"
        ElseIf need > data.LowItems.Count Then
            ' The chart shows as many of the worst as fit the card, which can be
            ' fewer than were loaded ("Worst 8 of 12" over seven rows), so the
            ' total is stated and "View all" lists every one.
            lowSub = need & " items, worst first  ·  line = stock now, end of bar = restock level"
        Else
            lowSub = need & If(need = 1, " item", " items") & "  ·  line = stock now, end of bar = restock level"
        End If
        chartRow.Controls.Add(MakeChartCard("Low & Out of Stock", lowSub, Icons.Warning,
                                            If(data.Out > 0, Tone.Danger, Tone.Warning), lowChart,
                                            "View all", Sub() NavigateFromHome(lowChart, "lowStock")), 0, 0)

        ' Stock Movements
        Dim moveChart As New MovementChart With {.Dock = DockStyle.Fill}
        moveChart.SetDays(data.Days)
        AddHandler moveChart.ChartClicked, Sub() NavigateFromHome(moveChart, "history")
        chartRow.Controls.Add(MakeChartCard("Stock Movements",
                                            "Units in and out per day, last " & MOVE_DAYS & " days",
                                            Icons.Sync, Tone.Info, moveChart,
                                            "History", Sub() NavigateFromHome(moveChart, "history")), 1, 0)
        grid.Controls.Add(chartRow, 0, 2)

        ' ── LAYOUT ───────────────────────────────────────────────────────────
        ' The chart row fills the height left on screen, down to CHART_MIN_H,
        ' so on a laptop the whole dashboard fits without scrolling.
        Dim layoutAll As Action =
            Sub()
                Dim avail As Integer = scroll.ClientSize.Height - scroll.Padding.Vertical
                grid.Height = Math.Max(headerH + kpiH + CHART_MIN_H, avail)
            End Sub
        AddHandler scroll.Resize, Sub() layoutAll()
        layoutAll()

        container.ResumeLayout(True)
        layoutAll()
    End Sub

    ' A card: chip + title + subtitle, a link at the right, then the chart
    ' filling the rest.
    Private Shared Function MakeChartCard(title As String, subtitle As String, glyph As String, tone As Tone,
                                          chart As Control, linkText As String, onLink As Action) As Card
        Dim card As New Card With {.Dock = DockStyle.Fill, .Margin = New Padding(0)}
        ' Inside the white shape, clear of its rounded corners.
        card.Padding = New Padding(Card.Inset + 1, Card.Inset - 1, Card.Inset + 1, Card.Inset + Theme.RadiusLg \ 2)

        Dim lnk As AppButton = AppButton.Create(linkText, ButtonVariant.Ghost, "", Sub() onLink(), AppButtonSize.Sm)
        lnk.TabStop = False
        lnk.SurfaceColor = Theme.N0
        Dim header As Panel = CardHeader.Create(title, glyph, subtitle, tone, lnk.Width + Theme.S4)
        header.Controls.Add(lnk)
        AddHandler header.Resize,
            Sub() lnk.Location = New Point(header.Width - lnk.Width - Theme.S3, (header.Height - lnk.Height) \ 2)

        Dim body As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.N0,
            .Padding = New Padding(Theme.S4, Theme.S3, Theme.S4, Theme.S3)}
        body.Controls.Add(chart)
        card.Controls.Add(body)
        card.Controls.Add(header)
        Return card
    End Function

    ' =========================================================================
    '  HELPERS
    ' =========================================================================
    Private Shared Sub NavigateFromHome(host As Control, target As String)
        Try
            Dim frm = TryCast(host.FindForm(), INVENTORY_STAFF)
            If frm Is Nothing Then Return
            Select Case target
                Case "lowStock" : ScreenHost.Press(frm.lowStock)
                Case "history" : frm.OpenHistory()
            End Select
        Catch ex As Exception
            AppModal.Show("Could not open that section:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Navigation Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Sub OpenStockAdjustment(host As Control, productId As Integer)
        Try
            Dim frm = TryCast(host.FindForm(), INVENTORY_STAFF)
            If frm IsNot Nothing Then frm.OpenStockAdjustmentFor(productId)
        Catch ex As Exception
            AppModal.Show("Could not open Stock Adjustment:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Navigation Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Sub OpenItemListFiltered(host As Control, category As String, status As String)
        Try
            Dim frm = TryCast(host.FindForm(), INVENTORY_STAFF)
            If frm Is Nothing Then Return
            frm.OpenItemListFiltered(category, status)
        Catch ex As Exception
            AppModal.Show("Could not open Item List:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Navigation Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Function SafeInt(o As Object) As Integer
        If o Is Nothing OrElse IsDBNull(o) Then Return 0
        Dim n As Integer
        If Integer.TryParse(o.ToString(), n) Then Return n
        Dim dbl As Double
        If Double.TryParse(o.ToString(), dbl) Then Return CInt(dbl)
        Return 0
    End Function

    Public Shared Sub StopTimer()
        If clockTimer IsNot Nothing Then
            clockTimer.Stop()
            clockTimer.Dispose()
            clockTimer = Nothing
        End If
    End Sub

    Private Sub InventoryHomePanelBuilder_Load(sender As Object, e As EventArgs) Handles MyBase.Load
    End Sub
End Class
