Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  InventoryHomePanelBuilder  —  the Inventory dashboard
'
'    1. Greeting + a restock badge (the clock is in the shell's top bar)
'    2. Four KPI cards (Total / In Stock / Low / Out) -> Item List, filtered
'    3. "Waiting on you" strip (Dec 2026): deliveries on the way -> Receive
'       Goods, units at the dock -> Incoming Stock, units moved today ->
'       Transaction History. A breathing dot when there is work; a check
'       when there is none.
'    4. Two charts (owner's revision, Nov 2026 -- they replace the Quick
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
'  LIVE: every 30 s the page checks a small signature (stock counts, newest
'  movement, open orders) and redraws only when something changed. The timer
'  is the one INVENTORY_STAFF stops before every screen switch (StopTimer).
'
'  Opening stock (movement_type 'Initial' / reference 'newitem') is left out
'  of the movement chart: it is the quantity an item was set up with, not
'  stock moving, and one setup day dwarfed every real day on the axis.
'
'  Everything sizes to the screen: the chart row takes whatever height is
'  left below the stat cards (never less than CHART_MIN_H), so on a laptop
'  the whole dashboard fits without scrolling.
' =============================================================================
Public Class InventoryHomePanelBuilder

    Private Const MOVE_DAYS As Integer = 14
    Private Const LOW_ROWS As Integer = 8
    Private Const CHART_MIN_H As Integer = 330
    Private Const LIVE_MS As Integer = 30000

    ' Opening stock is how an item was set up, not stock moving.
    Private Const NOT_OPENING_SQL As String =
        "NOT (m.movement_type = 'Initial' OR COALESCE(m.reference_type,'') = 'newitem')"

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
        Public OnTheWay As Integer           ' POs ordered, not fully received
        Public ToPutAway As Integer          ' units at the dock, not yet shelved
        Public ToPutAwayPos As Integer       ' ...on this many POs
        Public InToday As Integer
        Public OutToday As Integer
        Public Signature As String = ""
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
                    "AND " & NOT_OPENING_SQL & " " &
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

                ' ── Waiting on you ──────────────────────────────────────────
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM purchase_orders WHERE status IN ('Ordered','Partially Received')", conn)
                    d.OnTheWay = SafeInt(cmd.ExecuteScalar())
                End Using
                ' Same pending rule as Incoming Stock (InventoryPutAwayPanelBuilder).
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(p.pend), 0) AS units, COUNT(*) AS pos FROM (" &
                    " SELECT po.po_id, SUM(COALESCE(sm_agg.recv, 0) - poi.shelved_qty) AS pend " &
                    " FROM purchase_orders po JOIN po_items poi ON poi.po_id = po.po_id " &
                    " LEFT JOIN (SELECT reference_id AS po_id, product_id, SUM(qty_change) AS recv " &
                    "            FROM stock_movements WHERE reference_type = 'receive' AND movement_type = 'Purchase' " &
                    "            GROUP BY reference_id, product_id) sm_agg " &
                    "   ON sm_agg.po_id = po.po_id AND sm_agg.product_id = poi.product_id " &
                    " WHERE po.status IN ('Ordered','Partially Received','Received') " &
                    " GROUP BY po.po_id HAVING pend > 0) p", conn)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            d.ToPutAway = SafeInt(rdr("units"))
                            d.ToPutAwayPos = SafeInt(rdr("pos"))
                        End If
                    End Using
                End Using
                Dim today = d.Days.LastOrDefault()
                If today IsNot Nothing AndAlso today.Day = Date.Today Then
                    d.InToday = today.UnitsIn
                    d.OutToday = -today.UnitsOut
                End If
                Using cmd As New MySqlCommand("SELECT COALESCE(MAX(movement_id), 0) FROM stock_movements", conn)
                    d.Signature = String.Join("|", d.Total, d.InStock, d.Low, d.Out, d.OnTheWay, d.ToPutAway,
                                              SafeInt(cmd.ExecuteScalar()))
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
        Dim todoH As Integer = 64 + inset * 2
        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Top, .ColumnCount = 1, .RowCount = 4, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0),
            .Height = headerH + kpiH + todoH + CHART_MIN_H}
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, headerH))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, kpiH))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, todoH))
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
        ' "● Live · updated 10:24 AM" under the badge; the dot breathes.
        Dim loadedAt As DateTime = DateTime.Now
        Dim live As New BufferedPanel With {.Size = New Size(200, 18), .BackColor = Theme.Clear}
        AddHandler live.Paint,
            Sub(sn, ev)
                Dim g = ev.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim txt As String = "Live  ·  updated " & loadedAt.ToString("h:mm tt")
                Dim tw As Integer = TextRenderer.MeasureText(txt, Theme.Regular(8.5F)).Width
                Dim tx As Integer = live.Width - tw
                TextRenderer.DrawText(g, txt, Theme.Regular(8.5F), New Point(tx, 1), Theme.N500)
                If Motion.Enabled Then
                    Dim ph As Double = Motion.Phase(1800)
                    Dim r As Single = CSng(3 + 4 * ph)
                    Using br As New SolidBrush(Theme.Alpha(Theme.Success, CInt(120 * (1 - ph))))
                        g.FillEllipse(br, tx - 9 - r, 9 - r, r * 2, r * 2)
                    End Using
                End If
                Using br As New SolidBrush(Theme.Success)
                    g.FillEllipse(br, tx - 13.0F, 5.0F, 8, 8)
                End Using
            End Sub
        Motion.Ticker(live, 60)
        header.Controls.AddRange({lblGreet, lblDate, stockBadge, live})
        AddHandler header.Resize,
            Sub()
                lblDate.Top = lblGreet.Bottom + 2
                stockBadge.Location = New Point(header.Width - stockBadge.Width,
                                                lblGreet.Top + (lblGreet.Height - stockBadge.Height) \ 2)
                live.Location = New Point(header.Width - live.Width, stockBadge.Bottom + 6)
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

        ' ── 3. WAITING ON YOU ────────────────────────────────────────────────
        Dim todoRow As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 3, .RowCount = 1, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        For i = 0 To 2
            todoRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 33.33F))
        Next
        todoRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        todoRow.Controls.Add(TodoTile(Icons.Truck, Tone.Info,
            If(data.OnTheWay = 0, "No deliveries on the way",
               data.OnTheWay & If(data.OnTheWay = 1, " delivery on the way", " deliveries on the way")),
            If(data.OnTheWay = 0, "Nothing to receive", "Receive them when they arrive"),
            data.OnTheWay > 0, Sub(c) NavigateFromHome(c, "receive")), 0, 0)
        todoRow.Controls.Add(TodoTile(Icons.Box, Tone.Warning,
            If(data.ToPutAway = 0, "Nothing to put away",
               data.ToPutAway.ToString("N0") & If(data.ToPutAway = 1, " unit", " units") & " to put away"),
            If(data.ToPutAway = 0, "Every delivery is on the shelf",
               "At the dock on " & data.ToPutAwayPos & If(data.ToPutAwayPos = 1, " order", " orders") & ", not shelved"),
            data.ToPutAway > 0, Sub(c) NavigateFromHome(c, "putAway")), 1, 0)
        todoRow.Controls.Add(TodoTile(Icons.Sync, Tone.Brand,
            If(data.InToday = 0 AndAlso data.OutToday = 0, "No stock moved today",
               "+" & data.InToday.ToString("N0") & " in  ·  " & ChrW(8722) & data.OutToday.ToString("N0") & " out today"),
            "Sales, put-aways and adjustments", False, Sub(c) NavigateFromHome(c, "history")), 2, 0)
        grid.Controls.Add(todoRow, 0, 2)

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
        ' Plain words: the bar is how much of the restock level is on hand.
        If need = 0 Then
            lowSub = "Nothing at or near its restock level"
        Else
            lowSub = need & If(need = 1, " item", " items") & ", worst first  ·  bar = on hand out of restock level"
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
        grid.Controls.Add(chartRow, 0, 3)

        ' ── LAYOUT ───────────────────────────────────────────────────────────
        ' The chart row fills the height left on screen, down to CHART_MIN_H,
        ' so on a laptop the whole dashboard fits without scrolling.
        Dim layoutAll As Action =
            Sub()
                Dim avail As Integer = scroll.ClientSize.Height - scroll.Padding.Vertical
                grid.Height = Math.Max(headerH + kpiH + todoH + CHART_MIN_H, avail)
            End Sub
        AddHandler scroll.Resize, Sub() layoutAll()
        layoutAll()

        container.ResumeLayout(True)
        layoutAll()

        ' Live: redraw only when the stock picture changed.
        If Not data.Failed Then StartLive(container, data.Signature)
    End Sub

    Private Shared Sub StartLive(container As Panel, signature As String)
        StopTimer()
        clockTimer = New Timer With {.Interval = LIVE_MS}
        Dim t As Timer = clockTimer
        AddHandler t.Tick,
            Sub()
                If container.IsDisposed OrElse Not container.IsHandleCreated Then
                    StopTimer()
                    Return
                End If
                Dim f As Form = container.FindForm()
                If f Is Nothing OrElse Form.ActiveForm IsNot f OrElse f.WindowState = FormWindowState.Minimized Then Return
                Dim now = LoadSignature()
                If now <> "" AndAlso now <> signature Then
                    ' Dispose the old page properly (handle leaks otherwise).
                    container.SuspendLayout()
                    ScreenHost.Clear(container)
                    LoadHome(container, shiftStartTime)
                    container.ResumeLayout()
                    Toast.Info(container, "Stock changed - dashboard updated.")
                End If
            End Sub
        t.Start()
    End Sub

    ' The same signature LoadData builds, without the charts.
    Private Shared Function LoadSignature() As String
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Dim needs As String = LowStockAlert.NeedsRestockSql()
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*), " &
                    " COALESCE(SUM(CASE WHEN NOT " & needs & " THEN 1 ELSE 0 END), 0), " &
                    " COALESCE(SUM(CASE WHEN " & needs & " AND stock_qty > 0 THEN 1 ELSE 0 END), 0), " &
                    " COALESCE(SUM(CASE WHEN stock_qty <= 0 THEN 1 ELSE 0 END), 0), " &
                    " (SELECT COUNT(*) FROM purchase_orders WHERE status IN ('Ordered','Partially Received')), " &
                    " (SELECT COALESCE(MAX(movement_id), 0) FROM stock_movements) " &
                    "FROM products WHERE is_active = 1", conn)
                    Using rdr = cmd.ExecuteReader()
                        If Not rdr.Read() Then Return ""
                        ' Put-away units are left out here; any put-away writes a
                        ' movement, which the newest movement id already catches.
                        Return String.Join("|", SafeInt(rdr(0)), SafeInt(rdr(1)), SafeInt(rdr(2)), SafeInt(rdr(3)),
                                           SafeInt(rdr(4)), "*", SafeInt(rdr(5)))
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("InventoryHome LoadSignature", ex)
            Return ""
        End Try
    End Function

    ' A slim action tile: icon chip, one line saying what is waiting, a grey
    ' hint, and a breathing dot while there is work. Clicking opens the screen.
    Private Shared Function TodoTile(glyph As String, tone As Tone, title As String, hint As String,
                                     pending As Boolean, open As Action(Of Control)) As Card
        Dim card As New Card With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Clickable = True}
        Dim c = StatusBadge.Colors(If(pending, tone, Tone.Neutral))
        Dim ic As New BufferedPanel With {.Size = New Size(36, 36), .BackColor = Theme.Clear}
        AddHandler ic.Paint,
            Sub(sn, ev)
                ev.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Using br As New SolidBrush(c.bg)
                    ev.Graphics.FillRoundedRectangle(br, New Rectangle(0, 0, 35, 35), Theme.RadiusMd)
                End Using
                TextRenderer.DrawText(ev.Graphics, If(pending, glyph, Icons.Check), Icons.IconFont(16),
                                      New Rectangle(0, 0, 36, 36), c.text,
                                      TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End Sub
        Dim lblTitle As New Label With {
            .Text = title, .Font = Theme.Semibold(10.5F),
            .ForeColor = If(pending, Theme.N900, Theme.N600),
            .AutoSize = False, .AutoEllipsis = True, .Height = 20, .BackColor = Theme.Clear, .UseMnemonic = False}
        Dim lblHint As New Label With {
            .Text = hint, .Font = Theme.Regular(8.5F), .ForeColor = Theme.N500,
            .AutoSize = False, .AutoEllipsis = True, .Height = 16, .BackColor = Theme.Clear, .UseMnemonic = False}
        Dim dot As New BufferedPanel With {.Size = New Size(16, 16), .BackColor = Theme.Clear, .Visible = pending}
        AddHandler dot.Paint,
            Sub(sn, ev)
                Dim g = ev.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim solid As Color = StatusBadge.Colors(tone).solid
                If Motion.Enabled Then
                    Dim ph As Double = Motion.Phase(1600)
                    Dim r As Single = CSng(3 + 4 * ph)
                    Using br As New SolidBrush(Theme.Alpha(solid, CInt(110 * (1 - ph))))
                        g.FillEllipse(br, 8 - r, 8 - r, r * 2, r * 2)
                    End Using
                End If
                Using br As New SolidBrush(solid)
                    g.FillEllipse(br, 4.0F, 4.0F, 8, 8)
                End Using
            End Sub
        If pending Then Motion.Ticker(dot, 60)
        card.Controls.AddRange({ic, lblTitle, lblHint, dot})
        AddHandler card.Resize,
            Sub()
                Dim pad = card.Padding
                Dim h As Integer = card.Height - pad.Vertical
                ic.Location = New Point(pad.Left, pad.Top + (h - ic.Height) \ 2)
                Dim tx As Integer = ic.Right + 12
                Dim w As Integer = Math.Max(40, card.Width - pad.Right - tx - 22)
                lblTitle.SetBounds(tx, pad.Top + (h - 36) \ 2, w, 20)
                lblHint.SetBounds(tx, lblTitle.Bottom, w, 16)
                dot.Location = New Point(card.Width - pad.Right - dot.Width, pad.Top + (h - dot.Height) \ 2)
            End Sub
        AddHandler card.Click, Sub(sn, ev) open(card)
        Tips.Set(card, title & " - click to open")
        Return card
    End Function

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
                Case "receive" : frm.OpenReceive()
                Case "putAway" : frm.OpenPutAway()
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
