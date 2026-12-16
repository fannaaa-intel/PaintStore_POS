Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.IO
Imports System.Windows.Forms
Imports System.Linq
Imports MySql.Data.MySqlClient

' =============================================================================
'  InventoryStockLevelPanelBuilder
'  Stock Levels screen for Inventory Staff.
'
'  PURPOSE
'  -------
'  A READ-ONLY stock-health monitor. It does NOT add / edit / delete product
'  details (that lives in Item List) and it does NOT change quantities (that
'  lives in Stock Adjustment). Its only job is to surface inventory condition
'  at a glance:
'     1. Summary band  — total units and total inventory value.
'     2. Main table    — thumbnail + name/SKU, category, qty (coloured by tier)
'                        over its restock level, stock level as a NUMBER (units
'                        above / below restock), status badge, line value.
'                        Sorted most urgent first (Out -> Critical -> Low ->
'                        Healthy, then lowest qty).
'     3. Filters       — category chips, health-tier KPI-card filters, search.
'
'  The old "Health Distribution" share bar and the per-row visual bar were
'  removed at the owner's request: the numbers say it plainly.
'
'  DESIGN
'  ------
'  Reuses the exact mint design language, palette, rounded BufferedPanel cards,
'  PanelRenderer.Draw, fonts, spacing and media-chip/thumbnail logic from
'  InventoryItemListPanelBuilder. Honors is_active = 1 so deleted products stay
'  hidden, consistent with the rest of the app.
'
'  4-TIER HEALTH MODEL
'  -------------------
'     Out      : stock_qty <= 0
'     Critical : stock_qty <= reorder_level   (and > 0)
'     Low      : stock_qty > reorder_level but <= reorder_level * 1.25
'     Normal   : above that (shown as "Normal"; was "Healthy")
'
'  Each row carries an "Adjust" link that opens Stock Adjustment with that
'  product already selected, via INVENTORY_STAFF.OpenStockAdjustmentFor. The
'  "restock 10" line under the quantity is a link too: it changes the item's
'  low stock alert level in place (RestockLevel.Change).
'
'  PROCUREMENT MODE (forProcurement:=True)
'  ---------------------------------------
'  Procurement sees the very same table so both roles read stock the same way.
'  The one difference is the last column: Procurement cannot adjust stock, so
'  "Adjust" becomes ON ORDER — units still owed on Ordered / Partially Received
'  purchase orders, which is what a buyer needs next to a Low or Out badge.
' =============================================================================
Public Class InventoryStockLevelPanelBuilder

    ' ── PALETTE (identical to Item List) ─────────────────────────────────────────
    Private Shared ReadOnly MintDark As Color = Theme.Dark
    Private Shared ReadOnly MintPrimary As Color = Theme.Primary
    Private Shared ReadOnly MintDeep As Color = Theme.Deep
    Private Shared ReadOnly MintBg As Color = Theme.PageBg
    Private Shared ReadOnly CardBg As Color = Theme.White
    ' Tint for the table's column-header band — a touch off white so the header
    ' reads as part of the card rather than as a separate strip above it.
    Private Shared ReadOnly HeaderBandBg As Color = Theme.N100
    ' Must match the radius PanelRenderer.Draw uses for the card border, so the
    ' header band's top corners sit exactly on that curve.
    Private Const CARD_RADIUS As Integer = Theme.RadiusLg

    ' Padding on the card that keeps its children clear of the border stroke.
    Private Const CARD_INNER_INSET As Integer = 2

    ' Rules inside the table. Lighter than the frame so rows do not compete with
    ' the card edge, but the same hue family and clearly visible.
    Private Shared ReadOnly TableRule As Color = Theme.N200

    ' Side inset shared by every horizontal rule in the table — the header
    ' underline, each row divider, the blank filler rules and the footer rule.
    ' They must all use this or the lines visibly disagree at the card edges.
    Private Const RULE_INSET As Integer = 16
    Private Shared ReadOnly CardBorder As Color = Theme.BorderSoft
    Private Shared ReadOnly SubText As Color = Theme.SubText
    Private Shared ReadOnly FaintText As Color = Theme.FaintText
    Private Shared ReadOnly TileBg As Color = Theme.TileBg
    Private Shared ReadOnly MintGreen As Color = Theme.Success
    Private Shared ReadOnly AccentYellow As Color = Theme.Caution
    Private Shared ReadOnly AccentRed As Color = Theme.Danger
    Private Shared ReadOnly RowDivider As Color = Theme.RowDivider

    ' Tier-specific accents used by the qty / stock-level numbers, badges and KPI values.
    Private Shared ReadOnly HealthyClr As Color = Theme.Success
    Private Shared ReadOnly LowClr As Color = Theme.Caution
    Private Shared ReadOnly CriticalClr As Color = Theme.Warning
    Private Shared ReadOnly OutClr As Color = Theme.Danger

    Private Shared ReadOnly Peso As String = ChrW(8369)
    Private Const PaintCategory As String = "Paint"

    ' Page margin left and right of the summary strip, KPI row, tabs and table.
    Private Shared ReadOnly PAGE_X As Integer = Theme.PagePad

    ' Tier keys (kept lowercase so they never collide with the Color constants).
    Private Const TierHealthy As String = "healthy"
    Private Const TierLow As String = "low"
    Private Const TierCritical As String = "critical"
    Private Const TierOut As String = "out"

    ' ── PRODUCT MODEL ────────────────────────────────────────────────────────────
    Private Class StockItem
        Public Id As Integer
        Public Sku As String
        Public Name As String
        Public CategoryId As Integer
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

        Public ReadOnly Property LineValue As Decimal
            Get
                Return UnitPrice * StockQty
            End Get
        End Property
    End Class

    ' ── STATE ────────────────────────────────────────────────────────────────────
    Private Shared items As New List(Of StockItem)
    Private Shared categories As New List(Of (id As Integer, name As String))

    Private Shared activeCategory As String = ""
    Private Shared activeTier As String = ""
    Private Shared searchTerm As String = ""

    ' True when opened from the Procurement dashboard (see header).
    Private Shared forProcurementView As Boolean = False
    Private Shared onOrderQty As New Dictionary(Of Integer, Integer)

    ' ── CONTROL REFERENCES ────────────────────────────────────────────────────────
    Private Shared containerRef As Panel
    ' Fixed row pitch — shared by real rows and the blank filler rows painted
    ' beneath them, so the ruling stays continuous down the whole table.
    Private Shared ReadOnly ROW_HEIGHT As Integer = Theme.Dense(64, 54)

    Private Shared rowsHost As Panel
    Private Shared lblSubtitle As Label
    Private Shared lblShowing As Label
    Private Shared searchBox As TextBox
    Private Shared kpiCards As New List(Of (card As KpiCard, tier As String))
    Private Shared catTabs As FilterTabs
    Private Shared activeRows As New List(Of Panel)
    Private Shared lblTotalUnits As Label
    Private Shared lblTotalValue As Label

    ' Thumbnail cache so we don't re-decode the same file on every render.
    Private Shared ReadOnly thumbCache As New Dictionary(Of String, Image)

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadStockLevels(container As Panel,
                                      Optional categoryFilter As String = "",
                                      Optional tierFilter As String = "",
                                      Optional forProcurement As Boolean = False)

        containerRef = container
        forProcurementView = forProcurement
        activeCategory = If(categoryFilter, "")
        activeTier = If(tierFilter, "")
        searchTerm = ""
        kpiCards.Clear()
        activeRows.Clear()
        ImageCache.ClearAndDispose(thumbCache, containerRef)

        LoadData()

        container.SuspendLayout()
        container.Controls.Clear()
        container.BackColor = MintBg

        ' ---- Main list card (pinned header + scrolling rows) ----
        ' PanelRenderer strokes the rounded border 1px inside the client rect, and
        ' Dock=Fill children cover the whole client rect. Padding of 1 put the
        ' header band on exactly the same pixel as that stroke — and since the
        ' band paints after the card, it covered the frame and left it looking
        ' pale above and beside the column header. 2 clears the stroke entirely.
        Dim listCard As New BufferedPanel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.PageBg,
            .Padding = New Padding(CARD_INNER_INSET), .Margin = New Padding(0)
        }
        ' Same renderer the KPI/stat cards use, so the table card's border, corner
        ' radius and drop shadow are identical to every other container.
        AddHandler listCard.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        Dim colHead As Panel = BuildColumnHeader()
        colHead.Dock = DockStyle.Top

        ' Zero horizontal padding: rows must line up with the docked column
        ' header, which spans the full card width. AutoScroll stays off so no
        ' scrollbar is ever painted — HookSilentScroll drives it by wheel instead.
        rowsHost = New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear, .AutoScroll = False,
            .Padding = New Padding(0)
        }
        AddHandler rowsHost.Resize, Sub() ReflowRowWidths()
        HookSilentScroll(rowsHost)

        Dim footer As New Panel With {.Height = 34, .Dock = DockStyle.Bottom, .BackColor = Theme.Clear}
        lblShowing = New Label With {
            .Text = "", .Font = Theme.Regular(9), .ForeColor = FaintText,
            .AutoSize = True, .Location = New Point(20, 9), .BackColor = Theme.Clear
        }
        footer.Controls.Add(lblShowing)
        AddHandler footer.Paint,
            Sub(s, e)
                Using pen As New Pen(TableRule, 1)
                    e.Graphics.DrawLine(pen, RULE_INSET, 0, footer.Width - RULE_INSET, 0)
                End Using
            End Sub

        listCard.Controls.Add(rowsHost)
        listCard.Controls.Add(footer)
        listCard.Controls.Add(colHead)

        Dim listHost As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = MintBg, .Padding = New Padding(PAGE_X, Theme.S2, PAGE_X, PAGE_X)
        }
        listHost.Controls.Add(listCard)

        Dim topRegion As Panel = BuildTopRegion()
        topRegion.Dock = DockStyle.Top

        container.Controls.Add(listHost)
        container.Controls.Add(topRegion)
        container.ResumeLayout()

        RefreshKpiVisuals()
        RefreshSummary()
        RenderRows()
    End Sub

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Sub LoadData()
        items.Clear()
        categories.Clear()
        Try
            Using conn = Db.GetConnection()
                conn.Open()

                Using cmd As New MySqlCommand("SELECT category_id, name FROM categories ORDER BY name ASC", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            categories.Add((SafeInt(rdr("category_id")), rdr("name").ToString()))
                        End While
                    End Using
                End Using

                Using cmd As New MySqlCommand(
                    "SELECT p.product_id, p.sku, p.name, p.category_id, c.name AS cname, " &
                    " p.color_hex, p.image_path, p.unit_price, p.stock_qty, p.reorder_level " &
                    "FROM products p JOIN categories c ON p.category_id = c.category_id " &
                    "WHERE p.is_active = 1 ORDER BY p.name ASC", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            items.Add(New StockItem With {
                                .Id = SafeInt(rdr("product_id")),
                                .Sku = rdr("sku").ToString(),
                                .Name = rdr("name").ToString(),
                                .CategoryId = SafeInt(rdr("category_id")),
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

                ' Units still owed by suppliers, per product. Only needed for
                ' the Procurement view's ON ORDER column.
                onOrderQty.Clear()
                If forProcurementView Then
                    Using cmd As New MySqlCommand(
                        "SELECT pi.product_id, SUM(GREATEST(pi.qty - COALESCE((" &
                        "  SELECT SUM(sm.qty_change) FROM stock_movements sm " &
                        "  WHERE sm.reference_type = 'receive' AND sm.reference_id = pi.po_id " &
                        "    AND sm.product_id = pi.product_id), 0), 0)) AS open_qty " &
                        "FROM po_items pi JOIN purchase_orders po ON po.po_id = pi.po_id " &
                        "WHERE po.status IN ('Ordered','Partially Received') " &
                        "GROUP BY pi.product_id", conn)
                        Using rdr = cmd.ExecuteReader()
                            While rdr.Read()
                                Dim n As Integer = SafeInt(rdr("open_qty"))
                                If n > 0 Then onOrderQty(SafeInt(rdr("product_id"))) = n
                            End While
                        End Using
                    End Using
                End If
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load stock levels:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' =========================================================================
    '  HEALTH MODEL
    ' =========================================================================
    ' Returns the tier key for an item using the 4-tier model.
    Private Shared Function TierOf(it As StockItem) As String
        If it.StockQty <= 0 Then Return TierOut
        If it.StockQty <= it.ReorderLevel Then Return TierCritical
        ' "within 25% above" reorder. Compare on integers scaled by 100 so the
        ' 1.25 boundary is exact and we avoid floating-point edge wobble.
        If it.StockQty * 100 <= it.ReorderLevel * 125 Then Return TierLow
        Return TierHealthy
    End Function

    ' Sort weight — most urgent first (Out -> Critical -> Low -> Healthy).
    Private Shared Function TierRank(tier As String) As Integer
        Select Case tier
            Case TierOut : Return 0
            Case TierCritical : Return 1
            Case TierLow : Return 2
            Case Else : Return 3
        End Select
    End Function

    Private Shared Function TierColor(tier As String) As Color
        Select Case tier
            Case TierOut : Return OutClr
            Case TierCritical : Return CriticalClr
            Case TierLow : Return LowClr
            Case Else : Return HealthyClr
        End Select
    End Function

    Private Shared Function TierLabel(tier As String) As String
        Select Case tier
            Case TierOut : Return "Out"
            Case TierCritical : Return "Critical"
            Case TierLow : Return "Low"
            Case Else : Return "Normal"
        End Select
    End Function

    Private Shared Function CountTier(tier As String) As Integer
        Return items.Where(Function(p) TierOf(p) = tier).Count()
    End Function

    ' =========================================================================
    '  TOP REGION
    ' =========================================================================
    Private Shared Function BuildTopRegion() As Panel
        ' Action row (summary line + search), a slim units / value strip, the
        ' health-tier KPI cards (they filter the table), then category tabs.
        ' The page title is the shell's breadcrumb.
        Dim inset As Integer = Card.Inset
        Dim top0 As Integer = Theme.Dense(Theme.S5, Theme.S3)
        Dim actionH As Integer = Theme.ControlH + Theme.S3
        Dim stripH As Integer = Theme.Dense(52, 44)
        Dim kpiH As Integer = Theme.KpiH + inset * 2
        Dim tabsH As Integer = Theme.ButtonSmH + Theme.S2
        Dim region As New Panel With {
            .Height = top0 + actionH + stripH + Theme.S3 - inset + kpiH + tabsH, .BackColor = Theme.PageBg}

        lblSubtitle = New Label With {
            .Text = SubtitleText(), .Font = Theme.FontBody, .ForeColor = Theme.N600,
            .AutoSize = True, .BackColor = Theme.Clear, .UseMnemonic = False}

        ' ---- Search box ----
        Dim search As New AppTextBox With {
            .Glyph = Icons.Search, .Placeholder = "Search name or SKU", .Width = Theme.Dense(240, 210)}
        searchBox = search.Field
        AddHandler searchBox.TextChanged,
            Sub()
                searchTerm = searchBox.Text.Trim()
                RenderRows()
            End Sub
        AddHandler searchBox.KeyDown,
            Sub(s, e)
                If e.KeyCode = Keys.Escape Then searchBox.Text = ""
            End Sub
        region.Controls.AddRange({lblSubtitle, search})

        ' ---- SUMMARY STRIP (units + value) ----
        Dim strip As Panel = BuildSummaryBand(stripH)
        strip.Top = top0 + actionH
        region.Controls.Add(strip)

        ' ---- KPI / HEALTH-TIER FILTER ROW ----
        Dim kpiRow As TableLayoutPanel = BuildKpiRow()
        kpiRow.Height = kpiH
        kpiRow.Top = strip.Bottom + Theme.S3 - inset
        region.Controls.Add(kpiRow)
        ' The search box reserves an (unused) error line below itself; keep
        ' the strip and cards above it so it cannot cover their top edge.
        strip.BringToFront()
        kpiRow.BringToFront()

        ' ---- CATEGORY TABS ----
        Dim names As New List(Of String) From {"All"}
        names.AddRange(categories.Select(Function(c) c.name))
        catTabs = New FilterTabs(names, Math.Max(0, names.IndexOf(activeCategory)))
        AddHandler catTabs.SelectedChanged,
            Sub(s, i)
                activeCategory = If(i = 0, "", catTabs.SelectedText)
                RenderRows()
            End Sub
        region.Controls.Add(catTabs)

        Dim layoutTop As Action =
            Sub()
                Dim w As Integer = region.Width - PAGE_X * 2
                search.Location = New Point(PAGE_X + w - search.Width, top0)
                lblSubtitle.Location = New Point(PAGE_X, top0 + (Theme.ControlH - lblSubtitle.Height) \ 2)
                strip.Left = PAGE_X
                strip.Width = w
                kpiRow.Left = PAGE_X - inset
                kpiRow.Width = w + inset * 2
                catTabs.Location = New Point(PAGE_X, kpiRow.Bottom + Theme.S1)
            End Sub
        AddHandler region.Resize, Sub() layoutTop()
        layoutTop()
        Return region
    End Function

    Private Shared Function SubtitleText() As String
        Return items.Count.ToString() & If(items.Count = 1, " active product", " active products") &
               "   ·   Stock-health monitor"
    End Function

    ' =========================================================================
    '  SUMMARY STRIP  (total units | inventory value)
    ' =========================================================================
    ' One white card, two figures side by side, each behind a small chip. The
    ' figures count up when they change.
    Private Shared Function BuildSummaryBand(h As Integer) As Panel
        Dim band As New BufferedPanel With {.Height = h, .BackColor = Theme.N0}
        AddHandler band.Paint,
            Sub(s, e)
                PanelRenderer.Draw(band, e, True)
                Dim g = e.Graphics
                Dim chip As Integer = Theme.Dense(28, 26)
                Dim cy As Integer = (band.Height - chip) \ 2
                ModalFrame.DrawChip(g, Theme.S4, cy, Tone.Brand, Icons.Box, chip)
                ModalFrame.DrawChip(g, band.Width \ 2 + Theme.S4, cy, Tone.Info, Icons.Calculator, chip)
                Using pen As New Pen(Theme.N150, 1)
                    g.DrawLine(pen, band.Width \ 2, Theme.S3, band.Width \ 2, band.Height - Theme.S3)
                End Using
            End Sub
        Dim textX As Integer = Theme.S4 + Theme.Dense(28, 26) + Theme.S3
        Dim lblUnitsCap As New Label With {
            .Text = "Total stock units", .Font = Theme.FontBody, .ForeColor = Theme.N600,
            .AutoSize = True, .BackColor = Theme.Clear}
        lblTotalUnits = New Label With {
            .Text = "0", .Font = Theme.FontH2, .ForeColor = Theme.N900, .AutoSize = True, .BackColor = Theme.Clear}
        Dim lblValueCap As New Label With {
            .Text = "Inventory value", .Font = Theme.FontBody, .ForeColor = Theme.N600,
            .AutoSize = True, .BackColor = Theme.Clear}
        lblTotalValue = New Label With {
            .Text = Peso & "0.00", .Font = Theme.FontH2, .ForeColor = Theme.Brand700, .AutoSize = True, .BackColor = Theme.Clear}
        band.Controls.AddRange({lblUnitsCap, lblTotalUnits, lblValueCap, lblTotalValue})
        Tips.Set(lblUnitsCap, "On hand across the catalog")
        Tips.Set(lblValueCap, "Quantity " & ChrW(215) & " unit price")
        Dim place As Action =
            Sub()
                Dim half As Integer = band.Width \ 2
                For Each pair In {(lblUnitsCap, lblTotalUnits, 0), (lblValueCap, lblTotalValue, half)}
                    pair.Item1.Location = New Point(pair.Item3 + textX, (band.Height - pair.Item1.Height) \ 2)
                    pair.Item2.Location = New Point(pair.Item1.Right + Theme.S2, (band.Height - pair.Item2.Height) \ 2)
                Next
            End Sub
        AddHandler band.Resize, Sub() place()
        AddHandler lblTotalUnits.TextChanged, Sub() place()
        AddHandler lblTotalValue.TextChanged, Sub() place()
        place()
        Return band
    End Function

    ' =========================================================================
    '  KPI ROW  (health-tier cards that double as filters)
    ' =========================================================================
    Private Shared Function BuildKpiRow() As TableLayoutPanel
        Dim kpiRow As New TableLayoutPanel With {
            .Height = Theme.KpiH + Card.Inset * 2, .ColumnCount = 4, .RowCount = 1,
            .BackColor = Theme.PageBg, .Margin = New Padding(0), .Padding = New Padding(0)}
        For i = 0 To 3
            kpiRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25))
        Next
        kpiRow.RowStyles.Add(New RowStyle(SizeType.Percent, 100))

        Dim kpiDef() As (caption As String, tier As String, foot As String, glyph As String, tone As Tone) = {
            ("Normal", TierHealthy, "Comfortable stock", Icons.Completed, Tone.Success),
            ("Low", TierLow, "Near restock level", Icons.TrendDown, Tone.Caution),
            ("Critical", TierCritical, "At or below restock level", Icons.Warning, Tone.Warning),
            ("Out of stock", TierOut, "Zero on hand", Icons.ErrorBadge, Tone.Danger)
        }
        For i As Integer = 0 To 3
            Dim kd = kpiDef(i)
            Dim card As New KpiCard With {
                .Dock = DockStyle.Fill, .Margin = New Padding(0), .Caption = kd.caption,
                .Glyph = kd.glyph, .ChipTone = kd.tone, .Footnote = kd.foot, .Clickable = True}
            Tips.Set(card, "Show only " & kd.caption.ToLowerInvariant() & " items (click again to clear)")
            Dim capTier As String = kd.tier
            AddHandler card.Click,
                Sub(s, e)
                    activeTier = If(activeTier = capTier, "", capTier)
                    RefreshKpiVisuals()
                    RenderRows()
                End Sub
            kpiCards.Add((card, kd.tier))
            kpiRow.Controls.Add(card, i, 0)
        Next
        Return kpiRow
    End Function

    Private Shared Sub RefreshKpiVisuals()
        Dim vals() As Integer = {CountTier(TierHealthy), CountTier(TierLow), CountTier(TierCritical), CountTier(TierOut)}
        For i = 0 To kpiCards.Count - 1
            kpiCards(i).card.Value = vals(i)
            kpiCards(i).card.Selected = (kpiCards(i).tier = activeTier)
        Next
        If lblSubtitle IsNot Nothing Then lblSubtitle.Text = SubtitleText()
    End Sub

    Private Shared Sub RefreshSummary()
        Dim totalUnits As Integer = items.Sum(Function(p) p.StockQty)
        Dim totalValue As Decimal = items.Sum(Function(p) p.LineValue)
        KpiCard.CountUp(lblTotalUnits, totalUnits, Function(v) v.ToString("N0"))
        KpiCard.CountUp(lblTotalValue, totalValue, Function(v) Peso & v.ToString("N2"))
    End Sub

    ' =========================================================================
    '  PRODUCT TABLE
    ' =========================================================================

    Private Shared Function BuildColumnHeader() As Panel
        ' Transparent so the card's own rounded white fill shows through: painting
        ' this strip in the page tone made the card look open at the top, as if the
        ' header sat outside the box. The tint is drawn in Paint below, clipped to
        ' the card's top corner radius so the border stays closed.
        Dim head As New BufferedPanel With {.Height = Theme.HeaderRowH, .BackColor = Theme.Clear, .Padding = New Padding(0)}
        Dim inner As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 7, .RowCount = 1,
            .BackColor = Theme.Clear, .Padding = New Padding(16, 0, 16, 0)
        }
        AddColumnStyles(inner)
        Dim titles() As (t As String, align As ContentAlignment) = {
            ("PRODUCT", ContentAlignment.MiddleLeft),
            ("CATEGORY", ContentAlignment.MiddleLeft),
            ("QTY / RESTOCK", ContentAlignment.MiddleCenter),
            ("STOCK LEVEL", ContentAlignment.MiddleLeft),
            ("STATUS", ContentAlignment.MiddleCenter),
            ("LINE VALUE", ContentAlignment.MiddleRight),
            (If(forProcurementView, "ON ORDER", "ACTION"), ContentAlignment.MiddleCenter)
        }
        ' Margin must be zero on both this grid and the row grid, otherwise the
        ' default 3px cell margin shifts header text off its column. Col 0 is
        ' padded to clear the row thumbnail so PRODUCT sits over the item name.
        For i = 0 To 6
            Dim h As Label = TableStyle.HeaderLabel(titles(i).t, titles(i).align)
            h.Dock = DockStyle.Fill
            h.Margin = New Padding(0)
            h.Padding = New Padding(If(i = 0, 52, 0), 0, 0, 0)
            inner.Controls.Add(h, i, 0)
        Next
        head.Controls.Add(inner)
        AddHandler head.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias

                ' Fill the strip with the header tint, rounding only the two top
                ' corners so it follows the card's border exactly.
                '
                ' AddArc takes a bounding BOX, not a radius — PanelRenderer passes
                ' radius*2 for that box, so this must too or the band curves at
                ' half the card's radius and exposes white along the corner.
                '
                ' The band must stop INSIDE the card's border, never paint over
                ' it: the card paints first and this header is a child drawn on
                ' top, so any bleed would erase the frame along the top edge.
                Dim w As Integer = head.Width
                Dim h As Integer = head.Height
                ' The band sits CARD_INNER_INSET px inside the card, so its corner
                ' curve is the card's radius less that inset — otherwise the band
                ' curves wider than the frame it sits in.
                Dim d As Integer = (CARD_RADIUS - CARD_INNER_INSET) * 2
                Using gp As New GraphicsPath()
                    gp.AddArc(0, 0, d, d, 180, 90)
                    gp.AddArc(w - d, 0, d, d, 270, 90)
                    gp.AddLine(w, h, 0, h)
                    gp.CloseFigure()
                    Using br As New SolidBrush(HeaderBandBg)
                        e.Graphics.FillPath(br, gp)
                    End Using
                End Using

                ' Divider between the header band and the first row. Uses
                ' TableRule, the same grey as every other rule in the table, so
                ' the header line never reads heavier than the rows beneath it.
                '
                ' Smoothing is switched off first: the rounded corners above need
                ' AntiAlias, but an anti-aliased 1px horizontal line is spread
                ' over two pixel rows at partial alpha, which made this rule look
                ' washed out next to the crisp, unsmoothed row dividers.
                e.Graphics.SmoothingMode = SmoothingMode.None
                Using pen As New Pen(TableRule, 1)
                    e.Graphics.DrawLine(pen, RULE_INSET, h - 1, w - RULE_INSET, h - 1)
                End Using
            End Sub
        Return head
    End Function

    Private Shared Sub AddColumnStyles(tlp As TableLayoutPanel)
        ' Procurement shows "24 on order" in the last column, which needs more
        ' than the 7% an "Adjust" link does (it ran into the line value).
        Dim pct() As Single = If(forProcurementView,
                                 New Single() {26, 12, 12, 15, 10, 13, 12},
                                 New Single() {28, 13, 13, 16, 11, 12, 7})
        For Each p In pct
            tlp.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, p))
        Next
        tlp.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
    End Sub

    Private Shared Function FilteredItems() As List(Of StockItem)
        Dim q = items.AsEnumerable()
        If activeCategory <> "" Then q = q.Where(Function(p) p.CategoryName = activeCategory)
        If activeTier <> "" Then q = q.Where(Function(p) TierOf(p) = activeTier)
        If searchTerm <> "" Then
            Dim term = searchTerm.ToLowerInvariant()
            q = q.Where(Function(p) p.Name.ToLowerInvariant().Contains(term) OrElse
                                    p.Sku.ToLowerInvariant().Contains(term))
        End If
        ' Default sort: most urgent first (Out -> Critical -> Low -> Healthy),
        ' then lowest qty within a tier.
        Return q.OrderBy(Function(p) TierRank(TierOf(p))).
                 ThenBy(Function(p) p.StockQty).
                 ThenBy(Function(p) p.Name).
                 ToList()
    End Function

    Private Shared Sub RenderRows()
        If rowsHost Is Nothing Then Return
        rowsHost.SuspendLayout()
        rowsHost.Controls.Clear()
        activeRows.Clear()

        Dim list = FilteredItems()

        If list.Count = 0 Then
            Dim empty As EmptyState
            If items.Count = 0 Then
                empty = EmptyState.Create("No products yet", "Items added in the Item List appear here.", Icons.Box)
            Else
                empty = EmptyState.Create("No products match", "Try another tier, category or search.", Icons.Search)
            End If
            empty.Dock = DockStyle.Fill
            rowsHost.Controls.Add(empty)
        Else
            Dim top As Integer = 0
            Dim width As Integer = rowsHost.ClientSize.Width
            For Each it In list
                Dim row As Panel = BuildProductRow(it)
                row.Top = top
                row.Left = 0
                row.Width = width
                rowsHost.Controls.Add(row)
                activeRows.Add(row)
                top += row.Height
            Next
            rowContentHeight = top
        End If

        rowsHost.ResumeLayout()
        scrollOffset = 0
        ApplyScrollOffset()

        If lblShowing IsNot Nothing Then
            lblShowing.Text = "Showing " & list.Count & " of " & items.Count
        End If
    End Sub

    Private Shared Sub ReflowRowWidths()
        Dim width As Integer = rowsHost.ClientSize.Width
        For Each r In activeRows
            r.Width = width
        Next
        ApplyScrollOffset()
        rowsHost.Invalidate()
    End Sub

    ' ── SILENT SCROLLING ─────────────────────────────────────────────────────
    ' The rows panel scrolls with the mouse wheel but never shows a scrollbar,
    ' so the table keeps a clean edge and the rows stay aligned with the column
    ' header (a visible scrollbar would shrink the client area and shift them).
    Private Shared scrollOffset As Integer = 0
    Private Shared rowContentHeight As Integer = 0

    Private Shared Function MaxScroll() As Integer
        If rowsHost Is Nothing Then Return 0
        Return Math.Max(rowContentHeight - rowsHost.ClientSize.Height, 0)
    End Function

    Private Shared Sub ApplyScrollOffset()
        If rowsHost Is Nothing Then Return
        scrollOffset = Math.Max(0, Math.Min(scrollOffset, MaxScroll()))
        Dim top As Integer = -scrollOffset
        For Each r In activeRows
            r.Top = top
            top += r.Height
        Next
    End Sub

    Private Shared Sub HookSilentScroll(host As Panel)
        Dim onWheel As MouseEventHandler =
            Sub(s, e)
                If MaxScroll() <= 0 Then Return
                scrollOffset -= CInt(e.Delta / 120.0 * 48)
                host.SuspendLayout()
                ApplyScrollOffset()
                host.ResumeLayout()
                host.Invalidate()
            End Sub
        AddHandler host.MouseWheel, onWheel

        ' A Panel only gets wheel messages while focused, so take focus when the
        ' pointer enters the table. TabStop stays off — this is not a tab target.
        host.TabStop = False
        AddHandler host.MouseEnter,
            Sub()
                If Not host.Focused Then host.Focus()
            End Sub

        ' Child controls swallow the wheel event, so relay it up to the host.
        Dim relay As MouseEventHandler = Sub(s, e) onWheel(host, e)
        AddHandler host.ControlAdded,
            Sub(s, e)
                AttachWheelRelay(e.Control, relay)
            End Sub

        ' Empty space below the final row is painted as blank striped rows so the
        ' table body always reaches the footer instead of ending in a grey void.
        AddHandler host.Paint,
            Sub(s, e)
                ' The last real row already drew its own divider at
                ' rowContentHeight - 1, so start a full row below that rather than
                ' at rowContentHeight — otherwise the first filler rule doubles up
                ' on the last row's line and the spacing below it reads uneven.
                Dim y As Integer = (rowContentHeight - scrollOffset) + ROW_HEIGHT - 1
                Dim h As Integer = host.ClientSize.Height
                Using pen As New Pen(TableRule, 1)
                    While y < h
                        If y >= 0 Then
                            e.Graphics.DrawLine(pen, RULE_INSET, y, host.ClientSize.Width - RULE_INSET, y)
                        End If
                        y += ROW_HEIGHT
                    End While
                End Using
            End Sub
    End Sub

    Private Shared Sub AttachWheelRelay(c As Control, relay As MouseEventHandler)
        AddHandler c.MouseWheel, relay
        For Each child As Control In c.Controls
            AttachWheelRelay(child, relay)
        Next
        AddHandler c.ControlAdded, Sub(s, e) AttachWheelRelay(e.Control, relay)
    End Sub

    Private Shared Function BuildProductRow(it As StockItem) As Panel
        Dim row As New Panel With {
            .Height = ROW_HEIGHT, .BackColor = Theme.Clear,
            .Anchor = AnchorStyles.Left Or AnchorStyles.Top
        }
        AddHandler row.Paint,
            Sub(s, e)
                Using pen As New Pen(TableRule, 1)
                    e.Graphics.DrawLine(pen, RULE_INSET, row.Height - 1, row.Width - RULE_INSET, row.Height - 1)
                End Using
            End Sub
        AddHandler row.MouseEnter, Sub() Motion.FadeBack(row, Theme.N50)
        AddHandler row.MouseLeave, Sub() Motion.FadeBack(row, Theme.Clear)

        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 7, .RowCount = 1,
            .BackColor = Theme.Clear, .Padding = New Padding(16, 0, 16, 0)
        }
        AddColumnStyles(grid)

        ' Col 0 — media thumbnail + name + sku
        Dim cProduct As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear}
        Dim thumb As Panel = BuildRowThumb(it)
        thumb.Location = New Point(2, (ROW_HEIGHT - 38) \ 2)
        Dim lblName As New Label With {
            .Text = it.Name, .Font = Theme.Bold(10.5F),
            .ForeColor = MintDark, .AutoSize = True, .Location = New Point(52, ROW_HEIGHT \ 2 - 19), .BackColor = Theme.Clear
        }
        Dim lblSku As New Label With {
            .Text = it.Sku, .Font = Theme.Regular(8.5F),
            .ForeColor = SubText, .AutoSize = True, .Location = New Point(52, ROW_HEIGHT \ 2 + 2), .BackColor = Theme.Clear
        }
        cProduct.Controls.AddRange({thumb, lblName, lblSku})
        AddHandler cProduct.Resize, Sub() TextFit.Clamp(lblName, cProduct.Width - lblName.Left - 10)

        ' Col 1 — category
        Dim lblCat As New Label With {
            .Text = it.CategoryName, .Font = Theme.Regular(10),
            .ForeColor = MintDark, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .BackColor = Theme.Clear
        }

        ' Col 2 — qty / reorder (center). The quantity is the headline number,
        ' coloured by tier so a low count stands out without reading the badge.
        Dim cStock As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear}
        Dim lblQty As New Label With {
            .Text = it.StockQty.ToString("N0"), .Font = Theme.Bold(14),
            .ForeColor = QtyColor(it), .AutoSize = False, .Dock = DockStyle.Top, .Height = 32,
            .TextAlign = ContentAlignment.BottomCenter, .BackColor = Theme.Clear
        }
        Dim lblRe As New Label With {
            .Text = "restock " & it.ReorderLevel, .Font = Theme.Regular(8),
            .ForeColor = FaintText, .AutoSize = False, .Dock = DockStyle.Top, .Height = 16,
            .TextAlign = ContentAlignment.TopCenter, .BackColor = Theme.Clear
        }
        If Not forProcurementView AndAlso Permissions.Can(Permissions.EditProduct) Then
            lblRe.ForeColor = MintPrimary
            lblRe.Cursor = Cursors.Hand
            lblRe.Font = Theme.Semibold(8)
            Tips.Set(lblRe, "Change when this item shows as Low or Critical")
            AddHandler lblRe.MouseEnter, Sub() lblRe.Font = Theme.GetFont("Segoe UI", 8, FontStyle.Underline)
            AddHandler lblRe.MouseLeave, Sub() lblRe.Font = Theme.Semibold(8)
            AddHandler lblRe.Click, Sub() ChangeAlertLevel(it)
        End If
        cStock.Controls.Add(lblRe)
        cStock.Controls.Add(lblQty)

        ' Col 3 — stock level as a number: units above / below the restock level
        Dim cLevel As New Label With {
            .Text = LevelText(it), .Font = Theme.Bold(10),
            .ForeColor = QtyColor(it), .Dock = DockStyle.Fill,
            .TextAlign = ContentAlignment.MiddleLeft, .BackColor = Theme.Clear
        }

        ' Col 4 — status badge (center)
        Dim cStatus As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear}
        Dim st = StatusOf(it)
        Dim badge As New StatusBadge With {.Text = st.text}
        cStatus.Controls.Add(badge)
        AddHandler cStatus.Resize,
            Sub()
                badge.Left = (cStatus.Width - badge.Width) \ 2
                badge.Top = (cStatus.Height - badge.Height) \ 2
            End Sub

        ' Col 5 — line value (right)
        Dim lblValue As New Label With {
            .Text = Peso & it.LineValue.ToString("N2"), .Font = Theme.Bold(10.5F),
            .ForeColor = MintDark, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleRight,
            .BackColor = Theme.Clear
        }

        ' Col 6 — action (Adjust link -> Stock Adjustment, pre-loaded), or for
        ' Procurement the units still owed on open purchase orders.
        Dim cAct As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear}
        Dim btnAdjust As Label
        If forProcurementView Then
            Dim owed As Integer = 0
            onOrderQty.TryGetValue(it.Id, owed)
            btnAdjust = New Label With {
                .Text = If(owed > 0, owed.ToString("N0") & " on order", ChrW(8212)),
                .Font = Theme.GetFont("Segoe UI", 9.5F, If(owed > 0, FontStyle.Bold, FontStyle.Regular)),
                .ForeColor = If(owed > 0, MintPrimary, FaintText),
                .AutoSize = True, .BackColor = Theme.Clear
            }
        Else
            btnAdjust = MakeLink("Adjust", MintPrimary)
            Dim capId As Integer = it.Id
            Dim capName As String = it.Name
            AddHandler btnAdjust.Click, Sub() OpenStockAdjustment(capId, capName)
        End If
        cAct.Controls.Add(btnAdjust)
        AddHandler cAct.Resize,
            Sub()
                btnAdjust.Left = (cAct.Width - btnAdjust.Width) \ 2
                btnAdjust.Top = (cAct.Height - btnAdjust.Height) \ 2
            End Sub

        For Each cell As Control In New Control() {cProduct, lblCat, cStock, cLevel, cStatus, lblValue, cAct}
            cell.Margin = New Padding(0)
        Next

        grid.Controls.Add(cProduct, 0, 0)
        grid.Controls.Add(lblCat, 1, 0)
        grid.Controls.Add(cStock, 2, 0)
        grid.Controls.Add(cLevel, 3, 0)
        grid.Controls.Add(cStatus, 4, 0)
        grid.Controls.Add(lblValue, 5, 0)
        grid.Controls.Add(cAct, 6, 0)
        row.Controls.Add(grid)
        Return row
    End Function

    Private Shared Sub ChangeAlertLevel(it As StockItem)
        Dim level As Integer? = RestockLevel.Change(it.Id, it.Name, it.StockQty, it.ReorderLevel)
        If Not level.HasValue Then Return
        ' Rebuilt after this click has finished: the row being clicked is one
        ' of the controls the refresh replaces.
        containerRef.BeginInvoke(
            Sub()
                If rowsHost Is Nothing OrElse rowsHost.IsDisposed Then Return
                LoadData()
                RefreshKpiVisuals()
                RefreshSummary()
                RenderRows()
                Dim frm = TryCast(containerRef.FindForm(), INVENTORY_STAFF)
                If frm IsNot Nothing Then frm.RefreshLowStockBadge()
                Toast.Success(containerRef, it.Name & ": low stock alert is now " & level.Value.ToString("N0") & ".")
            End Sub)
    End Sub

    ' Units above / below the restock level, e.g. "8 below restock".
    Private Shared Function LevelText(it As StockItem) As String
        Dim diff As Integer = it.StockQty - it.ReorderLevel
        If diff < 0 Then Return (-diff).ToString("N0") & " below restock"
        If diff = 0 Then Return "At restock level"
        Return diff.ToString("N0") & " above restock"
    End Function

    ' Healthy stays the normal dark text; only the tiers that need attention
    ' are coloured, so the eye goes straight to them.
    Private Shared Function QtyColor(it As StockItem) As Color
        Dim tier As String = TierOf(it)
        If tier = TierHealthy Then Return MintDark
        Return StatusOf(it).fore
    End Function

    ' Rounded 38x38 thumbnail: photo for non-paint, colour chip for paint,
    ' tinted initial tile as the universal fallback. (Identical to Item List.)
    Private Shared Function BuildRowThumb(it As StockItem) As Panel
        Dim box As New Panel With {.Size = New Size(38, 38), .BackColor = Theme.Clear}
        Dim img As Image = If(it.IsPaint, Nothing, GetThumb(it.ImagePath, 36))
        Dim chip As Color = HexToColor(it.ColorHex, MintPrimary)
        Dim initial As String = If(String.IsNullOrEmpty(it.Name), "?", it.Name.Substring(0, 1).ToUpperInvariant())

        AddHandler box.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim r As New Rectangle(0, 0, 37, 37)
                ' Paint: a round swatch, the same as the cashier screens.
                If it.IsPaint Then
                    Surface.PaintSwatch(g, New Rectangle(0, 0, 38, 38), chip)
                    Return
                End If
                Using path = RoundRect(r, Theme.RadiusMd)
                    If img IsNot Nothing Then
                        ' Clipped rounded photo
                        Dim oldClip = g.Clip
                        g.SetClip(path, CombineMode.Replace)
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic
                        g.DrawImage(img, r)
                        g.Clip = oldClip
                    Else
                        ' Tinted initial tile
                        Using br As New SolidBrush(TileBg)
                            g.FillPath(br, path)
                        End Using
                        Dim f As Font = Theme.Bold(12)
                            Using br As New SolidBrush(MintPrimary)
                                Dim sz = g.MeasureString(initial, f)
                                g.DrawString(initial, f, br, (38 - sz.Width) / 2, (38 - sz.Height) / 2)
                            End Using
                    End If
                    Using pen As New Pen(Theme.N200, 1)
                        g.DrawPath(pen, path)
                    End Using
                End Using
            End Sub
        Return box
    End Function

    ' Status badge colors keyed to the 4-tier model.
    Private Shared Function StatusOf(it As StockItem) As (text As String, fore As Color, back As Color)
        Select Case TierOf(it)
            Case TierOut
                Return ("Out", OutClr, Theme.DangerBg)
            Case TierCritical
                Return ("Critical", Theme.WarningText, Theme.WarningBg)
            Case TierLow
                Return ("Low", Theme.CautionText, Theme.CautionBg)
            Case Else
                Return ("Normal", Theme.Success, Theme.SuccessBg)
        End Select
    End Function

    Private Shared Function MakeLink(text As String, clr As Color) As Label
        Dim lbl As New Label With {
            .Text = text, .Font = Theme.Bold(9.5F),
            .ForeColor = clr, .AutoSize = True, .Cursor = Cursors.Hand, .BackColor = Theme.Clear
        }
        AddHandler lbl.MouseEnter, Sub() lbl.Font = Theme.GetFont("Segoe UI", 9.5F, FontStyle.Bold Or FontStyle.Underline)
        AddHandler lbl.MouseLeave, Sub() lbl.Font = Theme.Bold(9.5F)
        Return lbl
    End Function

    ' =========================================================================
    '  ADJUST  (wiring stub for the future Stock Adjustment screen)
    ' =========================================================================
    ' Wired and ready: when Stock Adjustment exists, replace the body with a call
    ' that opens it pre-loaded with this product. Until then, a clean "coming
    ' soon" modal keeps the flow from breaking.
    Private Shared Sub OpenStockAdjustment(productId As Integer, productName As String)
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
    '  MEDIA / THUMBNAIL  (identical to Item List)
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
    '  SMALL HELPERS  (mirrors Item List)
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

    Private Shared Sub SetCue(tb As TextBox, cue As String)
        tb.Tag = cue
        tb.ForeColor = FaintText
        tb.Text = cue
        AddHandler tb.GotFocus,
            Sub()
                If tb.Text = cue Then
                    tb.Text = ""
                    tb.ForeColor = MintDark
                End If
            End Sub
        AddHandler tb.LostFocus,
            Sub()
                If tb.Text.Trim() = "" Then
                    tb.Text = cue
                    tb.ForeColor = FaintText
                End If
            End Sub
    End Sub

    Private Sub InventoryStockLevelPanelBuilder_Load(sender As Object, e As EventArgs) Handles MyBase.Load

    End Sub
End Class