Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.IO
Imports System.Text
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  InventoryLowStockPanelBuilder  (fixed)
'
'  CHANGES IN THIS VERSION
'  -----------------------
'  A. REFRESH BUTTON added to BuildTopRegion — matches InventoryHomePanelBuilder
'     and InventoryItemListPanelBuilder exactly:
'       - Muted-green resting state RGB(220,235,232) / SubText label.
'       - MouseEnter → RGB(210,240,235) / MintDark label + Invalidate().
'       - MouseLeave → restores resting colours + Invalidate().
'       - Rounded pill via RoundRect GraphicsPath (no non-standard extension).
'       - Click calls LoadLowStock(containerRef) to reload from the DB.
'       - Positioned: [↻ Refresh]  [Copy order list] — right-aligned.
'       - positionRight lambda updated to lay out both buttons correctly.
'
'  B. MakeKpiCard ByRef parameter removed — it was declared ByRef but never
'     assigned inside the function; the caller immediately overwrote its own
'     variable from card.Tag anyway. The signature now simply omits the unused
'     ByRef argument. All three call sites updated accordingly.
'
'  C. OpenReceive() dead-code fixed — the function existed but was never
'     called from any UI element. A "Receive" link is now added alongside the
'     "Request" pill so inventory staff can jump straight to Stock Adjustment
'     for the flagged item without hunting through the nav.
'
'  ORIGINAL NOTES (unchanged)
'  --------------------------
'  PURPOSE  (deliberately NOT a second Stock Levels)
'  The three inventory screens each own ONE verb:
'     Stock Levels      = MONITOR  (health of everything, colour-coded)
'     Low Stock Alerts  = PLAN     (what to buy, how much, what it's worth)
'     Stock Adjustment  = RECORD   (write down what actually arrived)
'
'  GROUPING SEAM (forward-compatible with a future Supplier module)
'  Change ONE function — GroupKeyFor() — to return supplier name and the whole
'  screen regroups. Nothing else needs to change.
'
'  COST NOTE
'  `products` has no wholesale/cost column. Money figure is "estimated value at
'  selling price" — labelled honestly as VALUE, not COST.
' =============================================================================
Public Class InventoryLowStockPanelBuilder

    ' ── PALETTE (identical to the other inventory panels) ─────────────────────────
    Private Shared ReadOnly MintDark As Color = Theme.Dark
    Private Shared ReadOnly MintPrimary As Color = Theme.Primary
    Private Shared ReadOnly MintDeep As Color = Theme.Deep
    Private Shared ReadOnly MintBg As Color = Theme.PageBg
    Private Shared ReadOnly CardBg As Color = Theme.White
    Private Shared ReadOnly CardBorder As Color = Theme.BorderSoft
    Private Shared ReadOnly SubText As Color = Theme.SubText
    Private Shared ReadOnly FaintText As Color = Theme.FaintText
    Private Shared ReadOnly TileBg As Color = Theme.TileBg
    Private Shared ReadOnly RowDivider As Color = Theme.RowDivider
    Private Shared ReadOnly CriticalClr As Color = Theme.Warning
    Private Shared ReadOnly OutClr As Color = Theme.Danger
    Private Shared ReadOnly LowClr As Color = Theme.Caution

    Private Shared ReadOnly Peso As String = ChrW(8369)
    Private Const PaintCategory As String = "Paint"

    ' Tier keys (lowercase so they never case-collide with the Color constants).
    Private Const TierOut As String = "out"
    Private Const TierCritical As String = "critical"
    Private Const TierLow As String = "low"

    ' ── Table columns — product left, rest right-anchored ──────────────────────
    Private Const ColProductX As Integer = 20
    Private Const ColThumbW As Integer = 50

    Private Const RColActionW As Integer = 180   ' widened: holds "Request" + "Receive" side-by-side
    Private Const RColValueW As Integer = 110
    Private Const RColStatusW As Integer = 90
    Private Const RColQtyW As Integer = 104
    Private Const RColCatW As Integer = 112
    Private Const RColGap As Integer = 20

    Private Shared Function ColX(width As Integer) As (cat As Integer, qty As Integer, status As Integer, value As Integer, action As Integer)
        Dim actionX As Integer = width - RColActionW - 12
        Dim valueX As Integer = actionX - RColValueW - RColGap
        Dim statusX As Integer = valueX - RColStatusW - RColGap
        Dim qtyX As Integer = statusX - RColQtyW - RColGap
        Dim catX As Integer = qtyX - RColCatW - RColGap
        Return (catX, qtyX, statusX, valueX, actionX)
    End Function

    ' Small uppercase column caption.
    Private Shared Function ColCap(text As String) As Label
        Dim l As Label = TableStyle.HeaderLabel(text)
        l.AutoSize = True
        Return l
    End Function

    ' ── PRODUCT MODEL ─────────────────────────────────────────────────────────────
    Private Class AlertItem
        Public Id As Integer
        Public Sku As String
        Public Name As String
        Public CategoryName As String
        Public ColorHex As String
        Public ImagePath As String
        Public UnitPrice As Decimal
        Public StockQty As Integer
        Public ReorderLevel As Integer

        Public ReadOnly Property IsPaint As Boolean
            Get
                Return String.Equals(CategoryName, PaintCategory, StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ' Suggested order qty: enough to reach 2× reorder level, never less than 1.
        Public ReadOnly Property SuggestedQty As Integer
            Get
                Dim target As Integer = Math.Max(ReorderLevel * 2, ReorderLevel + 1)
                Dim need As Integer = target - StockQty
                If need < 1 Then need = 1
                Return need
            End Get
        End Property

        ' Units below the reorder level (0 if at/above it but still flagged Low).
        Public ReadOnly Property UnitsShort As Integer
            Get
                Dim s As Integer = ReorderLevel - StockQty
                If s < 0 Then Return 0
                Return s
            End Get
        End Property

        Public ReadOnly Property RestockValue As Decimal
            Get
                Return UnitPrice * SuggestedQty
            End Get
        End Property
    End Class

    ' ── STATE ─────────────────────────────────────────────────────────────────────
    Private Shared containerRef As Panel
    Private Shared items As New List(Of AlertItem)

    ' ── CONTROL REFERENCES ────────────────────────────────────────────────────────
    Private Shared rowsHost As Panel
    Private Shared lblSubtitle As Label
    Private Shared kpiItems As KpiCard
    Private Shared kpiShort As KpiCard
    Private Shared kpiValue As KpiCard

    ' Page margin left and right of the action row, KPI row and list.
    Private Shared ReadOnly PAGE_X As Integer = Theme.PagePad

    Private Shared ReadOnly thumbCache As New Dictionary(Of String, Image)

    ' =========================================================================
    '  GROUPING SEAM
    ' =========================================================================
    ' Returns the key items are grouped under. TODAY: category name.
    ' LATER (Supplier module): change this single line to return the supplier
    ' name and the whole screen regroups with no other edits.
    Private Shared Function GroupKeyFor(it As AlertItem) As String
        Return If(String.IsNullOrEmpty(it.CategoryName), "Uncategorized", it.CategoryName)
    End Function

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadLowStock(container As Panel)
        containerRef = container
        ImageCache.ClearAndDispose(thumbCache, containerRef)
        LoadData()

        container.SuspendLayout()
        container.Controls.Clear()
        container.BackColor = MintBg

        ' ---- Scrolling list of grouped sections ----
        Dim listHost As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = MintBg, .Padding = New Padding(PAGE_X, Theme.S2, PAGE_X, PAGE_X)
        }
        rowsHost = New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear, .AutoScroll = True, .Padding = New Padding(0)
        }
        AddHandler rowsHost.Resize, Sub() ReflowWidths()
        listHost.Controls.Add(rowsHost)

        Dim topRegion As Panel = BuildTopRegion()
        topRegion.Dock = DockStyle.Top

        container.Controls.Add(listHost)
        container.Controls.Add(topRegion)
        container.ResumeLayout()

        RenderGroups()
    End Sub

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Sub LoadData()
        items.Clear()
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                ' Only items that actually need attention: at or below reorder, or
                ' within 25% above it (the "Low" cushion).
                Using cmd As New MySqlCommand(
                    "SELECT p.product_id, p.sku, p.name, c.name AS cname, p.color_hex, p.image_path, " &
                    " p.unit_price, p.stock_qty, p.reorder_level " &
                    "FROM products p JOIN categories c ON p.category_id = c.category_id " &
                    "WHERE p.is_active = 1 AND p.stock_qty * 100 <= p.reorder_level * 125 " &
                    "ORDER BY c.name ASC, p.stock_qty ASC, p.name ASC", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            items.Add(New AlertItem With {
                                .Id = SafeInt(rdr("product_id")),
                                .Sku = rdr("sku").ToString(),
                                .Name = rdr("name").ToString(),
                                .CategoryName = rdr("cname").ToString(),
                                .ColorHex = If(IsDBNull(rdr("color_hex")), "", rdr("color_hex").ToString()),
                                .ImagePath = If(IsDBNull(rdr("image_path")), "", rdr("image_path").ToString()),
                                .UnitPrice = If(IsDBNull(rdr("unit_price")), 0D, Convert.ToDecimal(rdr("unit_price"))),
                                .StockQty = SafeInt(rdr("stock_qty")),
                                .ReorderLevel = SafeInt(rdr("reorder_level"))
                            })
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load low-stock items:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' =========================================================================
    '  HEALTH TIER
    ' =========================================================================
    Private Shared Function TierOf(it As AlertItem) As String
        If it.StockQty <= 0 Then Return TierOut
        If it.StockQty <= it.ReorderLevel Then Return TierCritical
        Return TierLow
    End Function

    Private Shared Function TierRank(tier As String) As Integer
        Select Case tier
            Case TierOut : Return 0
            Case TierCritical : Return 1
            Case Else : Return 2
        End Select
    End Function

    Private Shared Function TierColor(tier As String) As Color
        Select Case tier
            Case TierOut : Return OutClr
            Case TierCritical : Return CriticalClr
            Case Else : Return LowClr
        End Select
    End Function

    Private Shared Function StatusOf(it As AlertItem) As (text As String, fore As Color, back As Color)
        Select Case TierOf(it)
            Case TierOut
                Return ("Out", OutClr, Theme.DangerBg)
            Case TierCritical
                Return ("Critical", Theme.WarningText, Theme.WarningBg)
            Case Else
                Return ("Low", Theme.CautionText, Theme.CautionBg)
        End Select
    End Function

    ' =========================================================================
    '  TOP REGION  (summary + actions + KPIs)
    ' =========================================================================
    Private Shared Function BuildTopRegion() As Panel
        ' Action row (summary + Copy order list, My Requests, New Request),
        ' then three KPI cards. The page title is the shell's breadcrumb.
        Dim inset As Integer = Card.Inset
        Dim top0 As Integer = Theme.Dense(Theme.S5, Theme.S3)
        Dim actionH As Integer = Theme.ControlH + Theme.S3
        Dim kpiH As Integer = Theme.KpiH + inset * 2
        Dim region As New Panel With {.Height = top0 + actionH + kpiH, .BackColor = Theme.PageBg}

        lblSubtitle = New Label With {
            .Text = SubtitleText(), .Font = Theme.FontBody, .ForeColor = Theme.N600,
            .AutoSize = True, .BackColor = Theme.Clear, .UseMnemonic = False}

        ' ---- New purchase request ----
        ' Requesting used to be possible only one product at a time, from the
        ' pill on each alert row. This opens the real request form, where the
        ' whole basket goes to the approver as a single request.
        Dim btnNewRequest = AppButton.Create("New Stock Request", ButtonVariant.Primary, Icons.Add,
            Sub()
                If PurchaseRequestModal.ShowStockRequest() AndAlso containerRef IsNot Nothing Then
                    LoadLowStock(containerRef)
                End If
            End Sub)

        ' ---- My requests ----
        ' Where the requester follows what happened to what they sent, and
        ' edits or removes a request while it is still waiting for approval.
        Dim btnMine = AppButton.Create("My Requests", ButtonVariant.Secondary, Icons.List,
            Sub()
                If MyRequestsModal.Show() AndAlso containerRef IsNot Nothing Then
                    LoadLowStock(containerRef)
                End If
            End Sub)

        ' ---- Copy order summary ----
        Dim btnCopy = AppButton.Create("Copy order list", ButtonVariant.Secondary, Icons.Copy, Sub() CopyOrderSummary())
        Tips.Set(btnCopy, "Copy a plain-text order list to paste into a message to the supplier")
        region.Controls.AddRange({lblSubtitle, btnNewRequest, btnMine, btnCopy})

        ' ---- KPI row: items to restock / units short / estimated value ----
        Dim kpiRow As New TableLayoutPanel With {
            .Left = PAGE_X - inset, .Top = top0 + actionH, .Height = kpiH, .ColumnCount = 3, .RowCount = 1,
            .BackColor = Theme.PageBg, .Margin = New Padding(0), .Padding = New Padding(0)}
        For i = 0 To 2
            kpiRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 33.33F))
        Next
        kpiRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        kpiItems = New KpiCard With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Caption = "Items to restock",
            .Glyph = Icons.Box, .ChipTone = Tone.Warning, .Footnote = "Near or below restock level"}
        kpiShort = New KpiCard With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Caption = "Units short",
            .Glyph = Icons.TrendDown, .ChipTone = Tone.Danger, .Footnote = "Below restock level"}
        kpiValue = New KpiCard With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Caption = "Estimated value",
            .Glyph = Icons.Calculator, .ChipTone = Tone.Brand, .Footnote = "Suggested order " & ChrW(215) & " price",
            .Formatter = Function(v) Fmt.Peso(v)}
        kpiRow.Controls.Add(kpiItems, 0, 0)
        kpiRow.Controls.Add(kpiShort, 1, 0)
        kpiRow.Controls.Add(kpiValue, 2, 0)
        region.Controls.Add(kpiRow)

        ' Layout right-to-left: [Copy order list]  [My Requests]  [+ New Request]
        Dim layoutTop As Action =
            Sub()
                Dim w As Integer = region.Width - PAGE_X * 2
                btnNewRequest.Location = New Point(PAGE_X + w - btnNewRequest.Width, top0)
                btnMine.Location = New Point(btnNewRequest.Left - Theme.S2 - btnMine.Width, top0)
                btnCopy.Location = New Point(btnMine.Left - Theme.S2 - btnCopy.Width, top0)
                lblSubtitle.Location = New Point(PAGE_X, top0 + (Theme.ControlH - lblSubtitle.Height) \ 2)
                kpiRow.Width = w + inset * 2
            End Sub
        AddHandler region.Resize, Sub() layoutTop()
        layoutTop()
        Return region
    End Function

    Private Shared Function SubtitleText() As String
        If items.Count = 0 Then Return "Everything is stocked   ·   Purchase plan"
        Return items.Count.ToString() & If(items.Count = 1, " item needs", " items need") &
               " restocking   ·   Purchase plan"
    End Function

    Private Shared Sub RefreshKpis()
        Dim count As Integer = items.Count
        Dim short_ As Integer = 0
        Dim value As Decimal = 0D
        For Each it In items
            short_ += it.UnitsShort
            value += it.RestockValue
        Next
        If kpiItems IsNot Nothing Then kpiItems.Value = count
        If kpiShort IsNot Nothing Then kpiShort.Value = short_
        If kpiValue IsNot Nothing Then kpiValue.Value = value
        If lblSubtitle IsNot Nothing Then lblSubtitle.Text = SubtitleText()
    End Sub

    ' =========================================================================
    '  GROUPED LIST
    ' =========================================================================

    ' The single column-header strip above the table.
    Private Shared Function BuildTableHeader() As Panel
        Dim strip As New Panel With {.Height = 34, .BackColor = Theme.Clear}

        Dim hProduct As Label = ColCap("PRODUCT")
        hProduct.Location = New Point(ColProductX + ColThumbW, 10)
        strip.Controls.Add(hProduct)

        Dim PlaceRightCols As Action =
            Sub()
                Dim toRemove As New List(Of Control)
                For Each ctl As Control In strip.Controls
                    If ctl IsNot hProduct Then toRemove.Add(ctl)
                Next
                For Each ctl As Control In toRemove
                    strip.Controls.Remove(ctl)
                    ctl.Dispose()
                Next

                Dim c = ColX(strip.Width)
                Dim hCat As Label = ColCap("CATEGORY")
                Dim hQty As Label = ColCap("QTY / RESTOCK")
                Dim hStatus As Label = ColCap("STATUS")
                Dim hValue As Label = ColCap("LINE VALUE")
                Dim hAction As Label = ColCap("ACTIONS")   ' was "REQUEST" — now holds both Request + Receive

                hCat.Location = New Point(c.cat, 10)
                hQty.Location = New Point(c.qty, 10)
                hStatus.Location = New Point(c.status, 10)
                hValue.Location = New Point(c.value, 10)
                hAction.Location = New Point(c.action, 10)
                strip.Controls.AddRange({hCat, hQty, hStatus, hValue, hAction})
            End Sub

        AddHandler strip.Resize, Sub() PlaceRightCols()
        Return strip
    End Function

    Private Shared Sub RenderGroups()
        If rowsHost Is Nothing Then Return
        rowsHost.SuspendLayout()
        rowsHost.Controls.Clear()

        RefreshKpis()

        If items.Count = 0 Then
            Dim ok As Panel = BuildEmptyState()
            ok.Location = New Point(0, 4)
            ok.Width = rowsHost.ClientSize.Width - 4
            ok.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
            rowsHost.Controls.Add(ok)
            rowsHost.ResumeLayout()
            Return
        End If

        ' Flat sort: most urgent first, then category, then lowest stock.
        Dim sorted As New List(Of AlertItem)(items)
        sorted.Sort(
            Function(a, b)
                Dim ra As Integer = TierRank(TierOf(a))
                Dim rb As Integer = TierRank(TierOf(b))
                If ra <> rb Then Return ra.CompareTo(rb)
                Dim cc As Integer = String.Compare(GroupKeyFor(a), GroupKeyFor(b), StringComparison.OrdinalIgnoreCase)
                If cc <> 0 Then Return cc
                Return a.StockQty.CompareTo(b.StockQty)
            End Function)

        Dim width As Integer = rowsHost.ClientSize.Width - 4

        ' 78px: at 64 the 42px thumbnail plus the two-line name/SKU stack left
        ' almost no breathing room top or bottom and the row read as cramped.
        ' A short screen uses 60px with a smaller thumbnail instead, so more
        ' than five items fit.
        Dim rowH As Integer = Theme.Dense(78, 60)

        ' The column header now sits INSIDE the card, above a rule, like every
        ' other table in the app (it used to float on the page background).
        Dim headerStrip As Panel = BuildTableHeader()
        Const HEADER_TOP As Integer = 6
        Dim rowsTop As Integer = HEADER_TOP + headerStrip.Height + 2
        Dim card As New BufferedPanel With {
            .Height = rowsTop + items.Count * rowH + 6, .BackColor = CardBg
        }
        AddHandler card.Paint, Sub(s, e) PaintCard(CType(s, Panel), e)
        card.Location = New Point(0, 4)
        card.Width = width
        card.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top

        headerStrip.Location = New Point(0, HEADER_TOP)
        headerStrip.Width = card.Width
        headerStrip.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
        AddHandler headerStrip.Paint,
            Sub(s, e)
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 20, headerStrip.Height - 1, headerStrip.Width - 20, headerStrip.Height - 1)
                End Using
            End Sub
        card.Controls.Add(headerStrip)

        Dim y As Integer = rowsTop
        For Each it In sorted
            Dim row As Panel = BuildItemRow(it, rowH)
            row.Location = New Point(0, y)
            row.Width = card.Width
            row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
            card.Controls.Add(row)
            y += rowH
        Next
        rowsHost.Controls.Add(card)

        rowsHost.ResumeLayout()
    End Sub

    Private Shared Sub ReflowWidths()
        If rowsHost Is Nothing Then Return
        Dim width As Integer = rowsHost.ClientSize.Width - 4
        For Each c As Control In rowsHost.Controls
            c.Width = width
        Next
    End Sub

    Private Shared Function BuildEmptyState() As Panel
        Dim card As New BufferedPanel With {.Height = Theme.Dense(240, 200), .BackColor = CardBg, .Padding = New Padding(Theme.RadiusLg)}
        AddHandler card.Paint, Sub(s, e) PaintCard(CType(s, Panel), e)
        Dim empty = EmptyState.Create("All stocked up",
            "No products are at or below their restock level. Nothing to order right now.", Icons.Completed)
        empty.Dock = DockStyle.Fill
        card.Controls.Add(empty)
        Return card
    End Function

    Private Shared Function BuildItemRow(it As AlertItem, height As Integer) As Panel
        Dim row As New Panel With {.Height = height, .BackColor = Theme.Clear}
        AddHandler row.Paint,
            Sub(s, e)
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 20, row.Height - 1, row.Width - 20, row.Height - 1)
                End Using
            End Sub
        AddHandler row.MouseEnter, Sub() Motion.FadeBack(row, Theme.N50)
        AddHandler row.MouseLeave, Sub() Motion.FadeBack(row, Theme.Clear)

        ' PRODUCT thumbnail + name + SKU
        Dim ThumbSize As Integer = If(height < 70, 40, 50)
        Dim thumb As Panel = BuildThumb(it, ThumbSize)
        thumb.Location = New Point(ColProductX, (height - ThumbSize) \ 2)
        row.Controls.Add(thumb)
        Dim textX As Integer = ColProductX + ThumbSize + 14
        Dim lblName As New Label With {
            .Text = it.Name, .Font = Theme.Bold(11),
            .ForeColor = MintDark, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblSku As New Label With {
            .Text = it.Sku, .Font = Theme.Regular(9),
            .ForeColor = SubText, .AutoSize = True, .BackColor = Theme.Clear
        }
        ' Positioned in SnapCols so the pair centres as one block in the row.
        row.Controls.AddRange({lblName, lblSku})

        ' CATEGORY
        Dim lblCat As New Label With {
            .Text = GroupKeyFor(it), .Font = Theme.Regular(10),
            .ForeColor = SubText, .AutoSize = True, .BackColor = Theme.Clear
        }
        row.Controls.Add(lblCat)

        ' QTY / REORDER
        Dim lblQty As New Label With {
            .Text = it.StockQty.ToString(), .Font = Theme.Bold(13),
            .ForeColor = MintDark, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblReorder As New Label With {
            .Text = "restock " & it.ReorderLevel, .Font = Theme.Regular(8.5F),
            .ForeColor = FaintText, .AutoSize = True, .BackColor = Theme.Clear
        }
        row.Controls.AddRange({lblQty, lblReorder})

        ' STATUS badge
        Dim st = StatusOf(it)
        Dim badge As New StatusBadge With {.Text = st.text}
        row.Controls.Add(badge)

        ' LINE VALUE + suggested order qty
        Dim lblVal As New Label With {
            .Text = Peso & it.RestockValue.ToString("N2"), .Font = Theme.Bold(11),
            .ForeColor = MintPrimary, .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblOrder As New Label With {
            .Text = "order +" & it.SuggestedQty, .Font = Theme.Regular(8.5F),
            .ForeColor = FaintText, .AutoSize = True, .BackColor = Theme.Clear
        }
        row.Controls.AddRange({lblVal, lblOrder})

        ' ── FIX C: ACTIONS — "Request" pill + "Receive" link ─────────────────
        ' Previously only the Request pill existed, and OpenReceive() was dead code
        ' (defined but never called from any UI element). Now both actions appear
        ' side-by-side in the ACTIONS column so staff can either raise a purchase
        ' request OR jump directly to Stock Adjustment to log a receipt.

        ' Request pill
        Dim btnRequest As New Label With {
            .Font = Theme.Bold(9),
            .AutoSize = False,
            .Size = New Size(80, 26),
            .TextAlign = ContentAlignment.MiddleCenter,
            .Cursor = Cursors.Hand
        }
        If HasPendingRequest(it.Id) Then
            btnRequest.Text = "Requested " & ChrW(10003)
            btnRequest.ForeColor = FaintText
            btnRequest.BackColor = Theme.N100
            btnRequest.Cursor = Cursors.Default
        Else
            btnRequest.Text = "Request"
            btnRequest.ForeColor = CriticalClr
            btnRequest.BackColor = Theme.DangerBg
            Dim capItem As AlertItem = it
            Dim capBtn As Label = btnRequest
            AddHandler capBtn.Click,
                Sub()
                    If CStr(If(capBtn.Tag, "")) = "done" Then Return
                    RaiseRequest(capItem, capBtn)
                End Sub
            AddHandler capBtn.MouseEnter,
                Sub()
                    If CStr(If(capBtn.Tag, "")) = "done" Then Return
                    capBtn.BackColor = Theme.DangerBorder
                End Sub
            AddHandler capBtn.MouseLeave,
                Sub()
                    If CStr(If(capBtn.Tag, "")) = "done" Then Return
                    capBtn.BackColor = Theme.DangerBg
                End Sub
        End If
        RoundLabel(btnRequest, Theme.RadiusMd)
        row.Controls.Add(btnRequest)

        ' Receive link — navigates to Stock Adjustment pre-loaded for this product.
        ' This makes OpenReceive() reachable from the UI for the first time.
        Dim capId As Integer = it.Id
        ' Only clickable when units are actually awaiting receipt for this
        ' product; otherwise it stays visible but greyed out, so staff can see
        ' the action exists without being sent to an empty Stock Adjustment.
        Dim pendingIn As Integer = PendingReceiptQty(it.Id)
        Dim btnReceive As Label
        If pendingIn > 0 Then
            btnReceive = MakeLink("Receive", MintPrimary)
            AddHandler btnReceive.Click, Sub() OpenReceive(capId)
        Else
            btnReceive = New Label With {
                .Text = "Receive",
                .Font = Theme.Bold(9.5F),
                .ForeColor = FaintText,
                .AutoSize = True,
                .Cursor = Cursors.Default,
                .BackColor = Theme.Clear
            }
        End If
        row.Controls.Add(btnReceive)
        ' ─────────────────────────────────────────────────────────────────────

        ' Column layout — fires on first paint and every resize.
        Dim SnapCols As Action =
            Sub()
                Dim c = ColX(row.Width)
                TextFit.Clamp(lblName, c.cat - textX - 16)

                ' Vertically centre the name/SKU pair as one block.
                Dim nameBlockH As Integer = lblName.Height + 2 + lblSku.Height
                Dim nameTop As Integer = (row.Height - nameBlockH) \ 2
                lblName.Location = New Point(textX, nameTop)
                lblSku.Location = New Point(textX, nameTop + lblName.Height + 2)

                ' Vertically centre two-line qty stack as a unit.
                Dim qtyBlockH As Integer = lblQty.Height + 2 + lblReorder.Height
                Dim qtyTop As Integer = (row.Height - qtyBlockH) \ 2
                lblCat.Location = New Point(c.cat, (row.Height - lblCat.Height) \ 2)
                lblQty.Location = New Point(c.qty, qtyTop)
                lblReorder.Location = New Point(c.qty, qtyTop + lblQty.Height + 2)

                badge.Location = New Point(c.status, (row.Height - badge.Height) \ 2)

                ' Vertically centre two-line value stack as a unit.
                Dim valBlockH As Integer = lblVal.Height + 2 + lblOrder.Height
                Dim valTop As Integer = (row.Height - valBlockH) \ 2
                lblVal.Location = New Point(c.value, valTop)
                lblOrder.Location = New Point(c.value, valTop + lblVal.Height + 2)

                ' Request pill left, Receive link to its right — both vertically centred.
                btnRequest.Location = New Point(c.action, (row.Height - btnRequest.Height) \ 2)
                btnReceive.Location = New Point(btnRequest.Right + 10, (row.Height - btnReceive.Height) \ 2)
            End Sub

        SnapCols()
        AddHandler row.Resize, Sub() SnapCols()

        Return row
    End Function

    ' =========================================================================
    '  ACTIONS
    ' =========================================================================

    ' FIX C: Now called from the "Receive" link in BuildItemRow.
    ' Previously this was dead code — no UI element invoked it.
    Private Shared Sub OpenReceive(productId As Integer)
        Try
            Dim host As Control = If(containerRef, CType(Nothing, Control))
            If host Is Nothing Then Return
            Dim frm = TryCast(host.FindForm(), INVENTORY_STAFF)
            If frm Is Nothing Then Return
            frm.OpenStockAdjustmentFor(productId)
        Catch ex As Exception
            AppModal.Show("Could not open Stock Adjustment:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Navigation Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' =========================================================================
    '  PURCHASE REQUEST HELPERS
    ' =========================================================================

    ' Units for this product sitting on an ordered PO that have not been
    ' shelved yet. Mirrors the pending calculation in InventoryPutAwayPanelBuilder
    ' so "Receive" is only offered when there is genuinely something to receive.
    Private Shared Function PendingReceiptQty(productId As Integer) As Integer
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(COALESCE(sm_agg.recv, 0) - poi.shelved_qty), 0) " &
                    "FROM purchase_orders po " &
                    "JOIN po_items poi ON poi.po_id = po.po_id " &
                    "LEFT JOIN ( " &
                    "    SELECT reference_id AS po_id, product_id, SUM(qty_change) AS recv " &
                    "    FROM stock_movements " &
                    "    WHERE reference_type = 'receive' AND movement_type = 'Purchase' " &
                    "    GROUP BY reference_id, product_id " &
                    ") sm_agg ON sm_agg.po_id = po.po_id AND sm_agg.product_id = poi.product_id " &
                    "WHERE po.status IN ('Ordered','Partially Received','Received') " &
                    "  AND poi.product_id = @pid", conn)
                    cmd.Parameters.AddWithValue("@pid", productId)
                    Return Math.Max(0, Convert.ToInt32(cmd.ExecuteScalar()))
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.WarnUser("InventoryLowStockPanelBuilder.PendingReceiptQty", swallowed)
            Return 0
        End Try
    End Function

    ' Returns True if an open request already covers this product:
    '   * a Stock Request still waiting for Procurement (Pending),
    '   * a PR waiting for the admin, approved, or being quoted, or
    '   * a Stock Request Procurement converted into a PR that is still open
    '     and still carries this product.
    ' A line the admin REMOVED from a PR does not count: the product can be
    ' requested again.
    '
    ' Checked through purchase_request_items, not purchase_requests.product_id.
    ' A request is a basket (migrations.sql section 14), and the legacy column
    ' mirrors only the basket's FIRST line -- so a product sitting second on a
    ' pending request would look unrequested here, and the row would invite a
    ' duplicate request for something already awaiting approval.
    Private Shared Function HasPendingRequest(productId As Integer) As Boolean
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Dim converted As String = ""
                If StockRequests.HasRequestType(conn) AndAlso StockRequests.HasLinkTable(conn) Then
                    converted =
                        " OR (pr.request_type = 'Stock Request' AND pr.status = 'Converted' AND EXISTS (" &
                        "     SELECT 1 FROM pr_source_requests l JOIN purchase_requests o ON o.request_id = l.pr_id " &
                        "     WHERE l.stock_request_id = pr.request_id AND o.status IN ('Pending','Approved','Quoted') " &
                        "       AND EXISTS (SELECT 1 FROM purchase_request_items oi WHERE oi.request_id = o.request_id " &
                        "                   AND oi.product_id = pri.product_id" & PrLines.NotRemoved(conn, "oi") & ")))"
                End If
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM purchase_request_items pri " &
                    "JOIN purchase_requests pr ON pr.request_id = pri.request_id " &
                    "WHERE pri.product_id = @pid AND ((pr.status IN ('Pending','Approved','Quoted')" &
                    PrLines.NotRemoved(conn) & ")" & converted & ")", conn)
                    cmd.Parameters.AddWithValue("@pid", productId)
                    Return Convert.ToInt32(cmd.ExecuteScalar()) > 0
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.WarnUser("InventoryLowStockPanelBuilder.HasPendingRequest", swallowed)
            Return False
        End Try
    End Function

    ' Opens the purchase request form with this product already on it.
    '
    ' This used to be a quantity prompt that wrote one purchase_requests row
    ' and nothing else, so a restock covering five products meant five
    ' unrelated requests and five separate approvals. The pill now seeds the
    ' real form: the flagged product and its suggested quantity are already
    ' filled in, and more products can be searched for and added before the
    ' basket is sent as a single request.
    Private Shared Sub RaiseRequest(it As AlertItem, btnRequest As Label)
        If Not PurchaseRequestModal.ShowStockRequest(it.Id, it.SuggestedQty) Then Return

        ' Update the pill in place — tag it so click handlers bail early.
        btnRequest.Text = "Requested " & ChrW(10003)
        btnRequest.ForeColor = FaintText
        btnRequest.BackColor = Theme.N100
        btnRequest.Cursor = Cursors.Default
        btnRequest.Tag = "done"
    End Sub

    ' Builds a plain-text purchase list and copies it to the clipboard.
    Private Shared Sub CopyOrderSummary()
        If items.Count = 0 Then
            Toast.Info(containerRef, "There's nothing to restock right now.")
            Return
        End If

        Dim groups As New Dictionary(Of String, List(Of AlertItem))
        For Each it In items
            Dim key As String = GroupKeyFor(it)
            If Not groups.ContainsKey(key) Then groups(key) = New List(Of AlertItem)
            groups(key).Add(it)
        Next
        Dim orderedKeys As New List(Of String)(groups.Keys)
        orderedKeys.Sort(Function(a, b) String.Compare(a, b, StringComparison.OrdinalIgnoreCase))

        Dim sb As New StringBuilder()
        sb.AppendLine("PURCHASE PLAN — " & DateTime.Now.ToString("MMM d, yyyy"))
        sb.AppendLine("====================================")
        sb.AppendLine()

        Dim grandUnits As Integer = 0
        Dim grandValue As Decimal = 0D
        For Each key In orderedKeys
            sb.AppendLine(key & ":")
            For Each it In groups(key)
                sb.AppendLine("  - " & it.Name & " (" & it.Sku & ")  x" & it.SuggestedQty &
                              "   " & Peso & it.RestockValue.ToString("N2"))
                grandUnits += it.SuggestedQty
                grandValue += it.RestockValue
            Next
            sb.AppendLine()
        Next
        sb.AppendLine("------------------------------------")
        sb.AppendLine("Total units to order: " & grandUnits)
        sb.AppendLine("Estimated value: " & Peso & grandValue.ToString("N2"))
        sb.AppendLine("(Value at selling price — not supplier cost.)")

        Try
            Clipboard.SetText(sb.ToString())
            Toast.Success(containerRef, "Order list copied. Paste it into a message to your supplier.")
        Catch ex As Exception
            AppModal.Show("Could not access the clipboard:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Copy Failed", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        End Try
    End Sub

    ' =========================================================================
    '  SHARED PAINT / CONTROL HELPERS
    ' =========================================================================
    Private Shared Sub PaintCard(panel As Panel, e As PaintEventArgs)
        PanelRenderer.Draw(panel, e, True)
    End Sub

    Private Shared Function MakeLink(text As String, clr As Color) As Label
        Dim lbl As New Label With {
            .Text = text, .Font = Theme.Bold(9.5F),
            .ForeColor = clr, .AutoSize = True, .Cursor = Cursors.Hand, .BackColor = Theme.Clear
        }
        AddHandler lbl.MouseEnter, Sub() lbl.Font = Theme.GetFont("Segoe UI", 9.5F, FontStyle.Bold Or FontStyle.Underline)
        AddHandler lbl.MouseLeave, Sub() lbl.Font = Theme.Bold(9.5F)
        Return lbl
    End Function

    ' Rounded thumbnail: paint = colour chip, other = cached photo, fallback = initial tile.
    Private Shared Function BuildThumb(it As AlertItem, size As Integer) As Panel
        Dim box As New Panel With {.Size = New Size(size, size), .BackColor = Theme.Clear}
        Dim img As Image = If(it.IsPaint, Nothing, GetThumb(it.ImagePath, size - 2))
        Dim chip As Color = HexToColor(it.ColorHex, MintPrimary)
        Dim initial As String = If(String.IsNullOrEmpty(it.Name), "?", it.Name.Substring(0, 1).ToUpperInvariant())
        Dim capSize As Integer = size

        AddHandler box.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim r As New Rectangle(0, 0, capSize - 1, capSize - 1)
                ' Paint: a round swatch, the same as the cashier screens.
                If it.IsPaint Then
                    Surface.PaintSwatch(g, New Rectangle(0, 0, capSize, capSize), chip)
                    Return
                End If
                Using path = RoundRect(r, Theme.RadiusMd)
                    If img IsNot Nothing Then
                        Dim oldClip = g.Clip
                        g.SetClip(path, CombineMode.Replace)
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic
                        g.DrawImage(img, r)
                        g.Clip = oldClip
                    Else
                        Using br As New SolidBrush(TileBg) : g.FillPath(br, path) : End Using
                        Dim f As Font = Theme.Bold(capSize \ 3)
                            Using br As New SolidBrush(MintPrimary)
                                Dim sz = g.MeasureString(initial, f)
                                g.DrawString(initial, f, br, (capSize - sz.Width) / 2, (capSize - sz.Height) / 2)
                            End Using
                    End If
                    Using pen As New Pen(Theme.N200, 1) : g.DrawPath(pen, path) : End Using
                End Using
            End Sub
        Return box
    End Function

    ' =========================================================================
    '  MEDIA / THUMBNAIL
    ' =========================================================================
    Private Shared Function GetThumb(path As String, maxSize As Integer) As Image
        If String.IsNullOrEmpty(path) Then Return Nothing
        ' image_path may be relative (current) or an absolute path baked to
        ' another machine (older rows); resolve both to something openable.
        path = ImageCache.ToFullPath(path)
        Dim key = path & "|" & maxSize
        If thumbCache.ContainsKey(key) Then Return thumbCache(key)
        Try
            If Not File.Exists(path) Then Return Nothing
            Dim bytes = File.ReadAllBytes(path)
            Using ms As New MemoryStream(bytes)
                Using src As Image = Image.FromStream(ms)
                    Dim scale = Math.Min(maxSize / CSng(src.Width), maxSize / CSng(src.Height))
                    Dim w = Math.Max(1, CInt(src.Width * scale))
                    Dim h = Math.Max(1, CInt(src.Height * scale))
                    Dim bmp As New Bitmap(w, h)
                    Using g = Graphics.FromImage(bmp)
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic
                        g.DrawImage(src, 0, 0, w, h)
                    End Using
                    thumbCache(key) = bmp
                    Return bmp
                End Using
            End Using
        Catch
            Return Nothing
        End Try
    End Function

    ' =========================================================================
    '  SMALL HELPERS
    ' =========================================================================
    Private Shared Function SafeInt(o As Object) As Integer
        If o Is Nothing OrElse IsDBNull(o) Then Return 0
        Dim n As Integer
        If Integer.TryParse(o.ToString(), n) Then Return n
        Return 0
    End Function

    Private Shared Function HexToColor(hex As String, fallback As Color) As Color
        Try
            If Not String.IsNullOrEmpty(hex) AndAlso hex.StartsWith("#") AndAlso hex.Length = 7 Then
                Return ColorTranslator.FromHtml(hex)
            End If
        Catch
        End Try
        Return fallback
    End Function

    Private Shared Function RoundRect(rect As Rectangle, radius As Integer) As GraphicsPath
        Dim r As Integer = radius
        Dim path As New GraphicsPath()
        If r <= 0 Then
            path.AddRectangle(rect)
            path.CloseFigure()
            Return path
        End If
        path.AddArc(rect.X, rect.Y, r, r, 180, 90)
        path.AddArc(rect.Right - r, rect.Y, r, r, 270, 90)
        path.AddArc(rect.Right - r, rect.Bottom - r, r, r, 0, 90)
        path.AddArc(rect.X, rect.Bottom - r, r, r, 90, 90)
        path.CloseFigure()
        Return path
    End Function

    Private Shared Sub RoundControl(ctrl As Control, radius As Integer)
        Dim path As New GraphicsPath()
        Dim r As Integer = radius
        path.AddArc(0, 0, r, r, 180, 90)
        path.AddArc(ctrl.Width - r, 0, r, r, 270, 90)
        path.AddArc(ctrl.Width - r, ctrl.Height - r, r, r, 0, 90)
        path.AddArc(0, ctrl.Height - r, r, r, 90, 90)
        path.CloseFigure()
        ctrl.Region = New Region(path)
    End Sub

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

    Private Sub InventoryLowStockPanelBuilder_Load(sender As Object, e As EventArgs) Handles MyBase.Load

    End Sub
End Class