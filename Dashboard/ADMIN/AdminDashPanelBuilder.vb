Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  AdminDashPanelBuilder  —  Admin ▸ Dashboard (landing page)
'
'  LAYOUT (top to bottom, all inside one AutoScroll host):
'    1. HeaderRow   (84px)  : greeting + date, "N staff on shift" pill, Refresh
'    2. KpiRow     (150px)  : Sales Today / This Week / This Month / Transactions
'    3. TrendCard  (300px)  : "Sales · Last 30 days" area+line chart
'    4. HealthStrip(120px)  : Low Stock / Pending POs / Open Shifts (clickable)
'    5. RecentCard (420px)  : latest 10 activity_logs rows
'
'  Each section loads its data in its own Try/Catch and sets its own failure
'  flag, so a broken query degrades that card to a "Couldn't load" line instead
'  of taking down the whole page.
'
'  Chart drawing follows the approach in AnalyticsPanelBuilder.DrawSalesGraph
'  (gridlines with "k" labels, polyline, point dots, x labels) — that routine
'  itself is hardcoded demo data with a blue-grey palette and takes no
'  parameters, so it is reproduced here against real data in the house palette.
' =============================================================================
Public Class AdminDashPanelBuilder

    ' ── PALETTE  (matches AccountantSalesHistoryPanelBuilder exactly) ─────────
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
    Private Shared ReadOnly AccentAmber As Color = Theme.Warning
    Private Shared ReadOnly GridLine As Color = Theme.N150
    Private Shared ReadOnly Peso As String = ChrW(8369)

    ' Health tile tints
    Private Shared ReadOnly TintRed As (fore As Color, back As Color) =
        (Theme.DangerText, Theme.DangerBg)
    Private Shared ReadOnly TintMint As (fore As Color, back As Color) =
        (Theme.Brand700, Theme.SuccessBg)

    ' Navigation hook — ADMIN_STAFF assigns this. Nothing => tiles are inert.
    Public Shared NavigateTo As Action(Of String)

    ' ── DATA ──────────────────────────────────────────────────────────────────
    Private Class ActivityEntry
        Public Action As String
        Public EntityType As String
        Public EntityId As Integer
        Public Details As String
        Public CreatedAt As DateTime
        Public FullName As String
        Public Username As String
        Public RoleName As String
        Public HasUser As Boolean
    End Class

    Private Structure TrendPoint
        Public Day As DateTime
        Public Value As Decimal
    End Structure

    Private Shared _container As Panel

    ' KPI figures
    Private Shared _today, _yesterday, _week, _lastWeek, _month, _lastMonth As Decimal
    Private Shared _txToday, _cashiersToday As Integer
    Private Shared _kpiFailed As Boolean

    ' Trend
    Private Shared _trend As New List(Of TrendPoint)
    Private Shared _trendFailed As Boolean

    ' Health
    Private Shared _lowStock, _pendingPos, _openShifts, _pendingRequests As Integer
    Private Shared _healthFailed As Boolean

    ' Activity
    Private Shared _activity As New List(Of ActivityEntry)
    Private Shared _activityFailed As Boolean

    Private Const SIDE_PAD As Integer = 24
    Private Const TREND_DAYS As Integer = 30
    Private Const ACTIVITY_LIMIT As Integer = 10

    ' Recent Activity metrics — the card is sized from these so every row fits
    ' inside the rounded border with a visible gap at the bottom.
    Private Const ACT_ROW_H As Integer = 56
    Private Const ACT_HEADER_H As Integer = 56
    ' Rows visible before the list scrolls. The card stays this tall no matter
    ' how many entries come back, instead of growing with the row count.
    Private Const ACT_MAX_ROWS As Integer = 6
    Private Const ACT_PAD_X As Integer = 12
    Private Const ACT_PAD_TOP As Integer = 8
    ' 18 matches the header's own top inset (title sits at y=18), so the card
    ' reads as symmetrically inset top and bottom.
    Private Const ACT_PAD_BOTTOM As Integer = 18

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadDashboard(container As Panel)
        _container = container
        LoadAll()
        Render()
    End Sub

    Private Shared Sub LoadAll()
        LoadKpis()
        LoadTrend()
        LoadHealth()
        LoadActivity()
    End Sub

    ' =========================================================================
    '  DATA — each block fails independently
    ' =========================================================================
    Private Shared Sub LoadKpis()
        _kpiFailed = False
        _today = 0D : _yesterday = 0D : _week = 0D
        _lastWeek = 0D : _month = 0D : _lastMonth = 0D
        _txToday = 0 : _cashiersToday = 0

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                ' One pass with conditional aggregation. The 70-day window
                ' comfortably covers the start of last month (max ~62 days back).
                ' Net of refunds (ReceiptDocs.NetSaleSql), the same figure every
                ' cashier's Home shows, so the store total is the sum of theirs.
                Dim net As String = ReceiptDocs.NetSaleSql
                Dim sql As String =
                    "SELECT " &
                    " COALESCE(SUM(CASE WHEN DATE(s.sale_datetime)=CURDATE() THEN " & net & " END),0) AS d_today, " &
                    " COALESCE(SUM(CASE WHEN DATE(s.sale_datetime)=CURDATE() - INTERVAL 1 DAY THEN " & net & " END),0) AS d_yest, " &
                    " COALESCE(SUM(CASE WHEN YEARWEEK(s.sale_datetime,1)=YEARWEEK(CURDATE(),1) THEN " & net & " END),0) AS d_week, " &
                    " COALESCE(SUM(CASE WHEN YEARWEEK(s.sale_datetime,1)=YEARWEEK(CURDATE() - INTERVAL 7 DAY,1) THEN " & net & " END),0) AS d_lastweek, " &
                    " COALESCE(SUM(CASE WHEN YEAR(s.sale_datetime)=YEAR(CURDATE()) " &
                    "   AND MONTH(s.sale_datetime)=MONTH(CURDATE()) THEN " & net & " END),0) AS d_month, " &
                    " COALESCE(SUM(CASE WHEN YEAR(s.sale_datetime)=YEAR(CURDATE() - INTERVAL 1 MONTH) " &
                    "   AND MONTH(s.sale_datetime)=MONTH(CURDATE() - INTERVAL 1 MONTH) THEN " & net & " END),0) AS d_lastmonth, " &
                    " COALESCE(SUM(CASE WHEN DATE(s.sale_datetime)=CURDATE() THEN 1 ELSE 0 END),0) AS d_tx, " &
                    " COUNT(DISTINCT CASE WHEN DATE(s.sale_datetime)=CURDATE() THEN s.user_id END) AS d_cashiers " &
                    "FROM sales s " &
                    "WHERE s.status IN ('Completed','Partially Refunded') AND s.sale_datetime >= CURDATE() - INTERVAL @win DAY"

                Using cmd As New MySqlCommand(sql, conn)
                    cmd.Parameters.AddWithValue("@win", 70)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            _today = SafeDec(rdr("d_today"))
                            _yesterday = SafeDec(rdr("d_yest"))
                            _week = SafeDec(rdr("d_week"))
                            _lastWeek = SafeDec(rdr("d_lastweek"))
                            _month = SafeDec(rdr("d_month"))
                            _lastMonth = SafeDec(rdr("d_lastmonth"))
                            _txToday = SafeInt(rdr("d_tx"))
                            _cashiersToday = SafeInt(rdr("d_cashiers"))
                        End If
                    End Using
                End Using
            End Using
        Catch ex As Exception
            _kpiFailed = True
            ErrorLog.Write("AdminDash LoadKpis error", ex)
        End Try
    End Sub

    Private Shared Sub LoadTrend()
        _trendFailed = False
        _trend.Clear()

        ' Seed every day in the window at zero, then overlay what the DB returns
        ' so gaps render as 0 rather than collapsing the series.
        Dim byDay As New Dictionary(Of DateTime, Decimal)
        Dim startDay As DateTime = DateTime.Today.AddDays(-(TREND_DAYS - 1))
        For i As Integer = 0 To TREND_DAYS - 1
            byDay(startDay.AddDays(i)) = 0D
        Next

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT DATE(s.sale_datetime) AS d, COALESCE(SUM(" & ReceiptDocs.NetSaleSql & "),0) AS t " &
                    "FROM sales s " &
                    "WHERE s.status IN ('Completed','Partially Refunded') AND s.sale_datetime >= CURDATE() - INTERVAL @days DAY " &
                    "GROUP BY DATE(s.sale_datetime) ORDER BY d", conn)
                    cmd.Parameters.AddWithValue("@days", TREND_DAYS - 1)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            If IsDBNull(rdr("d")) Then Continue While
                            Dim d As DateTime = Convert.ToDateTime(rdr("d")).Date
                            If byDay.ContainsKey(d) Then byDay(d) = SafeDec(rdr("t"))
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            _trendFailed = True
            ErrorLog.Write("AdminDash LoadTrend error", ex)
        End Try

        For i As Integer = 0 To TREND_DAYS - 1
            Dim d As DateTime = startDay.AddDays(i)
            _trend.Add(New TrendPoint With {.Day = d, .Value = byDay(d)})
        Next
    End Sub

    Private Shared Sub LoadHealth()
        _healthFailed = False
        _lowStock = 0 : _pendingPos = 0 : _openShifts = 0 : _pendingRequests = 0

        Try
            Using conn = Db.GetConnection()
                conn.Open()

                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM products " &
                    "WHERE is_active = 1 AND stock_qty * 100 <= reorder_level * 125", conn)
                    _lowStock = SafeInt(cmd.ExecuteScalar())
                End Using

                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM purchase_orders " &
                    "WHERE status IN ('Draft','Ordered','Partially Received')", conn)
                    _pendingPos = SafeInt(cmd.ExecuteScalar())
                End Using

                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM shifts WHERE status = 'Open'", conn)
                    _openShifts = SafeInt(cmd.ExecuteScalar())
                End Using

                ' Purchase requests only reach Procurement once the admin
                ' approves them, so the waiting ones are the admin's to-do.
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM purchase_requests pr WHERE pr.status = 'Pending'" &
                    StockRequests.PrOnly(conn, "pr"), conn)
                    _pendingRequests = SafeInt(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            _healthFailed = True
            ErrorLog.Write("AdminDash LoadHealth error", ex)
        End Try
    End Sub

    Private Shared Sub LoadActivity()
        _activityFailed = False
        _activity.Clear()

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT a.action, a.entity_type, a.entity_id, a.details, a.created_at, " &
                    "a.user_id, u.full_name, u.username, r.role_name " &
                    "FROM activity_logs a LEFT JOIN users u ON a.user_id = u.user_id " &
                    "LEFT JOIN roles r ON r.role_id = u.role_id " &
                    "ORDER BY a.log_id DESC LIMIT " & ACTIVITY_LIMIT, conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _activity.Add(New ActivityEntry With {
                                .Action = SafeStr(rdr("action")),
                                .EntityType = SafeStr(rdr("entity_type")),
                                .EntityId = SafeInt(rdr("entity_id")),
                                .Details = SafeStr(rdr("details")),
                                .CreatedAt = If(IsDBNull(rdr("created_at")),
                                                DateTime.MinValue,
                                                Convert.ToDateTime(rdr("created_at"))),
                                .FullName = SafeStr(rdr("full_name")),
                                .Username = SafeStr(rdr("username")),
                                .RoleName = SafeStr(rdr("role_name")),
                                .HasUser = Not IsDBNull(rdr("user_id"))
                            })
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            _activityFailed = True
            ErrorLog.Write("AdminDash LoadActivity error", ex)
        End Try
    End Sub

    ' ── Reader helpers ────────────────────────────────────────────────────────
    Private Shared Function SafeDec(o As Object) As Decimal
        If o Is Nothing OrElse IsDBNull(o) Then Return 0D
        Return Convert.ToDecimal(o)
    End Function

    Private Shared Function SafeInt(o As Object) As Integer
        If o Is Nothing OrElse IsDBNull(o) Then Return 0
        Return Convert.ToInt32(o)
    End Function

    Private Shared Function SafeStr(o As Object) As String
        If o Is Nothing OrElse IsDBNull(o) Then Return ""
        Return o.ToString()
    End Function

    ' =========================================================================
    '  RENDER
    ' =========================================================================
    ' Kept so the once-a-minute refresh can update figures in place (count-up
    ' from the old value) instead of rebuilding the page under the admin.
    Private Shared _kpiCards(3) As KpiCard
    Private Shared _healthTiles(3) As KpiCard
    Private Shared _trendPanel As Panel
    Private Shared _recentWrap As Panel
    Private Shared _recentList As Panel
    Private Shared _clock As Timer
    Private Shared _lastRefresh As DateTime
    Private Shared _secondsToRefresh As Integer
    Private Const REFRESH_SECONDS As Integer = 60

    ' Chart interaction: which day the pointer is over (-1 = none) and how far
    ' the line has drawn in (0..1) on first show.
    Private Shared _hoverIdx As Integer = -1
    Private Shared _drawIn As Double = 1.0

    Private Shared Sub Render()
        _container.SuspendLayout()
        _container.Controls.Clear()
        _container.BackColor = MintBg

        Dim host As New Panel With {
            .Dock = DockStyle.Fill,
            .BackColor = MintBg,
            .AutoScroll = True,
            .Padding = New Padding(SIDE_PAD, 12, SIDE_PAD, SIDE_PAD)
        }

        ' Docked Top children stack in REVERSE add order, so the bottom
        ' section goes first; the leading spacer keeps the last card off the
        ' bottom edge of the scroll region.
        host.Controls.Add(Spacer())
        host.Controls.Add(BuildRecentCard())
        host.Controls.Add(Spacer())
        host.Controls.Add(BuildHealthStrip())
        host.Controls.Add(Spacer())
        host.Controls.Add(BuildTrendCard())
        host.Controls.Add(Spacer())
        host.Controls.Add(BuildKpiRow())
        host.Controls.Add(Spacer())
        host.Controls.Add(BuildHeaderRow())

        _container.Controls.Add(host)
        _container.ResumeLayout()

        _lastRefresh = DateTime.Now
        StartClock(host)
    End Sub

    Private Shared Function Spacer() As Panel
        Return New Panel With {.Dock = DockStyle.Top, .Height = 16, .BackColor = MintBg}
    End Function

    ' =========================================================================
    '  LIVE: clock every second, data every minute
    ' =========================================================================
    Private Shared Sub StartClock(host As Control)
        If _clock IsNot Nothing Then
            _clock.Stop()
            _clock.Dispose()
        End If
        _secondsToRefresh = REFRESH_SECONDS
        Dim t As New Timer With {.Interval = 1000}
        _clock = t
        AddHandler t.Tick,
            Sub()
                If host.IsDisposed OrElse Not host.IsHandleCreated Then
                    t.Stop()
                    Return
                End If
                If _clockPanel IsNot Nothing Then _clockPanel.Invalidate()
                _secondsToRefresh -= 1
                If _secondsToRefresh > 0 Then Return
                _secondsToRefresh = REFRESH_SECONDS
                Dim f As Form = host.FindForm()
                ' Not under a modal or while minimised: wait for the next minute.
                If f Is Nothing OrElse Form.ActiveForm IsNot f OrElse
                   f.WindowState = FormWindowState.Minimized Then Return
                RefreshInPlace()
            End Sub
        AddHandler host.Disposed, Sub() t.Dispose()
        t.Start()
    End Sub

    Private Shared Sub RefreshInPlace()
        Try
            LoadAll()
            For i As Integer = 0 To 3
                If _kpiCards(i) Is Nothing OrElse _kpiCards(i).IsDisposed Then Return
            Next
            ApplyKpi(_kpiCards(0), _today, True, _today, _yesterday, "vs yesterday")
            ApplyKpi(_kpiCards(1), _week, True, _week, _lastWeek, "vs last week")
            ApplyKpi(_kpiCards(2), _month, True, _month, _lastMonth, "vs last month")
            ApplyKpi(_kpiCards(3), _txToday, False, Nothing, Nothing, TxFootnote())
            Dim counts = {_lowStock, _pendingPos, _openShifts, _pendingRequests}
            For i As Integer = 0 To 3
                If _healthTiles(i) IsNot Nothing AndAlso Not _healthFailed Then _healthTiles(i).Value = counts(i)
            Next
            If _trendPanel IsNot Nothing Then _trendPanel.Invalidate()
            FillRecentList()
            _lastRefresh = DateTime.Now
        Catch ex As Exception
            ErrorLog.Write("AdminDash RefreshInPlace", ex)
        End Try
    End Sub

    ' =========================================================================
    '  1 — HEADER ROW  (greeting + date on the left, live clock on the right)
    ' =========================================================================
    Private Shared _clockPanel As Control

    Private Shared Function BuildHeaderRow() As Panel
        Dim row As New Panel With {.Dock = DockStyle.Top, .Height = 84, .BackColor = MintBg}

        Dim hour As Integer = DateTime.Now.Hour
        Dim partOfDay As String = If(hour < 12, "morning", If(hour < 18, "afternoon", "evening"))
        Dim who As String = If(String.IsNullOrWhiteSpace(Session.CurrentFullName), "there", Session.CurrentFullName)

        Dim lblGreet As New Label With {
            .Text = "Good " & partOfDay & ", " & who,
            .Font = Theme.Bold(24), .ForeColor = MintDark,
            .AutoSize = True, .Location = New Point(0, 8), .BackColor = Theme.Clear
        }
        Dim lblDate As New Label With {
            .Text = DateTime.Now.ToString("dddd, MMMM d, yyyy") & "   ·   here is how the store is doing",
            .Font = Theme.Regular(10.5F), .ForeColor = SubText,
            .AutoSize = True, .Location = New Point(2, 54), .BackColor = Theme.Clear
        }

        ' Live clock: the time, and under it a breathing dot with when the
        ' figures were last refreshed.
        Dim clock As New BufferedPanel With {.Size = New Size(260, 60), .BackColor = Theme.Clear}
        AddHandler clock.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim timeText As String = DateTime.Now.ToString("h:mm:ss tt")
                Dim tf As Font = Theme.Semibold(18)
                Dim tw As Integer = TextRenderer.MeasureText(timeText, tf).Width
                TextRenderer.DrawText(g, timeText, tf, New Point(clock.Width - tw, 2), MintDark)

                Dim sub_ As String = "Live  ·  updated " & AgoShort(_lastRefresh)
                Dim sf As Font = Theme.Regular(9)
                Dim sw As Integer = TextRenderer.MeasureText(sub_, sf).Width
                Dim sx As Integer = clock.Width - sw
                TextRenderer.DrawText(g, sub_, sf, New Point(sx, 38), SubText)
                Dim cy As Single = 38 + 8
                If Motion.Enabled Then
                    Dim p As Double = Motion.Phase(1800)
                    Dim r As Single = CSng(3 + 5 * p)
                    Using br As New SolidBrush(Theme.Alpha(Theme.Success, CInt(120 * (1 - p))))
                        g.FillEllipse(br, sx - 10 - r, cy - r, r * 2, r * 2)
                    End Using
                End If
                Using br As New SolidBrush(Theme.Success)
                    g.FillEllipse(br, sx - 14.0F, cy - 4, 8, 8)
                End Using
            End Sub
        Motion.Ticker(clock, 60)       ' breathing dot (no-op with motion off)
        _clockPanel = clock

        AddHandler row.Resize,
            Sub()
                clock.Left = row.Width - clock.Width
                clock.Top = 10
            End Sub

        row.Controls.Add(lblGreet)
        row.Controls.Add(lblDate)
        row.Controls.Add(clock)
        Return row
    End Function

    Private Shared Function AgoShort(t As DateTime) As String
        If t = DateTime.MinValue Then Return "—"
        Dim secs As Integer = CInt(Math.Floor((DateTime.Now - t).TotalSeconds))
        If secs < 10 Then Return "just now"
        If secs < 60 Then Return secs.ToString() & "s ago"
        Return Math.Floor(secs / 60.0).ToString("0") & "m ago"
    End Function

    ' =========================================================================
    '  2 — KPI ROW
    ' =========================================================================
    Private Shared Function BuildKpiRow() As Panel
        Dim bar As New Panel With {.Dock = DockStyle.Top, .Height = PageKit.KpiStripH, .BackColor = MintBg}

        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 4, .RowCount = 1,
            .BackColor = Theme.Clear, .CellBorderStyle = TableLayoutPanelCellBorderStyle.None
        }
        For i As Integer = 0 To 3
            grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25.0F))
        Next
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100))

        _kpiCards(0) = MakeKpiCard("Net sales today", Icons.Cart, True)
        _kpiCards(1) = MakeKpiCard("Net sales this week", Icons.Calendar, True)
        _kpiCards(2) = MakeKpiCard("Net sales this month", Icons.Chart, True)
        _kpiCards(3) = MakeKpiCard("Transactions today", Icons.List, False)
        ApplyKpi(_kpiCards(0), _today, True, _today, _yesterday, "vs yesterday")
        ApplyKpi(_kpiCards(1), _week, True, _week, _lastWeek, "vs last week")
        ApplyKpi(_kpiCards(2), _month, True, _month, _lastMonth, "vs last month")
        ApplyKpi(_kpiCards(3), _txToday, False, Nothing, Nothing, TxFootnote())

        For i As Integer = 0 To 3
            grid.Controls.Add(_kpiCards(i), i, 0)
        Next
        bar.Controls.Add(grid)
        Return bar
    End Function

    Private Shared Function TxFootnote() As String
        Return "across " & _cashiersToday.ToString() & If(_cashiersToday = 1, " cashier", " cashiers")
    End Function

    Private Shared Function MakeKpiCard(caption As String, glyph As String, isMoney As Boolean) As KpiCard
        Dim card As New KpiCard With {
            .Dock = DockStyle.Fill, .Margin = New Padding(0),
            .Caption = caption, .Glyph = glyph,
            .ChipTone = If(isMoney, Tone.Success, Tone.Brand)}
        If isMoney Then card.Formatter = Function(v) Money(v)
        Return card
    End Function

    ' Sets a card's figure (counting up from what it showed) and its footnote.
    ' With a prior period the trend arrow shows the change; with none, the
    ' footnote says "new" or "no change". Sales figures are after refunds.
    Private Shared Sub ApplyKpi(card As KpiCard, value As Decimal, isMoney As Boolean,
                                current As Decimal?, prior As Decimal?, footnote As String)
        If _kpiFailed Then
            card.DisplayText = "Couldn't load"
            Return
        End If
        card.DisplayText = Nothing
        Dim foot As String = footnote
        card.Trend = Nothing
        If current.HasValue AndAlso prior.HasValue Then
            If prior.Value = 0D Then
                foot = If(current.Value = 0D, "no change ", "new ") & footnote
            Else
                card.Trend = CDbl(Math.Round((current.Value - prior.Value) / Math.Abs(prior.Value) * 100D, 1))
            End If
        End If
        card.Footnote = foot
        card.Value = value
    End Sub

    Private Shared Function Money(v As Decimal) As String
        Return Peso & v.ToString("N2")
    End Function

    ' =========================================================================
    '  3 — SALES TREND CARD  (hover a day to read it; the line draws in)
    ' =========================================================================
    Private Shared Function BuildTrendCard() As Panel
        Dim wrap As New Panel With {.Dock = DockStyle.Top, .Height = 300, .BackColor = MintBg}

        Dim card As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = MintBg, .Padding = New Padding(PanelRenderer.ContentInset)}
        _trendPanel = card
        _hoverIdx = -1

        card.Controls.Add(New Label With {
            .Text = "Net sales  ·  last 30 days",
            .Font = Theme.Semibold(13), .ForeColor = MintDark,
            .AutoSize = True, .Location = New Point(22, 18), .BackColor = Theme.Clear
        })
        Dim hint As New Label With {
            .Text = "Point at the line to see a day",
            .Font = Theme.Regular(9), .ForeColor = FaintText,
            .AutoSize = True, .BackColor = Theme.Clear, .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }
        card.Controls.Add(hint)
        AddHandler card.Resize, Sub() hint.Location = New Point(card.Width - hint.Width - 26, 22)

        If _trendFailed Then
            card.Controls.Add(New Label With {
                .Text = "Couldn't load the sales trend.",
                .Font = Theme.Regular(10.5F), .ForeColor = FaintText,
                .AutoSize = True, .Location = New Point(22, 60), .BackColor = Theme.Clear
            })
            hint.Visible = False
            AddHandler card.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)
        Else
            AddHandler card.Paint,
                Sub(s, e)
                    PanelRenderer.Draw(CType(s, Panel), e, True)
                    DrawTrend(CType(s, Panel), e)
                    PanelRenderer.Draw(CType(s, Panel), e, False)
                End Sub
            AddHandler card.Resize, Sub() card.Invalidate()
            AddHandler card.MouseMove,
                Sub(s, e)
                    Dim idx As Integer = TrendIndexAt(card, e.X)
                    If idx <> _hoverIdx Then
                        _hoverIdx = idx
                        card.Invalidate()
                    End If
                End Sub
            AddHandler card.MouseLeave,
                Sub()
                    If _hoverIdx <> -1 Then
                        _hoverIdx = -1
                        card.Invalidate()
                    End If
                End Sub
            ' Draw the line in once the card is on screen.
            _drawIn = If(Motion.Enabled, 0.0, 1.0)
            AddHandler card.HandleCreated,
                Sub()
                    card.BeginInvoke(New MethodInvoker(
                        Sub()
                            Motion.Run(Motion.CountUpMs,
                                Sub(t)
                                    _drawIn = t
                                    If Not card.IsDisposed Then card.Invalidate()
                                End Sub, owner:=card, key:="drawin")
                        End Sub))
                End Sub
        End If

        wrap.Controls.Add(card)
        Return wrap
    End Function

    Private Const TR_LEFT As Integer = 74
    Private Const TR_RIGHT As Integer = 28
    Private Const TR_TOP As Integer = 62
    Private Const TR_BOTTOM As Integer = 44

    Private Shared Function TrendIndexAt(panel As Panel, x As Integer) As Integer
        If _trend.Count < 2 Then Return -1
        Dim gw As Integer = panel.ClientSize.Width - TR_LEFT - TR_RIGHT
        If gw <= 10 OrElse x < TR_LEFT - 12 OrElse x > TR_LEFT + gw + 12 Then Return -1
        Dim f As Double = (x - TR_LEFT) / CDbl(gw)
        Return Math.Max(0, Math.Min(_trend.Count - 1, CInt(Math.Round(f * (_trend.Count - 1)))))
    End Function

    Private Shared Sub DrawTrend(panel As Panel, e As PaintEventArgs)
        If _trend.Count < 2 Then Return

        Dim g = e.Graphics
        g.SmoothingMode = SmoothingMode.AntiAlias

        Dim rect As Rectangle = panel.ClientRectangle
        Dim gw As Integer = rect.Width - TR_LEFT - TR_RIGHT
        Dim gh As Integer = rect.Height - TR_TOP - TR_BOTTOM
        If gw <= 10 OrElse gh <= 10 Then Return

        Dim peak As Decimal = 0D
        For Each p In _trend
            If p.Value > peak Then peak = p.Value
        Next
        Dim maxVal As Decimal = NiceMax(peak)

        ' Gridlines + y labels (4 steps)
        Using gridPen As New Pen(GridLine, 1)
            Using lblBrush As New SolidBrush(FaintText)
                Dim lblFont As Font = Theme.Regular(9)
                For i As Integer = 4 To 1 Step -1
                    Dim stepVal As Decimal = maxVal * i / 4D
                    Dim y As Single = TR_TOP + gh - CSng(stepVal / maxVal) * gh
                    g.DrawLine(gridPen, CSng(TR_LEFT), y, CSng(TR_LEFT + gw), y)
                    g.DrawString(ShortMoney(stepVal), lblFont, lblBrush, 16, y - 8)
                Next
                g.DrawLine(gridPen, CSng(TR_LEFT), CSng(TR_TOP + gh), CSng(TR_LEFT + gw), CSng(TR_TOP + gh))
            End Using
        End Using

        Dim pts(_trend.Count - 1) As PointF
        For i As Integer = 0 To _trend.Count - 1
            Dim x As Single = TR_LEFT + CSng(i / (_trend.Count - 1)) * gw
            Dim y As Single = TR_TOP + gh - CSng(_trend(i).Value / maxVal) * gh
            pts(i) = New PointF(x, y)
        Next

        ' The line and its fill draw in from the left on first show.
        Dim state = g.Save()
        Dim revealX As Single = TR_LEFT - 4 + CSng((gw + 8) * Math.Max(0.0, Math.Min(1.0, _drawIn)))
        g.SetClip(New RectangleF(0, 0, revealX, rect.Height))

        Dim area As New List(Of PointF)(pts)
        area.Add(New PointF(pts(pts.Length - 1).X, TR_TOP + gh))
        area.Add(New PointF(pts(0).X, TR_TOP + gh))
        Using areaBrush As New LinearGradientBrush(New Rectangle(0, TR_TOP - 1, 10, gh + 2),
                                                   Theme.Alpha(MintPrimary, 70), Theme.Alpha(MintPrimary, 6), 90.0F)
            g.FillPolygon(areaBrush, area.ToArray())
        End Using
        Using linePen As New Pen(MintPrimary, 2.5F)
            linePen.LineJoin = LineJoin.Round
            g.DrawLines(linePen, pts)
        End Using
        g.Restore(state)

        ' Dots + x labels every 5th day
        Using dotBrush As New SolidBrush(MintPrimary)
            Using lblBrush As New SolidBrush(FaintText)
                Dim lblFont As Font = Theme.Regular(8.5F)
                For i As Integer = 0 To _trend.Count - 1
                    If i Mod 5 <> 0 AndAlso i <> _trend.Count - 1 Then Continue For
                    If pts(i).X <= revealX Then g.FillEllipse(dotBrush, pts(i).X - 3.5F, pts(i).Y - 3.5F, 7, 7)
                    Dim lbl As String = _trend(i).Day.ToString("M/d")
                    Dim tw As Single = g.MeasureString(lbl, lblFont).Width
                    g.DrawString(lbl, lblFont, lblBrush, pts(i).X - tw / 2, TR_TOP + gh + 10)
                Next
            End Using
        End Using

        ' Hover: guide line, ring on the day, and a small label with its figure.
        If _hoverIdx >= 0 AndAlso _hoverIdx < pts.Length AndAlso _drawIn >= 1.0 Then
            Dim hp As PointF = pts(_hoverIdx)
            Using guide As New Pen(Theme.Alpha(MintDark, 70), 1)
                guide.DashStyle = DashStyle.Dash
                g.DrawLine(guide, hp.X, CSng(TR_TOP - 6), hp.X, CSng(TR_TOP + gh))
            End Using
            Using ring As New SolidBrush(Theme.White)
                g.FillEllipse(ring, hp.X - 6, hp.Y - 6, 12, 12)
            End Using
            Using pen As New Pen(MintPrimary, 3)
                g.DrawEllipse(pen, hp.X - 5, hp.Y - 5, 10, 10)
            End Using

            Dim d = _trend(_hoverIdx)
            Dim line1 As String = d.Day.ToString("ddd, MMM d")
            Dim line2 As String = Money(d.Value)
            Dim f1 As Font = Theme.Regular(8.5F), f2 As Font = Theme.Bold(11)
            Dim w As Integer = Math.Max(TextRenderer.MeasureText(line1, f1).Width,
                                        TextRenderer.MeasureText(line2, f2).Width) + 20
            Dim h As Integer = 44
            Dim bx As Integer = CInt(hp.X) - w \ 2
            bx = Math.Max(TR_LEFT, Math.Min(rect.Width - TR_RIGHT - w, bx))
            Dim by As Integer = CInt(hp.Y) - h - 12
            If by < TR_TOP - 20 Then by = CInt(hp.Y) + 14
            Dim box As New Rectangle(bx, by, w, h)
            Using sh As New SolidBrush(Theme.Alpha(Color.Black, 28))
                g.FillRoundedRectangle(sh, New Rectangle(bx + 1, by + 3, w, h), Theme.RadiusMd)
            End Using
            Using br As New SolidBrush(Theme.Dark)
                g.FillRoundedRectangle(br, box, Theme.RadiusMd)
            End Using
            TextRenderer.DrawText(g, line1, f1, New Point(bx + 10, by + 5), Theme.N200)
            TextRenderer.DrawText(g, line2, f2, New Point(bx + 10, by + 20), Theme.White)
        End If
    End Sub

    ' Rounds a peak up to a readable axis maximum.
    Private Shared Function NiceMax(v As Decimal) As Decimal
        If v <= 0D Then Return 1000D
        Dim d As Double = CDbl(v)
        Dim mag As Double = Math.Pow(10, Math.Floor(Math.Log10(d)))
        Dim n As Double = Math.Ceiling(d / mag * 2.0R) / 2.0R * mag
        If n <= 0 Then Return 1000D
        Return CDec(n)
    End Function

    Private Shared Function ShortMoney(v As Decimal) As String
        If v >= 1000000D Then Return Peso & (v / 1000000D).ToString("0.#") & "M"
        If v >= 1000D Then Return Peso & (v / 1000D).ToString("0.#") & "k"
        Return Peso & v.ToString("0")
    End Function

    ' =========================================================================
    '  4 — STORE HEALTH STRIP  (each tile opens the list behind its number)
    ' =========================================================================
    Private Shared Function BuildHealthStrip() As Panel
        Dim bar As New Panel With {.Dock = DockStyle.Top, .Height = PageKit.KpiStripH, .BackColor = MintBg}

        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 4, .RowCount = 1,
            .BackColor = Theme.Clear, .CellBorderStyle = TableLayoutPanelCellBorderStyle.None
        }
        For i As Integer = 0 To 3
            grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25.0F))
        Next
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100))

        _healthTiles(0) = MakeHealthTile("Low stock", _lowStock,
                                "includes out of stock",
                                Tone.Danger, Icons.Warning, "lowstock")
        _healthTiles(1) = MakeHealthTile("Open purchase orders", _pendingPos,
                                "not yet fully received", Tone.Warning, Icons.Truck, "openpos")
        _healthTiles(2) = MakeHealthTile("Open shifts", _openShifts,
                                "cash drawers open right now", Tone.Success, Icons.Clock, "")
        _healthTiles(3) = MakeHealthTile("Requests to approve", _pendingRequests,
                                "waiting for your approval", Tone.Warning, Icons.Checklist, "requests")

        For i As Integer = 0 To 3
            grid.Controls.Add(_healthTiles(i), i, 0)
        Next
        bar.Controls.Add(grid)
        Return bar
    End Function

    Private Shared Function MakeHealthTile(caption As String, count As Integer,
                                           subLabel As String, chipTone As Tone, glyph As String,
                                           navKey As String) As KpiCard
        Dim tile As New KpiCard With {
            .Dock = DockStyle.Fill, .Margin = New Padding(0),
            .Caption = caption, .Glyph = glyph, .ChipTone = chipTone,
            .Footnote = subLabel, .Clickable = (navKey <> "")}
        If _healthFailed Then
            tile.DisplayText = "Couldn't load"
            tile.Footnote = ""
            Return tile
        End If
        tile.Value = count

        If navKey <> "" Then
            AddHandler tile.Click,
                Sub()
                    Dim nav = NavigateTo
                    If nav Is Nothing Then Return
                    Try
                        nav(navKey)
                    Catch ex As Exception
                        ErrorLog.Write("AdminDash navigate error", ex)
                    End Try
                End Sub
        End If
        Return tile
    End Function

    ' =========================================================================
    '  5 — RECENT ACTIVITY
    ' =========================================================================
    Private Shared Function RecentWrapHeight() As Integer
        Dim visibleRows As Integer = Math.Min(_activity.Count, ACT_MAX_ROWS)
        Dim contentH As Integer = If(_activityFailed OrElse _activity.Count = 0, 80, visibleRows * ACT_ROW_H)
        Return ACT_HEADER_H + ACT_PAD_TOP + contentH + ACT_PAD_BOTTOM + PanelRenderer.ContentInset * 2
    End Function

    Private Shared Function BuildRecentCard() As Panel
        Dim wrap As New Panel With {.Dock = DockStyle.Top, .Height = RecentWrapHeight(), .BackColor = MintBg}
        _recentWrap = wrap

        Dim card As New BufferedPanel With {
            .Dock = DockStyle.Fill, .BackColor = MintBg,
            .Padding = New Padding(PanelRenderer.ContentInset)
        }
        AddHandler card.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        Dim header As New Panel With {.Dock = DockStyle.Top, .Height = ACT_HEADER_H, .BackColor = Theme.Clear}
        header.Controls.Add(New Label With {
            .Text = "Recent activity",
            .Font = Theme.Semibold(13), .ForeColor = MintDark,
            .AutoSize = True, .Location = New Point(22, 18), .BackColor = Theme.Clear
        })
        header.Controls.Add(New Label With {
            .Text = "who did what, newest first",
            .Font = Theme.Regular(9), .ForeColor = FaintText,
            .AutoSize = True, .Location = New Point(170, 23), .BackColor = Theme.Clear
        })
        ' "View all" opens the full Activity Log.
        Dim viewAll As New Label With {
            .Text = "View all activity  " & ChrW(8250),
            .Font = Theme.Semibold(9.5F), .ForeColor = MintPrimary,
            .AutoSize = True, .Cursor = Cursors.Hand, .BackColor = Theme.Clear
        }
        AddHandler viewAll.MouseEnter, Sub() viewAll.Font = Theme.GetFont("Segoe UI", 9.5F, FontStyle.Bold Or FontStyle.Underline)
        AddHandler viewAll.MouseLeave, Sub() viewAll.Font = Theme.Semibold(9.5F)
        AddHandler viewAll.Click,
            Sub()
                Dim nav = NavigateTo
                If nav IsNot Nothing Then nav("activity")
            End Sub
        header.Controls.Add(viewAll)
        AddHandler header.Resize, Sub() viewAll.Location = New Point(header.Width - viewAll.Width - 22, 22)
        AddHandler header.Paint,
            Sub(s, e)
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 20, header.Height - 1, header.Width - 20, header.Height - 1)
                End Using
            End Sub

        Dim bottomPad As New Panel With {.Dock = DockStyle.Bottom, .Height = ACT_PAD_BOTTOM, .BackColor = Theme.Clear}

        Dim list As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .AutoScroll = True}
        _recentList = list
        AddHandler list.Resize,
            Sub()
                For Each c As Control In list.Controls
                    If c.Dock = DockStyle.None Then c.Width = list.ClientSize.Width - ACT_PAD_X * 2
                Next
            End Sub

        card.Controls.Add(bottomPad)
        card.Controls.Add(header)
        card.Controls.Add(list)
        header.BringToFront()
        list.BringToFront()
        list.AutoScrollMinSize = New Size(0, 1)
        FillRecentList()

        wrap.Controls.Add(card)
        Return wrap
    End Function

    ' (Re)fills the feed rows; used on first render and by the minute refresh.
    Private Shared Sub FillRecentList()
        Dim list As Panel = _recentList
        If list Is Nothing OrElse list.IsDisposed Then Return
        list.SuspendLayout()
        Dim old = list.Controls.Cast(Of Control).ToList()
        list.Controls.Clear()
        For Each c In old
            c.Dispose()
        Next
        If _activityFailed Then
            list.Controls.Add(MessageRow("Couldn't load recent activity."))
        ElseIf _activity.Count = 0 Then
            list.Controls.Add(MessageRow("No activity recorded yet."))
        Else
            Dim y As Integer = ACT_PAD_TOP
            For Each entry As ActivityEntry In _activity
                Dim row As Panel = BuildActivityRow(entry, ACT_ROW_H)
                row.Location = New Point(ACT_PAD_X, y)
                row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                list.Controls.Add(row)
                row.Width = list.ClientSize.Width - ACT_PAD_X * 2
                y += ACT_ROW_H
            Next
        End If
        list.ResumeLayout()
        If _recentWrap IsNot Nothing AndAlso Not _recentWrap.IsDisposed Then _recentWrap.Height = RecentWrapHeight()
    End Sub

    Private Shared Function MessageRow(text As String) As Panel
        Dim p As New Panel With {
            .Height = 80, .Dock = DockStyle.Top, .BackColor = Theme.Clear
        }
        p.Controls.Add(New Label With {
            .Text = text,
            .Font = Theme.Regular(10.5F),
            .ForeColor = FaintText,
            .AutoSize = True,
            .Location = New Point(22, 26),
            .BackColor = Theme.Clear
        })
        Return p
    End Function

    ' One feed line: avatar (role colour), "Name  [Role]  did what", the
    ' @username and details under it, and how long ago on the right. The words
    ' come from the Activity Log, so both screens describe an action the same way.
    Private Shared Function BuildActivityRow(entry As ActivityEntry, height As Integer) As Panel
        Dim p As New BufferedPanel With {.Height = height, .BackColor = Theme.Clear}
        Dim sev = AdminActivityLogPanelBuilder.SeverityOf(entry.Action)

        AddHandler p.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                If TypeOf p.Tag Is Boolean AndAlso CBool(p.Tag) Then
                    Using br As New SolidBrush(RowHover)
                        e.Graphics.FillRoundedRectangle(br, New Rectangle(8, 3, p.Width - 16, height - 6), Theme.RadiusMd)
                    End Using
                End If
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 10, p.Height - 1, p.Width - 10, p.Height - 1)
                End Using
            End Sub

        Dim role As String = If(entry.HasUser, entry.RoleName, "")
        Dim avatar As Control = RoleStyle.Avatar(If(entry.HasUser, entry.FullName, "System"),
                                                 entry.Username, role, 32)
        Dim lblWho As New Label With {
            .Text = If(Not entry.HasUser, "System",
                       If(String.IsNullOrWhiteSpace(entry.FullName), "(deleted user)", entry.FullName)),
            .Font = Theme.Semibold(10.5F), .ForeColor = MintDark,
            .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim chip As StatusBadge = RoleStyle.Chip(If(role = "", "No role", role))
        chip.Visible = False              ' the role reads on the grey line, as in the Activity Log
        Dim whatWords As String = AdminActivityLogPanelBuilder.FriendlyAction(entry.Action)
        If whatWords.Length > 1 Then whatWords = Char.ToLower(whatWords(0)) & whatWords.Substring(1)
        Dim lblWhat As New Label With {
            .Text = whatWords,
            .Font = Theme.Regular(10.5F),
            .ForeColor = If(sev.notable, sev.fore, Theme.N800),
            .AutoSize = False, .AutoEllipsis = True, .Height = 20, .BackColor = Theme.Clear
        }
        Dim subText As String = If(entry.HasUser AndAlso entry.Username <> "", "@" & entry.Username, "")
        If role <> "" Then subText &= If(subText = "", "", "  ·  ") & role
        If entry.Details <> "" Then subText &= If(subText = "", "", "  ·  ") & entry.Details
        Dim lblSub As New Label With {
            .Text = subText, .Font = Theme.Regular(8.5F), .ForeColor = FaintText,
            .AutoSize = False, .AutoEllipsis = True, .Height = 16, .BackColor = Theme.Clear
        }
        Dim lblTime As New Label With {
            .Text = RelativeTime(entry.CreatedAt), .Font = Theme.Regular(9.5F),
            .ForeColor = FaintText, .AutoSize = True, .BackColor = Theme.Clear
        }

        p.Controls.AddRange({avatar, lblWho, chip, lblWhat, lblSub, lblTime})

        AddHandler p.Resize,
            Sub()
                avatar.Left = 10 : avatar.Top = (height - avatar.Height) \ 2
                lblTime.Left = p.Width - lblTime.PreferredWidth - 12
                lblTime.Top = (height - lblTime.Height) \ 2
                Dim x As Integer = avatar.Right + 12
                Dim top1 As Integer = (height - (20 + lblSub.Height)) \ 2
                lblWho.Left = x : lblWho.Top = top1 + (20 - lblWho.Height) \ 2
                chip.Left = lblWho.Right + 6 : chip.Top = top1 + (20 - chip.Height) \ 2
                lblWhat.Left = If(chip.Visible, chip.Right + 8, lblWho.Right + 2) : lblWhat.Top = top1
                lblWhat.Width = Math.Max(40, lblTime.Left - lblWhat.Left - 12)
                lblSub.Left = x : lblSub.Top = top1 + 20
                lblSub.Width = Math.Max(40, lblTime.Left - x - 12)
            End Sub

        PropagateHover(p)
        Return p
    End Function

    Private Shared Function RelativeTime(t As DateTime) As String
        If t = DateTime.MinValue Then Return "—"
        Dim span As TimeSpan = DateTime.Now - t
        If span.TotalMinutes < 1 Then Return "just now"
        If span.TotalMinutes < 60 Then Return Math.Floor(span.TotalMinutes).ToString("0") & "m ago"
        If span.TotalHours < 24 Then Return Math.Floor(span.TotalHours).ToString("0") & "h ago"
        If span.TotalDays < 7 Then Return Math.Floor(span.TotalDays).ToString("0") & "d ago"
        Return t.ToString("MMM d, h:mm tt")
    End Function

    ' =========================================================================
    '  SHARED HELPERS  (same implementations as the Accountant panels)
    ' =========================================================================
    Private Shared Sub RoundLabel(lbl As Label, radius As Integer)
        Dim apply As Action =
            Sub()
                Dim path As New GraphicsPath()
                Dim r As Integer = radius
                If lbl.Width <= r OrElse lbl.Height <= r Then Return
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
