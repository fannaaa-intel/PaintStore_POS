Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

Public Class HomePanelBuilder

    ' ── LIVE CONTROLS ──────────────────────────────────────────────────────────
    Private Shared clockTimer As Timer
    Private Shared notifTimer As Timer
    Private Shared shiftStartTime As DateTime
    Private Shared _progBar As Panel
    Private Shared _progPct As Double
    Private Shared _progPctLbl As Label

    ' ── KPI cards (updated by LoadDashboardStats and the 1-second timer) ───────
    Private Shared _kpiSales As KpiCard
    Private Shared _kpiTxns As KpiCard
    Private Shared _kpiItems As KpiCard
    Private Shared _kpiShift As KpiCard
    ' Sales today split into Cash / E-Wallet / Cheque (Dec 2026).
    Private Shared _paySplit As PaymentSplitCard

    ' ── LIVE (Dec 2026) ───────────────────────────────────────────────────────
    ' Every 30 s the page reads a small signature (this cashier's sales and
    ' refunds today, the drawer count, low stock) and redraws only when it
    ' changed. Only Home is live; POS_STAFF stops it on every screen switch
    ' (StopTimer), and it stops itself once the page is gone. It never runs
    ' while a dialog is open, so it can never get in the cashier's way.
    Private Shared liveTimer As Timer
    Private Shared loadedAt As DateTime
    Private Const LIVE_MS As Integer = 30000
    ' The "Shift active: 3h 19m" notification, kept current by the clock.
    Private Shared _shiftNotif As NotifRow

    ' "Waiting on you" figures.
    Private Class WaitData
        Public HasShift As Boolean
        Public Counted As Decimal               ' drawer counted so far (cash_counts)
        Public Refunds As Integer               ' refunds this cashier gave today
        Public RefundTotal As Decimal
        Public CashRefunds As Decimal
        Public ShiftNet As Decimal              ' this shift's sales, net of refunds
    End Class

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadHome(container As Panel, shiftStart As DateTime)

        shiftStartTime = shiftStart

        If clockTimer IsNot Nothing Then
            clockTimer.Stop()
            clockTimer.Dispose()
            clockTimer = Nothing
        End If

        If notifTimer IsNot Nothing Then
            notifTimer.Stop()
            notifTimer.Dispose()
            notifTimer = Nothing
        End If
        StopLive()

        container.SuspendLayout()
        container.Controls.Clear()
        container.BackColor = Theme.PageBg

        ' ── PRE-LOAD DB DATA ─────────────────────────────────────────────────
        Dim lowStockCount As Integer = 0
        Dim todaySalesTotal As Decimal = 0D
        Dim recentTxns As New List(Of (no As String, at As DateTime, total As Decimal))

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                ' Same rule and same count as the Inventory badge (deleted items excluded).
                lowStockCount = Math.Max(0, LowStockAlert.CountLowStock())
                ' Today's sales total
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(" & ReceiptDocs.NetSaleSql & "),0) FROM sales s WHERE " & ReceiptDocs.MySalesTodayWhere, conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    todaySalesTotal = CDec(cmd.ExecuteScalar())
                End Using
                ' Recent 2 transactions today (completed sales only, so the feed
                ' matches the Today's Sales figure and never shows held/voided rows)
                Using cmd As New MySqlCommand(
                    "SELECT s.sale_no, s.sale_datetime, " & ReceiptDocs.NetSaleSql & " AS total FROM sales s " &
                    "WHERE " & ReceiptDocs.MySalesTodayWhere & " " &
                    "ORDER BY s.sale_datetime DESC LIMIT 2", conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            recentTxns.Add((rdr("sale_no").ToString(), CDate(rdr("sale_datetime")), CDec(rdr("total"))))
                        End While
                    End Using
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.WarnUser("HomePanelBuilder.LoadHome", swallowed)
            ' Show zeros on DB error
        End Try
        Dim wait As WaitData = LoadWait()
        Dim signature As String = LoadSignature()
        loadedAt = DateTime.Now

        ' ── PAGE: greeting, KPI row, three cards, two cards ─────────────────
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
        _paySplit = New PaymentSplitCard With {.Dock = DockStyle.Fill, .Margin = New Padding(0)}
        Dim splitH As Integer = _paySplit.Height
        Dim waitH As Integer = LiveKit.TileH + inset * 2
        Dim midH As Integer = Theme.Dense(330, 296)
        Dim botH As Integer = Theme.Dense(300, 270)
        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Top, .ColumnCount = 1, .RowCount = 6, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0),
            .Height = headerH + kpiH + splitH + waitH + midH + botH}
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        For Each h In {headerH, kpiH, splitH, waitH, midH, botH}
            grid.RowStyles.Add(New RowStyle(SizeType.Absolute, h))
        Next
        scroll.Controls.Add(grid)

        ' 1. Greeting ---------------------------------------------------------
        Dim firstName As String = Session.CurrentFullName
        If firstName.Contains(" ") Then firstName = firstName.Split(" "c)(0)
        Dim header As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.PageBg, .Margin = New Padding(inset, 0, inset, 0)}
        Dim lblGreet As New Label With {
            .Text = Fmt.Greeting() & ", " & firstName, .Font = Theme.Semibold(Theme.Dense(18, 16)),
            .ForeColor = Theme.N900, .AutoSize = True, .Location = New Point(0, 0), .UseMnemonic = False}
        Dim lblDate As New Label With {
            .Text = DateTime.Now.ToString("dddd") & ", " & Fmt.Date(DateTime.Now) &
                    "   ·   Shift started " & Fmt.Time(shiftStart),
            .Font = Theme.FontBody, .ForeColor = Theme.N500, .AutoSize = True,
            .Location = New Point(1, lblGreet.Bottom + 2)}
        Dim shiftBadge As New StatusBadge With {.Text = If(wait.HasShift, "Open shift", "No open shift"),
                                               .BadgeTone = If(wait.HasShift, Tone.Success, Tone.Danger)}
        Dim live = LiveKit.LiveNote(loadedAt)
        header.Controls.AddRange({lblGreet, lblDate, shiftBadge, live})
        AddHandler header.Resize,
            Sub()
                lblDate.Top = lblGreet.Bottom + 2
                shiftBadge.Location = New Point(header.Width - shiftBadge.Width, lblGreet.Top + (lblGreet.Height - shiftBadge.Height) \ 2)
                live.Location = New Point(header.Width - live.Width, shiftBadge.Bottom + 6)
            End Sub
        grid.Controls.Add(header, 0, 0)

        ' 2. KPI row ----------------------------------------------------------
        Dim kpiRow As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 4, .RowCount = 1, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        For i = 0 To 3
            kpiRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25.0F))
        Next
        kpiRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        _kpiSales = New KpiCard With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Caption = "Sales today",
            .Glyph = Icons.Chart, .ChipTone = Tone.Brand, .Footnote = "Net of refunds",
            .Formatter = Function(v) Fmt.Peso(v)}
        _kpiTxns = New KpiCard With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Caption = "Transactions",
            .Glyph = Icons.Document, .ChipTone = Tone.Info, .Footnote = "Today"}
        _kpiItems = New KpiCard With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Caption = "Items sold",
            .Glyph = Icons.Box, .ChipTone = Tone.Warning, .Footnote = "Units today, less returns"}
        ' The shift figure is held in whole minutes and shown as h:mm.
        _kpiShift = New KpiCard With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Caption = "Shift hours",
            .Glyph = Icons.Clock, .ChipTone = Tone.Neutral, .Footnote = "Since clock-in",
            .Formatter = Function(v) CInt(Math.Floor(v / 60D)).ToString() & ":" & CInt(Math.Floor(v) Mod 60).ToString("00")}
        _kpiShift.Value = CDec(Math.Floor((DateTime.Now - shiftStart).TotalMinutes))
        kpiRow.Controls.Add(_kpiSales, 0, 0)
        kpiRow.Controls.Add(_kpiTxns, 1, 0)
        kpiRow.Controls.Add(_kpiItems, 2, 0)
        kpiRow.Controls.Add(_kpiShift, 3, 0)
        grid.Controls.Add(kpiRow, 0, 1)

        ' 2b. Sales today by payment method (filled by LoadDashboardStats) -----
        grid.Controls.Add(_paySplit, 0, 2)

        ' 2c. Waiting on you: drawer count, refunds today, the shift target ----
        grid.Controls.Add(BuildWaitingRow(wait, shiftStart), 0, 3)

        ' 3. Middle row: quick actions, shift info, recent activity -----------
        Dim midRow As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 3, .RowCount = 1, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        midRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 34.0F))
        midRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 33.0F))
        midRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 33.0F))
        midRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        midRow.Controls.Add(BuildQuickActions(), 0, 0)
        midRow.Controls.Add(BuildShiftInfo(shiftStart), 1, 0)
        midRow.Controls.Add(BuildActivity(shiftStart, recentTxns), 2, 0)
        grid.Controls.Add(midRow, 0, 4)

        ' 4. Bottom row: notifications, session info ---------------------------
        Dim botRow As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        botRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 60.0F))
        botRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 40.0F))
        botRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        botRow.Controls.Add(BuildNotifications(container, shiftStart, lowStockCount, todaySalesTotal), 0, 0)
        botRow.Controls.Add(BuildSessionInfo(shiftStart), 1, 0)
        grid.Controls.Add(botRow, 0, 5)

        ' 5. Live timer: shift hours and the shift progress bar ----------------
        clockTimer = New Timer With {.Interval = 1000}
        AddHandler clockTimer.Tick,
            Sub()
                Try
                    Dim elapsed As TimeSpan = DateTime.Now - shiftStartTime
                    If _kpiShift IsNot Nothing AndAlso Not _kpiShift.IsDisposed Then
                        Dim mins As Decimal = CDec(Math.Floor(elapsed.TotalMinutes))
                        If mins <> _kpiShift.Value Then _kpiShift.Value = mins
                    End If
                    UpdateProgress(elapsed)
                    UpdateShiftNotif(elapsed)
                Catch
                End Try
            End Sub
        clockTimer.Start()
        UpdateProgress(DateTime.Now - shiftStart)

        container.ResumeLayout()
        container.Refresh()

        ' Load real stat values from DB after UI is shown
        LoadDashboardStats()
        StartLive(container, scroll, signature)
    End Sub

    ' "Shift started" for the first 10 minutes, then the time elapsed.
    Private Shared Sub UpdateShiftNotif(elapsed As TimeSpan)
        Dim r = _shiftNotif
        If r Is Nothing OrElse r.Bold.IsDisposed Then Return
        Dim bold As String = If(elapsed.TotalMinutes <= 10, "Shift started", "Shift active:")
        Dim normal As String = If(elapsed.TotalMinutes <= 10, " successfully. Have a great day!",
            $" {CInt(Math.Floor(elapsed.TotalHours))}h {elapsed.Minutes}m elapsed.")
        If r.Bold.Text = bold AndAlso r.Normal.Text = normal Then Return
        r.Bold.Text = bold
        r.Normal.Text = normal
        r.Relayout()
    End Sub

    ' =========================================================================
    '  LIVE
    ' =========================================================================
    Private Shared Sub StartLive(container As Panel, root As Panel, signature As String)
        StopLive()
        If signature = "" Then Return
        Dim t As New Timer With {.Interval = LIVE_MS}
        liveTimer = t
        AddHandler t.Tick,
            Sub()
                If LiveKit.PageGone(container, root) Then
                    t.Stop()
                    Return
                End If
                ' Never while a dialog (payment, approval...) is up.
                If LiveKit.WindowIdle(container) Then Return
                Dim now As String = LoadSignature()
                If now = "" OrElse now = signature Then Return
                t.Stop()
                Dim y As Integer = -root.AutoScrollPosition.Y
                container.SuspendLayout()
                ScreenHost.Clear(container)
                LoadHome(container, shiftStartTime)
                container.ResumeLayout()
                ' Keep the cashier's place on the page, then fade the new figures in.
                Dim fresh = TryCast(If(container.Controls.Count > 0, container.Controls(0), Nothing), Panel)
                If fresh IsNot Nothing Then
                    If y > 0 Then fresh.AutoScrollPosition = New Point(0, y)
                    Motion.Reveal(fresh)
                End If
            End Sub
        t.Start()
    End Sub

    Private Shared Sub StopLive()
        If liveTimer IsNot Nothing Then
            liveTimer.Stop()
            liveTimer.Dispose()
            liveTimer = Nothing
        End If
    End Sub

    ' What the page shows, in one string: when it changes, the page redraws.
    Private Shared Function LoadSignature() As String
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT CONCAT_WS('|', " &
                    "(SELECT COUNT(*) FROM sales s WHERE " & ReceiptDocs.MySalesTodayWhere & "), " &
                    "(SELECT COALESCE(SUM(" & ReceiptDocs.NetSaleSql & "),0) FROM sales s WHERE " & ReceiptDocs.MySalesTodayWhere & "), " &
                    "(SELECT COALESCE(MAX(sale_id),0) FROM sales WHERE user_id = @uid), " &
                    "(SELECT COUNT(*) FROM returns WHERE processed_by = @uid AND DATE(return_datetime) = CURDATE()), " &
                    "(SELECT COALESCE(SUM(denomination * qty),0) FROM cash_counts WHERE shift_id = @sid))", conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    cmd.Parameters.AddWithValue("@sid", Session.ShiftId)
                    Return LiveKit.SigText(cmd.ExecuteScalar()) & "|" & LowStockAlert.CountLowStock()
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("HomePanelBuilder.LoadSignature", ex)
            Return ""
        End Try
    End Function

    ' =========================================================================
    '  WAITING ON YOU
    ' =========================================================================
    Private Shared Function LoadWait() As WaitData
        Dim w As New WaitData With {.HasShift = Session.ShiftId > 0}
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                If w.HasShift Then
                    ' What the drawer count on Cash Drawer adds up to so far.
                    Using cmd As New MySqlCommand(
                        "SELECT COALESCE(SUM(denomination * qty),0) FROM cash_counts WHERE shift_id = @sid", conn)
                        cmd.Parameters.AddWithValue("@sid", Session.ShiftId)
                        w.Counted = Convert.ToDecimal(cmd.ExecuteScalar())
                    End Using
                    ' This shift's sales, net of refunds (the same rule as Sales today).
                    Using cmd As New MySqlCommand(
                        "SELECT COALESCE(SUM(" & ReceiptDocs.NetSaleSql & "),0) FROM sales s " &
                        "WHERE s.shift_id = @sid AND s.status IN ('Completed','Partially Refunded')", conn)
                        cmd.Parameters.AddWithValue("@sid", Session.ShiftId)
                        w.ShiftNet = Convert.ToDecimal(cmd.ExecuteScalar())
                    End Using
                End If
                ' Refunds this cashier gave today (each one OK'd by an Admin).
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) AS n, COALESCE(SUM(total_refund),0) AS amt, " &
                    "COALESCE(SUM(CASE WHEN refund_method = 'Cash' THEN total_refund END),0) AS cash " &
                    "FROM returns WHERE processed_by = @uid AND DATE(return_datetime) = CURDATE()", conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            w.Refunds = Convert.ToInt32(rdr("n"))
                            w.RefundTotal = Convert.ToDecimal(rdr("amt"))
                            w.CashRefunds = Convert.ToDecimal(rdr("cash"))
                        End If
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("HomePanelBuilder.LoadWait", ex)
        End Try
        Return w
    End Function

    Private Shared Function BuildWaitingRow(w As WaitData, shiftStart As DateTime) As Control
        ' 1. The drawer: count it before logging out.
        Dim drawer As Card
        If Not w.HasShift Then
            drawer = LiveKit.WaitTile(Icons.Calculator, Tone.Danger, "No open shift",
                "Sales can't be recorded - log out and back in", True, Sub() GoTo_("Cash Drawer"))
        ElseIf w.Counted <= 0D Then
            drawer = LiveKit.WaitTile(Icons.Calculator, Tone.Warning, "Drawer not counted yet",
                "Count it before you log out", True, Sub() GoTo_("Cash Drawer"))
        Else
            drawer = LiveKit.WaitTile(Icons.Calculator, Tone.Success, "Drawer counted: " & Fmt.Peso(w.Counted),
                "Count again at the end of your shift", False, Sub() GoTo_("Cash Drawer"))
        End If

        ' 2. Refunds given today. There is no approval queue: an Admin OKs each
        '    one on the spot, so this is what came out of the till today.
        Dim refunds As Card
        If w.Refunds = 0 Then
            refunds = LiveKit.WaitTile(Icons.Returns, Tone.Info, "No refunds today",
                "Each refund needs an Admin's OK", False, Sub() GoTo_("Returns"))
        Else
            refunds = LiveKit.WaitTile(Icons.Returns, Tone.Info,
                w.Refunds & If(w.Refunds = 1, " refund", " refunds") & " today  " & ChrW(183) & "  " & Fmt.Peso(w.RefundTotal),
                If(w.CashRefunds > 0D, Fmt.Peso(w.CashRefunds) & " paid back in cash, out of the drawer",
                   "None paid in cash"), True, Sub() GoTo_("Returns"))
        End If

        ' 3. The shift sales target (Admin > Users "Sales quota"; 0 = none).
        Dim target As Card
        Dim quota As Decimal = Session.UserQuota
        If quota <= 0D Then
            target = LiveKit.WaitTile(Icons.TrendUp, Tone.Brand, "No sales target set",
                "An Admin can set one for your shift", False, Sub() GoTo_("New Sale"))
        ElseIf w.ShiftNet >= quota Then
            target = LiveKit.WaitTile(Icons.TrendUp, Tone.Success, "Sales target reached",
                Fmt.Peso(w.ShiftNet) & " of " & Fmt.Peso(quota) & " this shift", False, Sub() GoTo_("New Sale"))
        Else
            Dim pct As Integer = CInt(Math.Floor(w.ShiftNet * 100D / quota))
            target = LiveKit.WaitTile(Icons.TrendUp, Tone.Brand, Fmt.Peso(quota - w.ShiftNet) & " to reach your target",
                Fmt.Peso(w.ShiftNet) & " of " & Fmt.Peso(quota) & " this shift  " & ChrW(183) & "  " & pct & "%", True,
                Sub() GoTo_("New Sale"))
        End If
        Dim row = LiveKit.WaitRow({drawer, refunds, target})
        ' The tile handlers need a control on the form; the row is one.
        _waitHost = row
        Return row
    End Function

    Private Shared _waitHost As Control

    Private Shared Sub GoTo_(section As String)
        If _waitHost Is Nothing OrElse _waitHost.IsDisposed Then Return
        NavigateFromHome(_waitHost, section)
    End Sub

    ' ── Shift progress (a 4-hour shift; colour turns amber at 75%, red at 100%) ─
    Private Shared Sub UpdateProgress(elapsed As TimeSpan)
        Const SHIFT_HOURS As Double = 4.0
        Dim pct As Double = Math.Min(1.0, elapsed.TotalHours / SHIFT_HOURS)
        If _progPctLbl IsNot Nothing AndAlso Not _progPctLbl.IsDisposed Then _progPctLbl.Text = CInt(pct * 100) & "%"
        If Math.Abs(pct - _progPct) > 0.0001 OrElse _progPct = 0 Then
            _progPct = pct
            If _progBar IsNot Nothing AndAlso Not _progBar.IsDisposed Then _progBar.Invalidate()
        End If
    End Sub

    ' =========================================================================
    '  CARDS
    ' =========================================================================
    Private Shared Function NewCard(title As String) As Card
        Return New Card With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Title = title}
    End Function

    ' Quick actions: four clickable tiles that press the shell's nav buttons.
    Private Shared Function BuildQuickActions() As Control
        Dim card = NewCard("Quick actions")
        Dim tiles As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 2, .BackColor = Theme.N0,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        tiles.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        tiles.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        tiles.RowStyles.Add(New RowStyle(SizeType.Percent, 50.0F))
        tiles.RowStyles.Add(New RowStyle(SizeType.Percent, 50.0F))

        Dim specs() As (title As String, sub1 As String, glyph As String, key As String) = {
            ("New Sale", "Start a sale", Icons.Cart, "F9 to pay"),
            ("Price Check", "Stock & prices", Icons.Search, ""),
            ("Sales History", "Today's sales", Icons.History, ""),
            ("Cash Drawer", "Count & close", Icons.Calculator, "")}
        For Each sp In specs
            Dim navTitle As String = sp.title
            Dim tile As New Card With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Clickable = True,
                                       .Radius = Theme.RadiusMd}
            Dim glyph As String = sp.glyph
            Dim lblT As New Label With {.Text = sp.title, .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900,
                .AutoSize = False, .AutoEllipsis = True, .BackColor = Theme.Clear, .UseMnemonic = False}
            Dim lblS As New Label With {.Text = sp.sub1, .Font = Theme.FontSmall, .ForeColor = Theme.N500,
                .AutoSize = False, .AutoEllipsis = True, .BackColor = Theme.Clear, .UseMnemonic = False}
            tile.Controls.AddRange({lblT, lblS})
            AddHandler tile.Paint,
                Sub(s, e)
                    Dim r = tile.Shape
                    ModalFrame.DrawChip(e.Graphics, r.X + Theme.S3, r.Y + Theme.S3, Tone.Brand, glyph, 32)
                    Icons.Draw(e.Graphics, Icons.ChevronRight, New Rectangle(r.Right - 26, r.Bottom - 26, 16, 16), Theme.N400, 10)
                End Sub
            AddHandler tile.Resize,
                Sub()
                    Dim r = tile.Shape
                    Dim tx As Integer = r.X + Theme.S3
                    Dim tw As Integer = Math.Max(30, r.Width - Theme.S3 - 28)
                    lblS.SetBounds(tx, r.Bottom - Theme.S2 - 18, tw, 18)
                    lblT.SetBounds(tx, lblS.Top - 20, tw, 20)
                End Sub
            AddHandler tile.Click, Sub() NavigateFromHome(tile, navTitle)
            Tips.Set(tile, "Open " & sp.title)
            tiles.Controls.Add(tile)
        Next
        card.Controls.Add(tiles)
        Return card
    End Function

    ' One "key ... value" line with a hairline under it.
    Private Shared Function KvRow(key As String, value As Control, h As Integer) As Panel
        Dim row As New Panel With {.Dock = DockStyle.Top, .Height = h, .BackColor = Theme.N0}
        Dim k As New Label With {.Text = key, .Font = Theme.FontBody, .ForeColor = Theme.N600,
            .AutoSize = True, .BackColor = Theme.Clear, .UseMnemonic = False}
        row.Controls.AddRange({k, value})
        TableStyle.AttachDivider(row)
        AddHandler row.Resize,
            Sub()
                k.Location = New Point(0, (row.Height - k.Height) \ 2)
                value.Location = New Point(row.Width - value.Width, (row.Height - value.Height) \ 2)
            End Sub
        Return row
    End Function

    Private Shared Function ValueLabel(text As String, Optional color As Color = Nothing) As Label
        Return New Label With {.Text = text, .Font = Theme.FontBodyStrong,
            .ForeColor = If(color.IsEmpty, Theme.N900, color), .AutoSize = True,
            .BackColor = Theme.Clear, .UseMnemonic = False}
    End Function

    Private Shared Function BuildShiftInfo(shiftStart As DateTime) As Control
        Dim card = NewCard("Shift info")
        Dim body As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0}
        Dim rowH As Integer = Theme.Dense(38, 34)
        Dim rows As New List(Of Panel) From {
            KvRow("Staff", ValueLabel(Session.CurrentFullName), rowH),
            KvRow("Shift start", ValueLabel(Fmt.Time(shiftStart)), rowH),
            KvRow("Status", New StatusBadge With {.Text = "Open shift"}, rowH),
            KvRow("Date", ValueLabel(Fmt.Date(DateTime.Now)), rowH),
            KvRow("Role", ValueLabel(Session.CurrentRole), rowH)}
        ' Docked Top: added last-first so they read top to bottom.
        For i = rows.Count - 1 To 0 Step -1
            body.Controls.Add(rows(i))
        Next

        ' Shift progress, pinned to the bottom of the card.
        Dim prog As New Panel With {.Dock = DockStyle.Bottom, .Height = 40, .BackColor = Theme.N0}
        Dim lblP As New Label With {.Text = "Shift progress", .Font = Theme.FontSmall, .ForeColor = Theme.N600,
            .AutoSize = True, .BackColor = Theme.Clear, .Location = New Point(0, 4)}
        _progPctLbl = New Label With {.Text = "0%", .Font = Theme.Semibold(8.5F), .ForeColor = Theme.N700,
            .AutoSize = True, .BackColor = Theme.Clear}
        _progBar = New BufferedPanel With {.Height = 8, .BackColor = Theme.N0}
        _progPct = 0
        AddHandler _progBar.Paint,
            Sub(s, e)
                Surface.HighQuality(e.Graphics)
                Dim bar = CType(s, Panel)
                Dim track As New Rectangle(0, 0, bar.Width - 1, bar.Height - 1)
                Surface.Fill(e.Graphics, track, Theme.RadiusXs, Theme.N150)
                Dim w As Integer = CInt((bar.Width - 1) * _progPct)
                If w >= 2 Then
                    Dim fill As Color = If(_progPct < 0.75, Theme.Primary, If(_progPct < 1.0, Theme.Caution, Theme.Danger))
                    Surface.Fill(e.Graphics, New Rectangle(0, 0, w, bar.Height - 1), Theme.RadiusXs, fill)
                End If
            End Sub
        prog.Controls.AddRange({lblP, _progPctLbl, _progBar})
        AddHandler prog.Resize,
            Sub()
                _progPctLbl.Location = New Point(prog.Width - _progPctLbl.Width, 4)
                _progBar.SetBounds(0, 26, prog.Width, 8)
            End Sub
        body.Controls.Add(prog)
        card.Controls.Add(body)
        Return card
    End Function

    ' Recent activity: the sign-in and up to two of today's sales.
    Private Shared Function BuildActivity(shiftStart As DateTime,
                                          recentTxns As List(Of (no As String, at As DateTime, total As Decimal))) As Control
        Dim card = NewCard("Recent activity")
        Dim body As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0}
        Dim items As New List(Of (glyph As String, tone As Tone, text As String, time As String))
        items.Add((Icons.Completed, Tone.Success, "Shift started successfully", Fmt.Time(shiftStart)))
        items.Add((Icons.Contact, Tone.Brand, "Logged in as " & Session.CurrentFullName, Fmt.Time(shiftStart)))
        For Each t In recentTxns
            items.Add((Icons.Cart, Tone.Info, "Sale #" & t.no & "  ·  " & Fmt.Peso(t.total), Fmt.Time(t.at)))
        Next

        Dim rowH As Integer = Theme.Dense(52, 46)
        Dim rows As New List(Of Control)
        For Each it In items
            Dim capIt = it
            Dim row As New Panel With {.Dock = DockStyle.Top, .Height = rowH, .BackColor = Theme.N0}
            TableStyle.AttachDivider(row)
            Dim lblT As New Label With {.Text = it.text, .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900,
                .AutoSize = False, .AutoEllipsis = True, .BackColor = Theme.Clear, .UseMnemonic = False,
                .TextAlign = ContentAlignment.BottomLeft}
            Dim lblW As New Label With {.Text = it.time, .Font = Theme.FontSmall, .ForeColor = Theme.N500,
                .AutoSize = False, .BackColor = Theme.Clear, .TextAlign = ContentAlignment.TopLeft}
            row.Controls.AddRange({lblT, lblW})
            AddHandler row.Paint,
                Sub(s, e) ModalFrame.DrawChip(e.Graphics, 0, (rowH - 30) \ 2, capIt.tone, capIt.glyph, 30)
            AddHandler row.Resize,
                Sub()
                    Dim tx As Integer = 30 + Theme.S3
                    lblT.SetBounds(tx, 0, Math.Max(30, row.Width - tx), rowH \ 2)
                    lblW.SetBounds(tx, rowH \ 2 + 1, Math.Max(30, row.Width - tx), rowH \ 2 - 1)
                End Sub
            rows.Add(row)
        Next
        If recentTxns.Count = 0 Then
            Dim none As New Label With {.Dock = DockStyle.Top, .Height = rowH,
                .Text = "No transactions yet today.", .Font = Theme.FontSmall, .ForeColor = Theme.N500,
                .TextAlign = ContentAlignment.MiddleLeft, .BackColor = Theme.N0}
            rows.Add(none)
        End If
        For i = rows.Count - 1 To 0 Step -1
            body.Controls.Add(rows(i))
        Next
        card.Controls.Add(body)
        Return card
    End Function

    ' ── Notifications ────────────────────────────────────────────────────────
    Private Class NotifRow
        Public Bold As Label
        Public Normal As Label
        Public Relayout As Action
    End Class

    Private Shared Function BuildNotifications(container As Panel, shiftStart As DateTime,
                                               lowStockCount As Integer, todaySalesTotal As Decimal) As Control
        Dim card = NewCard("Notifications")
        Dim body As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0}

        ' Build a dynamic list based on actual state rather than hardcoded rows.
        Dim smartNotifs As New List(Of (glyph As String, tone As Tone, bold As String, normal As String,
                                        navTarget As String, refreshKey As String))

        ' 1. Shift started — only for the first 10 minutes, then the shift duration
        Dim shiftAge As TimeSpan = DateTime.Now - shiftStart
        If shiftAge.TotalMinutes <= 10 Then
            smartNotifs.Add((Icons.Completed, Tone.Success, "Shift started", " successfully. Have a great day!", "", "shift"))
        Else
            Dim hrs = CInt(Math.Floor(shiftAge.TotalHours))
            Dim mins = shiftAge.Minutes
            smartNotifs.Add((Icons.Clock, Tone.Brand, "Shift active:", $" {hrs}h {mins}m elapsed.", "", "shift"))
        End If

        ' 2. Stock alert
        If lowStockCount = 0 Then
            smartNotifs.Add((Icons.Completed, Tone.Success, "Stock OK:", " All items are well-stocked.", "inventory", "stock"))
        ElseIf lowStockCount <= 3 Then
            smartNotifs.Add((Icons.Warning, Tone.Warning, "Stock alert:", $" {lowStockCount} item(s) need restocking.", "inventory", "stock"))
        Else
            smartNotifs.Add((Icons.Warning, Tone.Danger, "Urgent:", $" {lowStockCount} items below restock level!", "inventory", "stock"))
        End If

        ' 3. Sales
        If todaySalesTotal = 0 Then
            smartNotifs.Add((Icons.Chart, Tone.Neutral, "No sales yet", " today. Ready to start selling!", "sales", "sales"))
        ElseIf todaySalesTotal < 1000 Then
            smartNotifs.Add((Icons.Chart, Tone.Success, "Today's sales:", " " & Fmt.Peso(todaySalesTotal) & " so far.", "sales", "sales"))
        Else
            smartNotifs.Add((Icons.Chart, Tone.Success, "Great day!", " " & Fmt.Peso(todaySalesTotal) & " in completed sales.", "sales", "sales"))
        End If

        ' 4. Held transactions
        Dim heldCount As Integer = 0
        Try
            Using conn2 = Db.GetConnection()
                conn2.Open()
                Using cmd As New MySqlCommand(
            "SELECT COUNT(*) FROM sales WHERE status='OnHold' AND DATE(sale_datetime)=CURDATE() AND user_id=@uid", conn2)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    heldCount = CInt(cmd.ExecuteScalar())
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.WarnUser("HomePanelBuilder.LoadHome", swallowed)
        End Try
        If heldCount > 0 Then
            smartNotifs.Add((Icons.Pause, Tone.Warning, "Held orders:", $" {heldCount} transaction(s) on hold.", "transaction", "held"))
        End If

        Dim byKey As New Dictionary(Of String, NotifRow)
        Dim rowH As Integer = Theme.Dense(48, 42)
        Dim rows As New List(Of Control)
        For Each n In smartNotifs
            Dim capN = n
            Dim navigates As Boolean = capN.navTarget <> ""
            ' A spacer row gives the gap between tiles without nested margins.
            Dim slot As New Panel With {.Dock = DockStyle.Top, .Height = rowH + Theme.S2, .BackColor = Theme.N0,
                                        .Padding = New Padding(0, 0, 0, Theme.S2)}
            Dim tile As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = Theme.N25,
                .Cursor = If(navigates, Cursors.Hand, Cursors.Default)}
            AddHandler tile.Paint,
                Sub(s, e)
                    Dim g = e.Graphics
                    Using br As New SolidBrush(Theme.N0) : g.FillRectangle(br, tile.ClientRectangle) : End Using
                    Surface.HighQuality(g)
                    Dim r As New Rectangle(0, 0, tile.Width - 1, tile.Height - 1)
                    Surface.Fill(g, r, Theme.RadiusMd, tile.BackColor)
                    Surface.Stroke(g, r, Theme.RadiusMd, Theme.N150)
                    ModalFrame.DrawChip(g, Theme.S2, (tile.Height - 30) \ 2, capN.tone, capN.glyph, 30)
                    If navigates Then
                        Icons.Draw(g, Icons.ChevronRight, New Rectangle(tile.Width - 28, 0, 16, tile.Height), Theme.N400, 10)
                    End If
                End Sub
            Dim boldLbl As New Label With {.Text = capN.bold, .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900,
                .AutoSize = True, .BackColor = Theme.Clear, .UseMnemonic = False}
            Dim normalLbl As New Label With {.Text = capN.normal, .Font = Theme.FontBody, .ForeColor = Theme.N600,
                .AutoSize = True, .BackColor = Theme.Clear, .UseMnemonic = False}
            tile.Controls.AddRange({boldLbl, normalLbl})
            Dim relayout As Action =
                Sub()
                    Dim x As Integer = Theme.S2 + 30 + Theme.S3
                    boldLbl.Location = New Point(x, (tile.Height - boldLbl.Height) \ 2)
                    normalLbl.Location = New Point(boldLbl.Right, boldLbl.Top)
                End Sub
            AddHandler tile.Resize, Sub() relayout()
            byKey(capN.refreshKey) = New NotifRow With {.Bold = boldLbl, .Normal = normalLbl, .Relayout = relayout}

            If navigates Then
                AddHandler tile.MouseEnter, Sub() Motion.FadeBack(tile, Theme.Brand50)
                AddHandler tile.MouseLeave,
                    Sub()
                        If Not tile.ClientRectangle.Contains(tile.PointToClient(Cursor.Position)) Then Motion.FadeBack(tile, Theme.N25)
                    End Sub
                Dim navDest As String = capN.navTarget
                Dim onClick As EventHandler =
                    Sub(s, e)
                        Try
                            Dim frm = TryCast(tile.FindForm(), POS_STAFF)
                            If frm Is Nothing Then Return
                            Select Case navDest
                                Case "inventory" : ScreenHost.Press(frm.transaction)
                                Case "sales" : ScreenHost.Press(frm.sales)
                                Case "transaction" : ScreenHost.Press(frm.transaction)
                            End Select
                        Catch
                        End Try
                    End Sub
                AddHandler tile.Click, onClick
                For Each child As Control In tile.Controls
                    child.Cursor = Cursors.Hand
                    AddHandler child.Click, onClick
                    AddHandler child.MouseEnter, Sub() Motion.FadeBack(tile, Theme.Brand50)
                Next
            End If
            slot.Controls.Add(tile)
            rows.Add(slot)
        Next
        For i = rows.Count - 1 To 0 Step -1
            body.Controls.Add(rows(i))
        Next
        card.Controls.Add(body)

        ' The shift row is kept current by the clock; the other rows change
        ' with the data, which the 30 s live check redraws (StartLive).
        _shiftNotif = Nothing
        byKey.TryGetValue("shift", _shiftNotif)
        Return card
    End Function

    ' ── Session info, with a database check ──────────────────────────────────
    Private Shared Function BuildSessionInfo(shiftStart As DateTime) As Control
        Dim card = NewCard("Session info")
        Dim body As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0}

        Dim dbOnline As Boolean = False
        Dim dbLatencyMs As Long = -1
        Try
            Dim sw As New System.Diagnostics.Stopwatch()
            sw.Start()
            Using conn2 = Db.GetConnection()
                conn2.Open()
                Using cmd As New MySqlCommand("SELECT 1", conn2)
                    cmd.ExecuteScalar()
                End Using
            End Using
            sw.Stop()
            dbOnline = True
            dbLatencyMs = sw.ElapsedMilliseconds
        Catch swallowed As Exception
            ErrorLog.WarnUser("HomePanelBuilder.LoadHome", swallowed)
            dbOnline = False
        End Try

        Dim dbBadge As New StatusBadge With {
            .Text = If(dbOnline, "Online · " & dbLatencyMs & " ms", "Offline"),
            .BadgeTone = If(dbOnline, Tone.Success, Tone.Danger)}
        Dim rowH As Integer = Theme.Dense(36, 32)
        Dim rows As New List(Of Panel) From {
            KvRow("Cashier", ValueLabel(Session.CurrentFullName), rowH),
            KvRow("Role", ValueLabel(Session.CurrentRole), rowH),
            KvRow("Shift start", ValueLabel(Fmt.Time(shiftStart)), rowH),
            KvRow("Terminal", ValueLabel(Environment.MachineName), rowH),
            KvRow("Database", dbBadge, rowH)}
        For i = rows.Count - 1 To 0 Step -1
            body.Controls.Add(rows(i))
        Next

        ' Check the connection again on demand (the same SELECT 1).
        Dim foot As New Panel With {.Dock = DockStyle.Bottom, .Height = Theme.ButtonSmH + 4, .BackColor = Theme.N0}
        Dim btnPing = AppButton.Create("Check connection", ButtonVariant.Ghost, Icons.Sync, Nothing, AppButtonSize.Sm)
        Tips.Set(btnPing, "Check the database connection again")
        foot.Controls.Add(btnPing)
        AddHandler foot.Resize, Sub() btnPing.Location = New Point(foot.Width - btnPing.Width, foot.Height - btnPing.Height)
        AddHandler btnPing.Click,
            Sub()
                btnPing.IsLoading = True
                Application.DoEvents()
                Try
                    Dim sw2 As New System.Diagnostics.Stopwatch()
                    sw2.Start()
                    Using conn3 = Db.GetConnection()
                        conn3.Open()
                        Using cmd As New MySqlCommand("SELECT 1", conn3)
                            cmd.ExecuteScalar()
                        End Using
                    End Using
                    sw2.Stop()
                    dbBadge.Text = "Online · " & sw2.ElapsedMilliseconds & " ms"
                    dbBadge.BadgeTone = Tone.Success
                Catch swallowed As Exception
                    ErrorLog.WarnUser("HomePanelBuilder.LoadHome", swallowed)
                    dbBadge.Text = "Offline"
                    dbBadge.BadgeTone = Tone.Danger
                Finally
                    btnPing.IsLoading = False
                End Try
                dbBadge.Parent?.PerformLayout()
                If dbBadge.Parent IsNot Nothing Then
                    dbBadge.Left = dbBadge.Parent.Width - dbBadge.Width
                End If
            End Sub
        body.Controls.Add(foot)
        card.Controls.Add(body)
        Return card
    End Function

    ' =========================================================================
    '  LOAD DASHBOARD STATS FROM DB
    ' =========================================================================
    Private Shared Sub LoadDashboardStats()
        Try
            Using conn = Db.GetConnection()
                conn.Open()

                ' Sales today and transaction count
                ' A partially refunded sale counts at what was kept (total less
                ' its refunds), the same rule as the notification and LoadHome.
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(" & ReceiptDocs.NetSaleSql & "),0) AS rev, COUNT(*) AS txns " &
                    "FROM sales s WHERE " & ReceiptDocs.MySalesTodayWhere, conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            SetKpi(_kpiSales, CDec(rdr("rev")))
                            SetKpi(_kpiTxns, CDec(rdr("txns")))
                        End If
                    End Using
                End Using

                ' Items sold today
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(si.qty - COALESCE((SELECT SUM(ri.qty_returned) FROM return_items ri " &
                    "WHERE ri.sale_item_id = si.sale_item_id), 0)),0) FROM sale_items si " &
                    "JOIN sales s ON si.sale_id=s.sale_id " &
                    "WHERE " & ReceiptDocs.MySalesTodayWhere, conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    SetKpi(_kpiItems, CDec(CInt(cmd.ExecuteScalar())))
                End Using
            End Using
        Catch ex As Exception
            ' Keep graceful defaults on the cards, and report via the themed modal.
            AppModal.Show("Could not load dashboard figures:" & Environment.NewLine & ErrorLog.ForUser(ex), "Dashboard", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        End Try
        RefreshPaySplit()
    End Sub

    ' Sales today by payment method: Cash / E-Wallet / Cheque, all three
    ' always shown. Same rows and net rule as the Sales today card.
    Private Shared Sub RefreshPaySplit()
        Dim card = _paySplit
        If card Is Nothing OrElse card.IsDisposed Then Return
        Try
            Dim buckets = PaymentTotals.MyToday()
            card.SetBuckets(buckets)
        Catch ex As Exception
            ErrorLog.Write("HomePanelBuilder.RefreshPaySplit", ex)
            card.SetFailed()
        End Try
    End Sub

    Private Shared Sub SetKpi(k As KpiCard, v As Decimal)
        If k Is Nothing OrElse k.IsDisposed Then Return
        If k.InvokeRequired Then
            k.Invoke(Sub() k.Value = v)
        Else
            k.Value = v
        End If
    End Sub

    ''' <summary>
    ''' Quick-action navigation. Reuses the existing nav buttons on POS_STAFF so the
    ''' active-highlight / load logic stays in one place. Errors surface on the modal.
    ''' </summary>
    Private Shared Sub NavigateFromHome(host As Control, section As String)
        Try
            Dim frm = TryCast(host.FindForm(), POS_STAFF)
            If frm Is Nothing Then Return
            Select Case section
                Case "New Sale" : ScreenHost.Press(frm.transaction)
                Case "Price Check" : ScreenHost.Press(frm.transaction)
                Case "Sales History" : ScreenHost.Press(frm.sales)
                Case "Cash Drawer" : ScreenHost.Press(frm.Reports)
                Case "Returns" : ScreenHost.Press(frm.returns)
                Case Else
                    AppModal.Show(section & " isn't available from the cashier dashboard yet.",
                                  section, MessageBoxButtons.OK, MessageBoxIcon.Information)
            End Select
        Catch ex As Exception
            AppModal.Show("Could not open " & section & ":" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Navigation Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Public Shared Sub StopTimer()
        StopLive()
        If clockTimer IsNot Nothing Then
            clockTimer.Stop()
            clockTimer.Dispose()
            clockTimer = Nothing
        End If
        If notifTimer IsNot Nothing Then
            notifTimer.Stop()
            notifTimer.Dispose()
            notifTimer = Nothing
        End If
    End Sub

End Class

Public Class BufferedPanel
    Inherits Panel
    Public Sub New()
        Me.DoubleBuffered = True
        Me.SetStyle(ControlStyles.OptimizedDoubleBuffer Or
                    ControlStyles.AllPaintingInWmPaint Or
                    ControlStyles.UserPaint, True)
    End Sub
End Class

' A scrolling panel that never shows its scrollbar.
'
' AutoScroll stays fully on -- the panel still scrolls by mouse wheel, still
' follows the focused control, still reports the right scroll position. Only the
' bar itself is suppressed, for lists that sit tight against another element
' (the PO line list runs right up to the total bar, where the track crowded the
' rows and clipped the last one).
'
' Two simpler approaches were tried and neither held:
'   * calling ShowScrollBar from outside -- WinForms re-creates the bar on its
'     next layout pass, so it returns on every resize, scroll and rebuild
'   * stripping WS_VSCROLL in CreateParams -- the style is re-applied after the
'     window is created, so the bar appears anyway
' Hiding the bar as the frame is recalculated is what works, because it runs on
' every layout pass rather than only at creation.
Public Class NoScrollBarPanel
    Inherits Panel

    <System.Runtime.InteropServices.DllImport("user32.dll")>
    Private Shared Function ShowScrollBar(hWnd As IntPtr, wBar As Integer,
                                          bShow As Boolean) As Boolean
    End Function

    Private Const SB_BOTH As Integer = 3
    Private Const WM_NCCALCSIZE As Integer = &H83

    Public Sub New()
        Me.DoubleBuffered = True
        Me.SetStyle(ControlStyles.OptimizedDoubleBuffer Or
                    ControlStyles.AllPaintingInWmPaint Or
                    ControlStyles.UserPaint, True)
        Me.AutoScroll = True
    End Sub

    Protected Overrides Sub WndProc(ByRef m As Message)
        ' WM_NCCALCSIZE is sent whenever the non-client frame is recalculated,
        ' which is exactly when the scrollbar would be given space. Hiding it
        ' here catches every case that put it back before.
        If m.Msg = WM_NCCALCSIZE Then
            ShowScrollBar(Me.Handle, SB_BOTH, False)
        End If
        MyBase.WndProc(m)
    End Sub

End Class