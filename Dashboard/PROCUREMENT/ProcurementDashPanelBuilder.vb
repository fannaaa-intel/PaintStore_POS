Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  ProcurementDashPanelBuilder
'  Screen 1 — Procurement Dashboard.
'
'  LAYOUT
'  ------
'    Greeting row             : greeting, date, "N requests to order" badge
'    KPI row                  : 4 KpiCards (two open other screens)
'    Lists                    : two side-by-side list cards
'                                 left  = Pending Requests (newest first, max 8)
'                                 right = POs Due Soon (Ordered, expected within 7d)
'
'  Each pending-request row shows: product name, requested qty, who requested it,
'  and how long ago. Its "Review" link jumps to the Purchase Orders screen with
'  that request pre-loaded via PROCUREMENT_STAFF.OpenPOWithRequest(requestId).
'
'  Same Shared-only, no-instance-state pattern as the inventory builders. The
'  look (greeting, KpiCards, Card lists, StatusBadges) matches the other homes.
' =============================================================================
Public Class ProcurementDashPanelBuilder

    ' ── DATA MODELS ──────────────────────────────────────────────────────────────
    Private Class PendingReq
        Public RequestId As Integer
        Public ProductName As String
        Public QtyRequested As Integer
        Public RequestedBy As String
        Public CreatedAt As DateTime
    End Class

    Private Class DuePO
        Public PoId As Integer
        Public PoNo As String
        Public SupplierName As String
        Public ExpectedDate As DateTime
        Public HasExpected As Boolean
        Public ItemCount As Integer
        Public TotalCost As Decimal
        Public Status As String
    End Class

    ' ── STATE ────────────────────────────────────────────────────────────────────
    Private Shared containerRef As Panel
    Private Shared pending As New List(Of PendingReq)
    Private Shared dueSoon As New List(Of DuePO)

    Private Shared kpiPending As Integer
    Private Shared kpiActivePOs As Integer
    Private Shared kpiExpectedWeek As Integer
    Private Shared kpiTotalValue As Decimal

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadDash(container As Panel)
        containerRef = container
        LoadData()

        container.SuspendLayout()
        container.Controls.Clear()
        container.BackColor = Theme.PageBg

        ' Same frame as the other role homes: greeting, KPI row, two list cards.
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
            .Height = headerH + kpiH + LIST_MIN_H}
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, headerH))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, kpiH))
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        scroll.Controls.Add(grid)

        grid.Controls.Add(BuildGreeting(inset), 0, 0)
        grid.Controls.Add(BuildKpiRow(), 0, 1)

        Dim lists As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        lists.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        lists.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        lists.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        lists.Controls.Add(BuildPendingCard(), 0, 0)
        lists.Controls.Add(BuildDueSoonCard(), 1, 0)
        grid.Controls.Add(lists, 0, 2)

        Dim layoutAll As Action =
            Sub()
                Dim avail As Integer = scroll.ClientSize.Height - scroll.Padding.Vertical
                grid.Height = Math.Max(headerH + kpiH + LIST_MIN_H, avail)
            End Sub
        AddHandler scroll.Resize, Sub() layoutAll()
        layoutAll()

        container.ResumeLayout(True)
        layoutAll()
    End Sub

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Sub LoadData()
        pending.Clear()
        dueSoon.Clear()
        kpiPending = 0
        kpiActivePOs = 0
        kpiExpectedWeek = 0
        kpiTotalValue = 0D

        Try
            Using conn = Db.GetConnection()
                conn.Open()

                ' ---- KPI 1: Approved requests ----
                ' Requests reach Procurement only once the admin approves them;
                ' 'Pending' ones are still waiting for that decision.
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM purchase_requests pr WHERE pr.status = 'Approved'" &
                    StockRequests.PrOnly(conn, "pr"), conn)
                    kpiPending = Convert.ToInt32(cmd.ExecuteScalar())
                End Using

                ' ---- KPI 2: Active POs (not Received / Cancelled) ----
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM purchase_orders " &
                    "WHERE status NOT IN ('Received','Cancelled')", conn)
                    kpiActivePOs = Convert.ToInt32(cmd.ExecuteScalar())
                End Using

                ' ---- KPI 3: Expected deliveries this week ----
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM purchase_orders " &
                    "WHERE status NOT IN ('Received','Cancelled') " &
                    "AND expected_date IS NOT NULL " &
                    "AND expected_date BETWEEN CURDATE() AND CURDATE() + INTERVAL 7 DAY", conn)
                    kpiExpectedWeek = Convert.ToInt32(cmd.ExecuteScalar())
                End Using

                ' ---- KPI 4: Total value of active POs ----
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(total_cost), 0) FROM purchase_orders " &
                    "WHERE status NOT IN ('Received','Cancelled')", conn)
                    kpiTotalValue = Convert.ToDecimal(cmd.ExecuteScalar())
                End Using

                ' ---- Pending requests list (newest first, max 8) ----
                ' One row per REQUEST, which is what a dashboard summary wants.
                ' A request is a basket of products though (migrations.sql
                ' section 14), so naming only its first product would understate
                ' it -- the line counts come along and a multi-product request
                ' is labelled by its size instead.
                Using cmd As New MySqlCommand(
                    "SELECT pr.request_id, p.name AS pname, pr.qty_requested, " &
                    "u.full_name AS reqby, pr.created_at, " &
                    "(SELECT COUNT(*) FROM purchase_request_items pri " &
                    " WHERE pri.request_id = pr.request_id) AS n_items, " &
                    "(SELECT COALESCE(SUM(pri.qty_requested),0) FROM purchase_request_items pri " &
                    " WHERE pri.request_id = pr.request_id) AS n_units " &
                    "FROM purchase_requests pr " &
                    "JOIN products p ON pr.product_id = p.product_id " &
                    "LEFT JOIN users u ON pr.requested_by = u.user_id " &
                    "WHERE pr.status = 'Approved'" & StockRequests.PrOnly(conn, "pr") &
                    "ORDER BY pr.created_at DESC " &
                    "LIMIT 8", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim nItems As Integer = SafeInt(rdr("n_items"))
                            Dim nUnits As Integer = SafeInt(rdr("n_units"))
                            Dim legacyQty As Integer = SafeInt(rdr("qty_requested"))
                            pending.Add(New PendingReq With {
                                .RequestId = SafeInt(rdr("request_id")),
                                .ProductName = If(nItems > 1,
                                                  nItems & " products",
                                                  rdr("pname").ToString()),
                                .QtyRequested = If(nUnits > 0, nUnits, legacyQty),
                                .RequestedBy = If(IsDBNull(rdr("reqby")), "Unknown", rdr("reqby").ToString()),
                                .CreatedAt = If(IsDBNull(rdr("created_at")), DateTime.Now, Convert.ToDateTime(rdr("created_at")))
                            })
                        End While
                    End Using
                End Using

                ' ---- POs due soon (Ordered, expected within 7 days) ----
                Using cmd As New MySqlCommand(
                    "SELECT po.po_id, po.po_no, s.name AS sname, po.expected_date, " &
                    "po.total_cost, po.status, " &
                    "(SELECT COUNT(*) FROM po_items pi WHERE pi.po_id = po.po_id) AS item_count " &
                    "FROM purchase_orders po " &
                    "JOIN suppliers s ON po.supplier_id = s.supplier_id " &
                    "WHERE po.status = 'Ordered' AND po.expected_date IS NOT NULL " &
                    "AND po.expected_date <= CURDATE() + INTERVAL 7 DAY " &
                    "ORDER BY po.expected_date ASC " &
                    "LIMIT 8", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim hasExp As Boolean = Not IsDBNull(rdr("expected_date"))
                            dueSoon.Add(New DuePO With {
                                .PoId = SafeInt(rdr("po_id")),
                                .PoNo = rdr("po_no").ToString(),
                                .SupplierName = rdr("sname").ToString(),
                                .HasExpected = hasExp,
                                .ExpectedDate = If(hasExp, Convert.ToDateTime(rdr("expected_date")), DateTime.MinValue),
                                .TotalCost = If(IsDBNull(rdr("total_cost")), 0D, Convert.ToDecimal(rdr("total_cost"))),
                                .Status = rdr("status").ToString(),
                                .ItemCount = SafeInt(rdr("item_count"))
                            })
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load the procurement dashboard:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' =========================================================================
    '  GREETING + KPI ROW
    ' =========================================================================
    Private Const LIST_MIN_H As Integer = 320
    Private Const ROW_H As Integer = 52

    Private Shared Function BuildGreeting(inset As Integer) As Panel
        Dim firstName As String = If(Session.CurrentFullName, "")
        If firstName.Contains(" ") Then firstName = firstName.Split(" "c)(0)
        Dim header As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.PageBg, .Margin = New Padding(inset, 0, inset, 0)}
        Dim lblGreet As New Label With {
            .Text = Fmt.Greeting() & If(firstName <> "", ", " & firstName, ""),
            .Font = Theme.Semibold(Theme.Dense(18, 16)),
            .ForeColor = Theme.N900, .AutoSize = True, .Location = New Point(0, 0), .UseMnemonic = False}
        Dim lblSub As New Label With {
            .Text = DateTime.Now.ToString("dddd") & ", " & Fmt.Date(DateTime.Now) & "   ·   " & SubtitleText(),
            .Font = Theme.FontBody, .ForeColor = Theme.N500, .AutoSize = True,
            .Location = New Point(1, lblGreet.Bottom + 2)}
        Dim badgeText As String
        Dim badgeTone As Tone
        If kpiPending = 0 Then
            badgeText = "Nothing to order" : badgeTone = Tone.Success
        Else
            badgeText = kpiPending & If(kpiPending = 1, " request", " requests") & " to order"
            badgeTone = Tone.Warning
        End If
        Dim badge As New StatusBadge With {.Text = badgeText, .BadgeTone = badgeTone}
        header.Controls.AddRange({lblGreet, lblSub, badge})
        AddHandler header.Resize,
            Sub()
                lblSub.Top = lblGreet.Bottom + 2
                badge.Location = New Point(header.Width - badge.Width,
                                           lblGreet.Top + (lblGreet.Height - badge.Height) \ 2)
            End Sub
        Return header
    End Function

    Private Shared Function SubtitleText() As String
        Return kpiActivePOs & " active " & If(kpiActivePOs = 1, "purchase order", "purchase orders")
    End Function

    Private Shared Function BuildKpiRow() As TableLayoutPanel
        Dim kpiRow As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 4, .RowCount = 1, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        For i = 0 To 3
            kpiRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25.0F))
        Next
        kpiRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        Dim kpis() As (caption As String, value As Decimal, foot As String, glyph As String, tone As Tone, target As String, money As Boolean) = {
            ("Approved requests", kpiPending, "Approved by admin, ready to order", Icons.Checklist, Tone.Warning, "", False),
            ("Active POs", kpiActivePOs, "Not received or cancelled", Icons.Document, Tone.Brand, "po", False),
            ("Expected this week", kpiExpectedWeek, "Due within 7 days", Icons.Truck, Tone.Info, "delivery", False),
            ("Total PO value", kpiTotalValue, "Active purchase orders", Icons.Calculator, Tone.Success, "po", True)
        }
        For i As Integer = 0 To 3
            Dim k = kpis(i)
            Dim card As New KpiCard With {
                .Dock = DockStyle.Fill, .Margin = New Padding(0), .Caption = k.caption,
                .Glyph = k.glyph, .ChipTone = k.tone, .Footnote = k.foot,
                .Clickable = (k.target <> "")}
            If k.money Then card.Formatter = Function(v) Fmt.Peso(v)
            card.Value = k.value
            If k.target <> "" Then
                Dim target As String = k.target
                Tips.Set(card, If(target = "po", "Open Purchase Orders", "Open Delivery Tracking"))
                AddHandler card.Click, Sub(s, e) Navigate(CType(s, Control), target)
            End If
            kpiRow.Controls.Add(card, i, 0)
        Next
        Return kpiRow
    End Function

    ' =========================================================================
    '  LIST CARDS
    ' =========================================================================
    Private Shared Function MakeListCard(title As String, subtitle As String, glyph As String, tone As Tone) As Card
        Dim card As New Card With {.Dock = DockStyle.Fill, .Margin = New Padding(0)}
        card.Padding = New Padding(Card.Inset + 1, Card.Inset - 1, Card.Inset + 1, Card.Inset + Theme.RadiusLg \ 2)
        Dim header As Panel = CardHeader.Create(title, glyph, subtitle, tone)
        card.Controls.Add(header)
        Return card
    End Function

    ' Grey column band. cols: (label, x, rightAligned)
    Private Shared Function MakeColBand(ParamArray cols() As Label) As Panel
        Dim band As New Panel With {.Height = Theme.HeaderRowH, .Dock = DockStyle.Top, .BackColor = Theme.N100}
        For Each l In cols
            l.AutoSize = True
            band.Controls.Add(l)
        Next
        AddHandler band.Resize,
            Sub()
                For Each l As Control In band.Controls
                    l.Top = (band.Height - l.Height) \ 2
                Next
            End Sub
        Return band
    End Function

    Private Shared Function MakeRowsHost(card As Card) As Panel
        Dim rowsHost As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0, .AutoScroll = True}
        card.Controls.Add(rowsHost)
        rowsHost.BringToFront()
        Return rowsHost
    End Function

    Private Shared Sub AddRows(rowsHost As Panel, rows As IEnumerable(Of Panel))
        Dim y As Integer = 0
        For Each row In rows
            row.Location = New Point(0, y)
            row.Width = rowsHost.ClientSize.Width
            row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
            rowsHost.Controls.Add(row)
            y += row.Height
        Next
        AddHandler rowsHost.Resize, Sub() ReflowRows(rowsHost)
        AddHandler rowsHost.VisibleChanged,
            Sub()
                If rowsHost.Visible Then ReflowRows(rowsHost)
            End Sub
        TableStyle.RevealRows(rowsHost)
    End Sub

    Private Shared Function MakeRow() As Panel
        Dim row As New BufferedPanel With {.Height = ROW_H, .BackColor = Theme.N0}
        TableStyle.AttachDivider(row)
        Return row
    End Function

    Private Shared Function CellLabel(text As String, Optional strong As Boolean = False,
                                      Optional clr As Color = Nothing) As Label
        Return New Label With {
            .Text = text, .Font = If(strong, Theme.FontBodyStrong, Theme.FontBody),
            .ForeColor = If(clr.IsEmpty, If(strong, Theme.N900, Theme.N600), clr),
            .AutoSize = True, .BackColor = Theme.Clear, .UseMnemonic = False}
    End Function

    ' =========================================================================
    '  LEFT CARD — APPROVED REQUESTS
    ' =========================================================================
    Private Shared Function BuildPendingCard() As Panel
        Dim card As Card = MakeListCard("Approved Requests",
            If(pending.Count = 0, "Nothing waiting", pending.Count & If(pending.Count = 1, " request", " requests") & " ready to order"),
            Icons.Checklist, Tone.Warning)
        card.Margin = New Padding(0)

        If pending.Count = 0 Then
            Dim host As Panel = MakeRowsHost(card)
            host.Controls.Add(MakeEmpty("All caught up", "No approved requests are waiting.", Icons.Completed))
            Return card
        End If

        Dim chProduct = TableStyle.HeaderLabel("Product")
        Dim chQty = TableStyle.HeaderLabel("Qty")
        Dim chBy = TableStyle.HeaderLabel("Requested by")
        Dim chWhen = TableStyle.HeaderLabel("When")
        Dim chAction = TableStyle.HeaderLabel("Action")
        Dim band As Panel = MakeColBand(chProduct, chQty, chBy, chWhen, chAction)
        AddHandler band.Resize,
            Sub()
                Dim w As Integer = band.Width
                chProduct.Left = Theme.S4
                chQty.Left = 220
                chBy.Left = 300
                chWhen.Left = 470
                chWhen.Visible = (w >= PENDING_WHEN_MIN_W)
                chAction.Left = w - chAction.Width - Theme.S4
            End Sub
        card.Controls.Add(band)
        band.BringToFront()

        Dim rowsHost As Panel = MakeRowsHost(card)
        AddRows(rowsHost, pending.Select(Function(r) BuildPendingRow(r)).ToList())
        Return card
    End Function

    Private Shared Function BuildPendingRow(req As PendingReq) As Panel
        Dim row As Panel = MakeRow()
        Dim h As Integer = ROW_H

        Dim lblName As Label = CellLabel(req.ProductName, True)
        Dim qty As New StatusBadge With {.Text = "×" & req.QtyRequested, .BadgeTone = Tone.Brand, .ShowDot = False}
        Dim lblBy As Label = CellLabel(req.RequestedBy)
        Dim lblWhen As Label = CellLabel(TimeAgo(req.CreatedAt), False, Theme.N500)

        Dim btnReview As AppButton = AppButton.Create("Review", ButtonVariant.Ghost, Icons.ChevronRight, Nothing, AppButtonSize.Sm)
        btnReview.SurfaceColor = Theme.N0
        btnReview.TabStop = False
        Dim capId As Integer = req.RequestId
        AddHandler btnReview.Click, Sub() OpenReview(capId)
        Tips.Set(btnReview, "Start a purchase order from this request")

        row.Controls.AddRange({lblName, qty, lblBy, lblWhen, btnReview})
        AddHandler row.Resize,
            Sub()
                Dim w As Integer = row.Width
                Dim showWhen As Boolean = (w >= PENDING_WHEN_MIN_W)
                btnReview.Left = w - btnReview.Width - Theme.S3
                btnReview.Top = (h - btnReview.Height) \ 2
                TextFit.Clamp(lblName, 220 - Theme.S4 - 12)
                lblName.Left = Theme.S4 : lblName.Top = (h - lblName.Height) \ 2
                qty.Left = 220 : qty.Top = (h - qty.Height) \ 2
                TextFit.Clamp(lblBy, If(showWhen, 470, btnReview.Left) - 300 - 12)
                lblBy.Left = 300 : lblBy.Top = (h - lblBy.Height) \ 2
                lblWhen.Left = 470 : lblWhen.Top = (h - lblWhen.Height) \ 2
                lblWhen.Visible = showWhen
            End Sub
        TableStyle.AttachRowHover(row)
        Return row
    End Function

    ' =========================================================================
    '  RIGHT CARD — POs DUE SOON
    ' =========================================================================
    ' On a narrow card (smaller screens) the least important column is dropped
    ' so the names keep enough room; they end in "..." when still too long.
    Private Const PENDING_WHEN_MIN_W As Integer = 620
    Private Const DUE_ITEMS_MIN_W As Integer = 620

    Private Shared Function DueSupplierLeft(w As Integer) As Integer
        Return If(w >= DUE_ITEMS_MIN_W, 190, 150)
    End Function

    Private Shared Function BuildDueSoonCard() As Panel
        Dim card As Card = MakeListCard("POs Due Soon",
            If(dueSoon.Count = 0, "Nothing due in the next 7 days", dueSoon.Count & If(dueSoon.Count = 1, " order", " orders") & " expected within 7 days"),
            Icons.Truck, Tone.Info)

        If dueSoon.Count = 0 Then
            Dim host As Panel = MakeRowsHost(card)
            host.Controls.Add(MakeEmpty("Nothing due", "No ordered POs are expected in the next 7 days.", Icons.Calendar))
            Return card
        End If

        Dim chPo = TableStyle.HeaderLabel("PO no.")
        Dim chSupplier = TableStyle.HeaderLabel("Supplier")
        Dim chItems = TableStyle.HeaderLabel("Items")
        Dim chCost = TableStyle.HeaderLabel("Total")
        Dim chStatus = TableStyle.HeaderLabel("Status")
        Dim band As Panel = MakeColBand(chPo, chSupplier, chItems, chCost, chStatus)
        AddHandler band.Resize,
            Sub()
                Dim w As Integer = band.Width
                chPo.Left = Theme.S4
                chSupplier.Left = DueSupplierLeft(w)
                chItems.Left = w - 300
                chItems.Visible = (w >= DUE_ITEMS_MIN_W)
                chCost.Left = w - 210
                chStatus.Left = w - 105
            End Sub
        card.Controls.Add(band)
        band.BringToFront()

        Dim rowsHost As Panel = MakeRowsHost(card)
        AddRows(rowsHost, dueSoon.Select(Function(po) BuildDueRow(po)).ToList())
        Return card
    End Function

    Private Shared Function BuildDueRow(po As DuePO) As Panel
        Dim row As Panel = MakeRow()
        Dim h As Integer = ROW_H

        Dim lblPo As Label = CellLabel(po.PoNo, True)
        Dim lblSupplier As Label = CellLabel(po.SupplierName)
        Dim lblItems As Label = CellLabel(po.ItemCount & If(po.ItemCount = 1, " item", " items"), False, Theme.N500)
        Dim lblCost As Label = CellLabel(Fmt.Peso(po.TotalCost), True)
        Dim st = DueBadge(po)
        Dim badge As New StatusBadge With {.Text = st.text, .BadgeTone = st.tone}

        row.Controls.AddRange({lblPo, lblSupplier, lblItems, lblCost, badge})
        AddHandler row.Resize,
            Sub()
                Dim w As Integer = row.Width
                lblPo.Left = Theme.S4 : lblPo.Top = (h - lblPo.Height) \ 2
                Dim showItems As Boolean = (w >= DUE_ITEMS_MIN_W)
                Dim supLeft As Integer = DueSupplierLeft(w)
                TextFit.Clamp(lblSupplier, If(showItems, w - 300, w - 210) - supLeft - 12)
                lblSupplier.Left = supLeft : lblSupplier.Top = (h - lblSupplier.Height) \ 2
                lblItems.Left = w - 300 : lblItems.Top = (h - lblItems.Height) \ 2
                lblItems.Visible = showItems
                lblCost.Left = w - 210 : lblCost.Top = (h - lblCost.Height) \ 2
                badge.Left = w - 105 : badge.Top = (h - badge.Height) \ 2
            End Sub
        TableStyle.AttachRowHover(row)
        Return row
    End Function

    Private Shared Function MakeEmpty(title As String, hint As String, glyph As String) As Control
        Dim es As Control = EmptyState.Create(title, hint, glyph)
        es.Dock = DockStyle.Fill
        Return es
    End Function

    Private Shared Sub ReflowRows(host As Panel)
        If host Is Nothing Then Return
        Dim w As Integer = host.ClientSize.Width
        For Each c As Control In host.Controls
            c.Width = w
        Next
    End Sub

    ' =========================================================================
    '  RELATIVE TIME + DUE TEXT
    ' =========================================================================
    Private Shared Function TimeAgo(dt As DateTime) As String
        Dim span As TimeSpan = DateTime.Now - dt
        If span.TotalSeconds < 60 Then Return "just now"
        If span.TotalMinutes < 60 Then
            Dim m As Integer = CInt(Math.Floor(span.TotalMinutes))
            Return m & If(m = 1, " min ago", " mins ago")
        End If
        If span.TotalHours < 24 Then
            Dim h As Integer = CInt(Math.Floor(span.TotalHours))
            Return h & If(h = 1, " hr ago", " hrs ago")
        End If
        Dim d As Integer = CInt(Math.Floor(span.TotalDays))
        If d < 30 Then Return d & If(d = 1, " day ago", " days ago")
        Return dt.ToString("MMM d, yyyy")
    End Function



    Private Shared Function DueBadge(po As DuePO) As (text As String, tone As Tone)
        If Not po.HasExpected Then Return ("No date", Tone.Neutral)
        Dim days As Integer = CInt(Math.Floor((po.ExpectedDate.Date - DateTime.Today).TotalDays))
        If days < 0 Then Return ("Overdue", Tone.Danger)
        If days <= 2 Then Return ("Due soon", Tone.Warning)
        Return ("Ordered", Tone.Info)
    End Function

    ' =========================================================================
    '  NAVIGATION
    ' =========================================================================
    Private Shared Sub Navigate(host As Control, target As String)
        Try
            Dim frm = TryCast(host.FindForm(), PROCUREMENT_STAFF)
            If frm Is Nothing Then Return
            Select Case target
                Case "po" : ScreenHost.Press(frm.purchaseOrders)
                Case "delivery" : ScreenHost.Press(frm.deliveryTracking)
            End Select
        Catch ex As Exception
            AppModal.Show("Could not open that section:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Navigation Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Sub OpenReview(requestId As Integer)
        Try
            Dim host As Control = If(containerRef, CType(Nothing, Control))
            If host Is Nothing Then Return
            Dim frm = TryCast(host.FindForm(), PROCUREMENT_STAFF)
            If frm Is Nothing Then Return
            frm.OpenPOWithRequest(requestId)
        Catch ex As Exception
            AppModal.Show("Could not open Purchase Orders:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Navigation Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' =========================================================================
    '  HELPERS
    ' =========================================================================
    Private Shared Function SafeInt(o As Object) As Integer
        If o Is Nothing OrElse IsDBNull(o) Then Return 0
        Dim n As Integer
        If Integer.TryParse(o.ToString(), n) Then Return n
        Return 0
    End Function

    Private Sub ProcurementDashPanelBuilder_Load(sender As Object, e As EventArgs) Handles MyBase.Load

    End Sub
End Class