Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Drawing.Imaging
Imports System.IO
Imports System.Windows.Forms
Imports System.Linq
Imports System.Collections.Generic
Imports MySql.Data.MySqlClient

' =============================================================================
'  TransactionPanelBuilder  (PRODUCTION add-to-cart model)
'
'  LEFT  = product catalog: live search + category tabs + scrollable list.
'          Click a product (or its "Add") to put it in the cart. The catalog is
'          read-only; it never mutates the products table.
'  RIGHT = the cart (starts empty) + order summary. Steppers cap at stock, the x
'          button removes a line (memory only). Payment buttons complete the sale
'          (one DB transaction) and then clear the cart for the next customer.
'
'  Out of stock -> shown greyed with an "Out of stock" tag and cannot be added.
'
'  MEDIA (matches InventoryItemListPanelBuilder):
'    - "Paint" category   -> the product is shown as a COLOUR chip (color_hex).
'    - Any other category -> the product is shown as its uploaded PHOTO
'                            (image_path), with a tinted initial as fallback.
'  Both the catalog rows and the cart rows use the SAME media chip, so the POS
'  always reflects whatever was set on the Item List screen.
' =============================================================================
Public Class TransactionPanelBuilder

    ' Thumbnail cache so the same file isn't decoded on every render.
    Private Shared ReadOnly _thumbCache As New Dictionary(Of String, Image)

    ' -- Catalog + cart model -------------------------------------------------
    Private Class ProductInfo
        Public Id As Integer
        Public Name As String
        Public Sku As String
        Public Subtitle As String
        Public Category As String      ' category name exactly as in the categories table
        Public UnitPrice As Decimal
        Public Stock As Integer
        Public Swatch As Color
        Public ImagePath As String     ' for non-paint items (photo)
        Public ReadOnly Property IsPaint As Boolean
            Get
                Return String.Equals(MapToTabCategory(Category), "Paint", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property
    End Class

    Private Class CartLine
        Public ProductId As Integer
        Public Name As String
        Public UnitPrice As Decimal
        Public Qty As Integer
        Public Stock As Integer
    End Class

    ' -- State (persists across navigation; cleared on complete/hold/recall) ---
    Private Shared _mainContainer As Panel
    Private Shared _allProducts As New List(Of ProductInfo)
    Private Shared _cart As New Dictionary(Of Integer, CartLine)
    Private Shared _searchText As String = ""
    ' Rebuilding the whole catalog on every keystroke made typing stutter on a
    ' large product list; the timer coalesces a burst of keys into one render.
    Private Shared _searchDebounce As Timer
    Private Const ALL_CATEGORIES As String = "All categories"
    Private Shared _activeCategory As String = ALL_CATEGORIES

    Private Shared _catalogHost As FlowLayoutPanel
    Private Shared _cartHost As FlowLayoutPanel
    Private Shared _catalogCard As Card
    Private Shared _cartCard As Card
    Private Shared _shiftBadge As StatusBadge
    Private Shared _quotaBadge As StatusBadge
    ' The product just added; its cart line flashes once when the cart redraws.
    Private Shared _flashPid As Integer

    ' Payment
    Private Shared _payMethods As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)
    ' Active methods in method_id order, carrying their type/note so the till
    ' reads behaviour from the record instead of guessing from the name.
    Private Shared _payMethodList As New List(Of PaymentMethods.Method)
    Private Shared _payMethodId As Integer = 0
    Private Shared _payMethodName As String = ""

    ' Discount
    Private Shared _discountAmount As Decimal = 0
    Private Shared _discountType As String = "None"
    ' Senior/PWD cardholder details, captured with the discount and carried
    ' onto the receipt. Kept alongside the discount so clearing one clears both.
    Private Shared _discountIdNo As String = ""
    Private Shared _discountIdName As String = ""
    ' Promo discount (Dec 2026): the cashier enters a percent and the occasion
    ' it is for. The percent is the source of truth; _discountAmount is
    ' recomputed from it whenever the cart changes (SyncPromoAmount).
    Private Shared _discountPct As Decimal = 0
    Private Shared _discountOccasion As String = ""
    ' The highest Promo percent an Admin has approved for this cart (see
    ' EnsurePromoApproved). Anything up to it needs no second approval.
    Private Shared _promoApprovedPct As Decimal = 0

    ' Drops the discount and everything that belongs to it. Clearing only the
    ' amount and type used to leave the last Senior/PWD cardholder's name and ID
    ' behind, to be printed on a later sale's receipt.
    Private Shared Sub ClearDiscount()
        _discountAmount = 0
        _discountType = "None"
        _discountIdNo = ""
        _discountIdName = ""
        _discountPct = 0
        _discountOccasion = ""
        _promoApprovedPct = 0
    End Sub

    ' Keeps the peso amount of a Promo in step with the cart: 10% stays 10%
    ' when items are added or removed.
    Private Shared Sub SyncPromoAmount()
        If _discountType = "Promo" AndAlso _discountPct > 0 Then
            _discountAmount = Decimal.Round(CartSubtotal() * _discountPct / 100D, 2)
        End If
    End Sub

    ' sales.discount_occasion / discount_pct (migrations.sql section 25).
    ' Probed once; without them the sale saves as before and the occasion
    ' still prints on the receipt.
    Private Shared _promoColsChecked As Boolean = False
    Private Shared _promoColsPresent As Boolean = False
    Private Shared Function SupportsPromoDetails() As Boolean
        If _promoColsChecked Then Return _promoColsPresent
        Try
            Using cn = Db.GetConnection()
                cn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() " &
                    "AND table_name = 'sales' AND column_name IN ('discount_occasion', 'discount_pct')", cn)
                    _promoColsPresent = Convert.ToInt32(cmd.ExecuteScalar()) = 2
                End Using
            End Using
            _promoColsChecked = True
        Catch swallowed As Exception
            ErrorLog.Write("TransactionPanelBuilder.SupportsPromoDetails", swallowed)
            _promoColsPresent = False
        End Try
        Return _promoColsPresent
    End Function

    ' The method's TYPE decides cash (amount tendered + change), not its name,
    ' so "GCash" is never treated as cash.
    Private Shared Function FindPayMethod(name As String) As PaymentMethods.Method
        For Each pm In _payMethodList
            If String.Equals(pm.Name, name, StringComparison.OrdinalIgnoreCase) Then Return pm
        Next
        Return Nothing
    End Function


    ' Summary labels
    Private Shared _lblItems As Label
    Private Shared _lblSubtotal As Label
    ' Cart-dependent actions, disabled while the cart is empty.
    Private Shared _btnDiscount As Button
    ' Held so the F3 shortcut can put the caret in the product search.
    Private Shared _txtSearch As TextBox
    Private Shared ReadOnly _payButtons As New List(Of Button)
    Private Shared _lblDiscount As Label
    Private Shared _lblVatable As Label
    Private Shared _lblVat As Label
    Private Shared _lblGrandTotal As Label

    ' Account name typed at the cheque prompt, carried to CompleteSale.
    Private Shared _chequeAccountName As String = ""

    ' =========================================================================
    '  SESSION RESET
    ' =========================================================================
    ' The cart and the discount are Shared, so they outlive the form and
    ' survive a logout. Without this the next cashier inherited the previous
    ' one's cart. (Receipts are now read back from the database by sale id, so
    ' there is no last-sale snapshot to clear.)
    Public Shared Sub ResetForNewSession()
        _cart = New Dictionary(Of Integer, CartLine)
        ClearDiscount()
        _searchText = ""
        _activeCategory = ALL_CATEGORIES

        _chequeAccountName = ""

        ImageCache.ClearAndDispose(_thumbCache, Nothing)
    End Sub

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadTransaction(mainContainer As Panel)
        _mainContainer = mainContainer

        ' Per-load UI refs reset (the cart + discount persist across navigation)
        _payMethodId = 0
        _payMethodName = ""
        _lblItems = Nothing : _lblSubtotal = Nothing
        _btnDiscount = Nothing
        _txtSearch = Nothing
        _payButtons.Clear()
        _lblDiscount = Nothing : _lblVatable = Nothing : _lblVat = Nothing : _lblGrandTotal = Nothing
        _catalogHost = Nothing : _cartHost = Nothing
        _catalogCard = Nothing : _cartCard = Nothing : _shiftBadge = Nothing : _quotaBadge = Nothing

        ' The search box is rebuilt showing its placeholder, so the filter must
        ' start empty too - otherwise the catalog renders against a stale term.
        _searchText = ""

        ' Drop cached thumbnails so freshly-set images show immediately. The
        ' bitmaps hold GDI+ handles, so they are disposed once this rebuild has
        ' replaced the controls that were still painting them.
        ImageCache.ClearAndDispose(_thumbCache, mainContainer)

        LoadPaymentMethods()
        LoadProducts()
        SyncCartWithCatalog()

        ' ScreenHost, not Controls.Clear(): this rebuild runs after every sale,
        ' hold, void and retrieve, and Clear() alone left the old screen - and
        ' its 1-second clock timer - alive until the app closed.
        ScreenHost.Clear(mainContainer)
        mainContainer.BackColor = Theme.PageBg

        Dim root As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.PageBg}
        mainContainer.Controls.Add(root)
        root.BringToFront()

        BuildLayout(root)
        RenderCatalog()
        RenderCart()
    End Sub

    Private Shared Sub LoadPaymentMethods()
        ' Only active methods reach the till. Behaviour (cash vs reference) and
        ' the note come from the record via PaymentMethods, which falls back to
        ' name-guessing on an un-migrated database.
        _payMethodList = PaymentMethods.LoadAll(activeOnly:=True)
        _payMethods.Clear()
        For Each m In _payMethodList
            _payMethods(m.Name) = m.MethodId
        Next
    End Sub

    Private Shared Sub LoadProducts()
        _allProducts = New List(Of ProductInfo)
        Try
            Using conn As MySqlConnection = Db.GetConnection()
                conn.Open()
                Dim sql As String =
                    "SELECT p.product_id, p.name, p.sku, p.paint_type, p.size_label, p.color_hex, p.image_path, " &
                    "       p.unit_price, p.stock_qty, c.name AS category_name " &
                    "FROM products p JOIN categories c ON c.category_id = p.category_id " &
                    "WHERE p.is_active = 1 ORDER BY c.name, p.name"
                Using cmd As New MySqlCommand(sql, conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim paintType = If(rdr.IsDBNull(rdr.GetOrdinal("paint_type")), "", rdr.GetString("paint_type"))
                            Dim sizeLabel = If(rdr.IsDBNull(rdr.GetOrdinal("size_label")), "", rdr.GetString("size_label"))
                            Dim colorHex = If(rdr.IsDBNull(rdr.GetOrdinal("color_hex")), "", rdr.GetString("color_hex"))
                            Dim imagePath = If(rdr.IsDBNull(rdr.GetOrdinal("image_path")), "", rdr.GetString("image_path"))
                            Dim catName = rdr.GetString("category_name")
                            Dim sub_ As String = catName
                            If paintType <> "" AndAlso sizeLabel <> "" Then
                                sub_ = paintType & " . " & sizeLabel
                            ElseIf sizeLabel <> "" Then
                                sub_ = sizeLabel
                            ElseIf paintType <> "" Then
                                sub_ = paintType
                            End If
                            _allProducts.Add(New ProductInfo With {
                                .Id = rdr.GetInt32("product_id"),
                                .Name = rdr.GetString("name"),
                                .Sku = If(rdr.IsDBNull(rdr.GetOrdinal("sku")), "", rdr.GetString("sku")),
                                .Subtitle = sub_,
                                .Category = catName,
                                .UnitPrice = rdr.GetDecimal("unit_price"),
                                .Stock = rdr.GetInt32("stock_qty"),
                                .ImagePath = imagePath,
                                .Swatch = ParseSwatchColor(colorHex, catName)})
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ' image_path may be missing on older databases.
            AppModal.Show("Could not load products:" & Environment.NewLine & ErrorLog.ForUser(ex) &
                          Environment.NewLine & Environment.NewLine &
                          "If the error mentions 'image_path', run:" & Environment.NewLine &
                          "ALTER TABLE products ADD COLUMN image_path VARCHAR(255) DEFAULT NULL AFTER color_hex;",
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' Keep cart lines consistent with the freshly loaded catalog (price/stock can
    ' change, products can be deactivated). Drop cart lines no longer sellable.
    Private Shared Sub SyncCartWithCatalog()
        If _cart Is Nothing Then _cart = New Dictionary(Of Integer, CartLine)
        Dim byId = _allProducts.ToDictionary(Function(p) p.Id)
        For Each pid In _cart.Keys.ToList()
            If byId.ContainsKey(pid) Then
                Dim p = byId(pid)
                _cart(pid).UnitPrice = p.UnitPrice
                _cart(pid).Stock = p.Stock
                _cart(pid).Name = p.Name
                If _cart(pid).Qty > p.Stock Then _cart(pid).Qty = Math.Max(0, p.Stock)
                If _cart(pid).Qty <= 0 Then _cart.Remove(pid)
            Else
                _cart.Remove(pid)   ' product deactivated/removed
            End If
        Next
    End Sub

    ' =========================================================================
    '  LAYOUT
    ' =========================================================================
    Private Shared Sub BuildLayout(host As Panel)
        ' Catalog card (left) and cart card (right), then the pay row and the
        ' action row. The cashier's name and the live clock are in the shell's
        ' top bar, so this screen has no header strip of its own: on a 768 px
        ' screen that is one more product row in view.
        Dim pad As Integer = Theme.Dense(Theme.S4, Theme.S3)
        Dim inset As Integer = Card.Inset
        Dim outer As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear,
            .ColumnCount = 1, .RowCount = 3,
            .Padding = New Padding(Math.Max(0, pad - inset), Math.Max(0, pad - inset),
                                   Math.Max(0, pad - inset), pad),
            .Margin = New Padding(0)}
        outer.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))                         ' catalog + cart
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.PosPayH + Theme.S2))      ' payment
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.PosActionH + Theme.S2))   ' actions
        outer.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        host.Controls.Add(outer)

        ' The cards keep Card.Inset round their shape for the shadow, so the
        ' button rows are inset by the same amount to line up with them.
        Dim content = BuildContentArea() : content.Dock = DockStyle.Fill : content.Margin = New Padding(0)
        Dim payBar = BuildPaymentBar() : payBar.Dock = DockStyle.Fill : payBar.Margin = New Padding(inset, Theme.S2, inset, 0)
        Dim actBar = BuildActionBar() : actBar.Dock = DockStyle.Fill : actBar.Margin = New Padding(inset, Theme.S2, inset, 0)

        outer.Controls.Add(content, 0, 0)
        outer.Controls.Add(payBar, 0, 1)
        outer.Controls.Add(actBar, 0, 2)
    End Sub

    ' ── Quota badge updater ───────────────────────────────────────────────────
    Friend Shared Sub UpdateQuotaBadge()
        If _quotaBadge Is Nothing OrElse _quotaBadge.IsDisposed Then Return
        If Session.UserQuota <= 0 Then
            _quotaBadge.Visible = False
            LayoutCartBadges()
            Return
        End If

        ' Get current shift total from DB
        Dim shiftTotal As Decimal = 0
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                ' Net of refunds, the same figure as the Home "target" tile.
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(" & ReceiptDocs.NetSaleSql & "),0) FROM sales s " &
                    "WHERE s.shift_id=@sid AND s.status IN ('Completed','Partially Refunded')", conn)
                    cmd.Parameters.AddWithValue("@sid", Session.ShiftId)
                    shiftTotal = CDec(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("UpdateQuotaBadge error", ex)
            Return
        End Try

        ' Shown once the shift target is reached, as good news. (It used to say
        ' "Overtime" in red every time; the "Quota met" branch could never show.)
        _quotaBadge.Text = "Quota met"
        _quotaBadge.BadgeTone = Tone.Success
        _quotaBadge.Visible = shiftTotal >= Session.UserQuota
        LayoutCartBadges()
    End Sub

    ' Live status in the cart header, right-aligned: the open shift (with a
    ' breathing dot) and, once reached, the quota badge.
    Private Shared Sub LayoutCartBadges()
        If _cartCard Is Nothing OrElse _cartCard.IsDisposed Then Return
        Dim s As Rectangle = _cartCard.Shape
        Dim x As Integer = s.Right - Theme.CardPad
        For Each b As StatusBadge In {_shiftBadge, _quotaBadge}
            If b Is Nothing OrElse b.IsDisposed OrElse Not b.Visible Then Continue For
            x -= b.Width
            b.Location = New Point(x, s.Y + (_cartCard.HeaderHeight - b.Height) \ 2)
            x -= Theme.S2
        Next
    End Sub

    Private Shared Function BuildContentArea() As Control
        Dim split As New TableLayoutPanel With {
        .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1,
        .BackColor = Theme.Clear,
        .Margin = New Padding(0), .Padding = New Padding(0)}
        split.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 60.0F))
        split.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 40.0F))
        split.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        ' The two cards' shadow insets already leave a gap between them.
        Dim left = BuildCatalogCard() : left.Dock = DockStyle.Fill : left.Margin = New Padding(0)
        Dim right = BuildCartCard() : right.Dock = DockStyle.Fill : right.Margin = New Padding(0)

        split.Controls.Add(left, 0, 0)
        split.Controls.Add(right, 1, 0)
        Return split
    End Function

    ' =========================================================================
    '  LEFT: CATALOG CARD
    ' =========================================================================
    Private Shared Function BuildCatalogCard() As Control
        Dim card As New Card With {.Dock = DockStyle.Fill, .Title = "Product catalog", .Subtitle = " "}
        _catalogCard = card

        Dim layout As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 3,
            .BackColor = Theme.N0, .Margin = New Padding(0), .Padding = New Padding(0),
            .CellBorderStyle = TableLayoutPanelCellBorderStyle.None}
        layout.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.ControlH + Theme.S3))  ' search + category
        layout.RowStyles.Add(New RowStyle(SizeType.Absolute, 1))                           ' divider
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))                       ' list

        ' Search (left) and category (right) share one row.
        Dim filterRow As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0, .Margin = New Padding(0)}

        ' The placeholder is a system cue banner (it stays visible while the box
        ' is focused and empty), so the box only ever holds the real query and
        ' _searchText can simply follow it.
        Dim search As New AppTextBox With {.Glyph = Icons.Search, .Placeholder = "Search by name or SKU   (F3)"}
        search.Height = Theme.ControlH + 4
        _txtSearch = search.Field
        Dim txtSearch As TextBox = _txtSearch
        txtSearch.Font = Theme.Regular(10.5F)

        If _searchDebounce Is Nothing Then
            _searchDebounce = New Timer With {.Interval = 180}
            AddHandler _searchDebounce.Tick,
                Sub()
                    _searchDebounce.Stop()
                    RenderCatalog()
                End Sub
        End If
        ' Rebuilding the list on every keystroke made typing stutter on a large
        ' catalog; the debounce renders once the typing pauses.
        AddHandler txtSearch.TextChanged,
            Sub()
                _searchText = txtSearch.Text.Trim()
                _searchDebounce.Stop()
                _searchDebounce.Start()
            End Sub
        ' Enter renders immediately -- a barcode scanner sends its terminator at
        ' speed and should not wait out the debounce window.
        AddHandler txtSearch.KeyDown,
            Sub(s2 As Object, ke As KeyEventArgs)
                If ke.KeyCode = Keys.Enter Then
                    ke.SuppressKeyPress = True
                    _searchDebounce.Stop()
                    _searchText = txtSearch.Text.Trim()
                    RenderCatalog()
                End If
            End Sub

        ' Category filter. Filled from the categories table, so a category the
        ' admin adds shows up here without a code change.
        Dim cats As New List(Of String) From {ALL_CATEGORIES}
        cats.AddRange(LoadCategoryNames())
        Dim selIdx As Integer = cats.IndexOf(_activeCategory)
        If selIdx < 0 Then selIdx = 0
        _activeCategory = cats(selIdx)
        Dim catW As Integer = Theme.Dense(210, 180)
        Dim cboCat As Panel = AppSelect.Create(cats, catW, selIdx,
            Sub(i As Integer)
                If i < 0 OrElse i >= cats.Count Then Return
                _activeCategory = cats(i)
                RenderCatalog()
            End Sub)

        filterRow.Controls.Add(search)
        filterRow.Controls.Add(cboCat)
        AddHandler filterRow.Resize,
            Sub()
                cboCat.Location = New Point(filterRow.Width - cboCat.Width, (Theme.ControlH - cboCat.Height) \ 2)
                search.SetBounds(0, 0, Math.Max(120, cboCat.Left - Theme.S3), Theme.ControlH + 4)
            End Sub

        Dim divider As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.RowDivider, .Margin = New Padding(0)}

        ' List
        Dim listHost As New FlowLayoutPanel With {
            .Dock = DockStyle.Fill, .FlowDirection = FlowDirection.TopDown, .WrapContents = False,
            .AutoScroll = True, .BackColor = Theme.N0, .Margin = New Padding(0), .Padding = New Padding(0)}
        AddHandler listHost.Resize,
            Sub()
                For Each c As Control In listHost.Controls
                    c.Width = listHost.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4
                Next
            End Sub
        _catalogHost = listHost

        layout.Controls.Add(filterRow, 0, 0)
        layout.Controls.Add(divider, 0, 1)
        layout.Controls.Add(listHost, 0, 2)
        card.Controls.Add(layout)
        Return card
    End Function

    ' =========================================================================
    '  CATALOG RENDER + ROWS
    ' =========================================================================
    Private Shared Sub RenderCatalog()
        If _catalogHost Is Nothing Then Return
        _catalogHost.SuspendLayout()
        _catalogHost.Controls.Clear()

        Dim q As String = If(_searchText, "").ToLower()
        Dim shown As Integer = 0
        Dim n As Integer = 1
        For Each p In _allProducts
            If _activeCategory <> ALL_CATEGORIES AndAlso
               Not String.Equals(p.Category, _activeCategory, StringComparison.OrdinalIgnoreCase) Then Continue For
            ' SKU is matched as well as the name so a scanned or typed barcode
            ' finds the item -- searching name-only made the scanner useless.
            If q <> "" AndAlso Not (p.Name.ToLower().Contains(q) OrElse
                                    p.Subtitle.ToLower().Contains(q) OrElse
                                    If(p.Sku, "").ToLower().Contains(q)) Then Continue For
            _catalogHost.Controls.Add(CreateCatalogRow(p, n))
            n += 1 : shown += 1
        Next

        If shown = 0 Then
            Dim empty = If(_allProducts.Count = 0,
                EmptyState.Create("No products yet", "Products added on the Item List appear here.", Icons.Box),
                EmptyState.Create("No products found", "Try another name, SKU or category.", Icons.Search))
            empty.Height = Math.Max(160, _catalogHost.ClientSize.Height - 8)
            empty.Margin = New Padding(0)
            _catalogHost.Controls.Add(empty)
        End If

        ' width fix
        For Each c As Control In _catalogHost.Controls
            c.Width = _catalogHost.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4
        Next
        If _catalogCard IsNot Nothing AndAlso Not _catalogCard.IsDisposed Then
            Dim total As Integer = _allProducts.Count
            _catalogCard.Subtitle = If(shown = total,
                Plural(total, "product"),
                shown.ToString("N0") & " of " & Plural(total, "product"))
        End If
        _catalogHost.ResumeLayout()
    End Sub

    Private Shared Function Plural(n As Integer, word As String) As String
        Return n.ToString("N0") & " " & word & If(n = 1, "", "s")
    End Function

    Private Shared Function CreateCatalogRow(p As ProductInfo, rowNum As Integer) As Panel
        Dim outOfStock As Boolean = (p.Stock <= 0)
        Dim h As Integer = Theme.RowHTall
        Dim row As New Panel With {
            .Height = h, .Width = 700, .Margin = New Padding(0),
            .BackColor = Theme.N0, .Cursor = If(outOfStock, Cursors.Default, Cursors.Hand)}
        TableStyle.AttachDivider(row)

        ' Media chip: colour for paint, photo for everything else.
        Dim chip As Integer = Theme.Dense(36, 32)
        Dim media As Panel = BuildMediaChip(p, chip, outOfStock)
        media.Location = New Point(Theme.S2, (h - chip) \ 2)
        Dim textX As Integer = media.Right + Theme.S3

        Dim lblName As New Label With {
            .Text = p.Name, .Font = Theme.Semibold(10),
            .ForeColor = If(outOfStock, Theme.N500, Theme.N900), .AutoSize = False,
            .BackColor = Theme.Clear, .TextAlign = ContentAlignment.BottomLeft,
            .AutoEllipsis = True, .UseMnemonic = False}
        ' The SKU is searchable, so it is shown on the row too; omitted when the
        ' product has none.
        Dim parts As New List(Of String)
        If Not String.IsNullOrEmpty(p.Subtitle) Then parts.Add(p.Subtitle.Replace(" . ", " · "))
        If Not String.IsNullOrEmpty(p.Sku) Then parts.Add(p.Sku)
        If Not outOfStock Then parts.Add(Fmt.Qty(p.Stock) & " in stock")
        Dim lblSub As New Label With {
            .Text = String.Join("  ·  ", parts), .Font = Theme.FontSmall,
            .ForeColor = If(outOfStock, Theme.N400, Theme.N500), .AutoSize = False,
            .BackColor = Theme.Clear, .TextAlign = ContentAlignment.TopLeft,
            .AutoEllipsis = True, .UseMnemonic = False}

        Dim lblPrice As New Label With {
            .Text = Fmt.Peso(p.UnitPrice), .Font = Theme.Semibold(10),
            .ForeColor = If(outOfStock, Theme.N500, Theme.N900), .AutoSize = False,
            .TextAlign = ContentAlignment.MiddleRight, .BackColor = Theme.Clear}

        ' Add button, or the out-of-stock badge in the same slot.
        Dim action As Control
        If outOfStock Then
            action = New StatusBadge With {.Text = "Out of stock"}
        Else
            Dim addBtn = AppButton.Create("Add", ButtonVariant.Secondary, Icons.Add, Nothing, AppButtonSize.Sm)
            addBtn.Width = addBtn.PreferredWidth()
            ' Never takes focus: the caret stays in the search box, so the next
            ' barcode scan still lands there.
            ScreenHost.MakeNavButton(addBtn)
            Tips.Set(addBtn, "Add " & p.Name & " to the cart")
            action = addBtn
            Dim addNow As Action = Sub() AddToCart(p.Id)
            AddHandler addBtn.Click, Sub() addNow()
            AddHandler row.Click, Sub() addNow()
            AddHandler lblName.Click, Sub() addNow()
            AddHandler lblSub.Click, Sub() addNow()
            AddHandler lblPrice.Click, Sub() addNow()
            AddHandler media.Click, Sub() addNow()
        End If

        row.Controls.AddRange({media, lblName, lblSub, lblPrice, action})
        If Not outOfStock Then TableStyle.AttachRowHover(row)

        Const SLOT As Integer = 100   ' fits "Out of stock" and the Add button
        AddHandler row.Resize,
            Sub()
                Dim slotX As Integer = row.Width - Theme.S3 - SLOT
                action.Location = New Point(slotX + SLOT - action.Width, (row.Height - action.Height) \ 2)
                Dim priceW As Integer = 100
                lblPrice.SetBounds(slotX - Theme.S3 - priceW, 0, priceW, row.Height)
                Dim tw As Integer = Math.Max(40, lblPrice.Left - Theme.S3 - textX)
                lblName.SetBounds(textX, 0, tw, row.Height \ 2)
                lblSub.SetBounds(textX, row.Height \ 2 + 2, tw, row.Height \ 2 - 2)
            End Sub
        Return row
    End Function

    Private Shared Sub AddToCart(pid As Integer)
        Dim p = _allProducts.FirstOrDefault(Function(x) x.Id = pid)
        If p Is Nothing Then Return
        If p.Stock <= 0 Then Return   ' blocked (UI already shows it greyed)

        If _cart.ContainsKey(pid) Then
            If _cart(pid).Qty < p.Stock Then
                _cart(pid).Qty += 1
            Else
                ' At the stock cap: say so instead of ignoring the scan.
                WarnStockCap(p.Name, p.Stock)
                Return
            End If
        Else
            _cart(pid) = New CartLine With {.ProductId = pid, .Name = p.Name,
                .UnitPrice = p.UnitPrice, .Qty = 1, .Stock = p.Stock}
        End If
        ' The line just added (or bumped) washes in brand colour and fades back,
        ' so the cashier sees where the scan went.
        _flashPid = pid
        RenderCart()
    End Sub

    ' =========================================================================
    '  RIGHT: CART CARD
    ' =========================================================================
    Private Shared Function BuildCartCard() As Control
        Dim card As New Card With {.Dock = DockStyle.Fill, .Title = "Cart", .Subtitle = " "}
        _cartCard = card

        Dim statH As Integer = Theme.Dense(24, 21)
        Dim totalH As Integer = Theme.Dense(56, 46)
        Dim layout As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 3,
            .BackColor = Theme.N0, .Margin = New Padding(0), .Padding = New Padding(0),
            .CellBorderStyle = TableLayoutPanelCellBorderStyle.None}
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        layout.RowStyles.Add(New RowStyle(SizeType.Absolute, 1))
        layout.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.S2 + statH * 5 + Theme.S2 + totalH))

        ' Cart list
        Dim listHost As New FlowLayoutPanel With {
            .Dock = DockStyle.Fill, .FlowDirection = FlowDirection.TopDown, .WrapContents = False,
            .AutoScroll = True, .BackColor = Theme.N0, .Margin = New Padding(0), .Padding = New Padding(0)}
        AddHandler listHost.Resize,
            Sub()
                Dim availW = listHost.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4
                For Each c As Control In listHost.Controls
                    c.Width = availW
                Next
            End Sub
        _cartHost = listHost

        Dim divider As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.RowDivider, .Margin = New Padding(0)}

        ' Summary
        Dim sgrid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 6, .BackColor = Theme.N0,
            .Margin = New Padding(0), .Padding = New Padding(0, Theme.S2, 0, 0)}
        sgrid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        sgrid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        For i = 0 To 4
            sgrid.RowStyles.Add(New RowStyle(SizeType.Absolute, statH))
        Next
        sgrid.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        _lblItems = MakeStat(sgrid, 0, "Items", "0")
        _lblSubtotal = MakeStat(sgrid, 1, "Subtotal", Fmt.Peso(0D))
        _lblDiscount = MakeStat(sgrid, 2, "Discount", Fmt.Peso(0D))
        ' VATable sales (the pre-VAT figure) sits right above the VAT it carries.
        _lblVatable = MakeStat(sgrid, 3, "VATable Sales", Fmt.Peso(0D))
        _lblVat = MakeStat(sgrid, 4, StoreSettings.VatLabel, Fmt.Peso(0D))

        ' The total is the figure the customer asks for, so it is the largest
        ' type on the screen, on a soft brand band.
        Dim totalBand As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0, .Margin = New Padding(0, Theme.S2, 0, 0)}
        AddHandler totalBand.Paint,
            Sub(s, e)
                Surface.HighQuality(e.Graphics)
                Dim r As New Rectangle(0, 0, totalBand.Width - 1, totalBand.Height - 1)
                If r.Width <= 0 OrElse r.Height <= 0 Then Return
                Surface.Fill(e.Graphics, r, Theme.RadiusMd, Theme.Brand50)
            End Sub
        Dim lblTotL As New Label With {.Text = "Total", .Dock = DockStyle.Left, .Width = 90,
            .TextAlign = ContentAlignment.MiddleLeft, .Font = Theme.Semibold(11),
            .ForeColor = Theme.Brand800, .BackColor = Theme.Clear, .Padding = New Padding(Theme.S3, 0, 0, 0)}
        _lblGrandTotal = New Label With {.Text = Fmt.Peso(0D), .Dock = DockStyle.Fill,
            .TextAlign = ContentAlignment.MiddleRight, .Font = Theme.Bold(Theme.Dense(20, 17)),
            .ForeColor = Theme.Brand800, .BackColor = Theme.Clear, .Padding = New Padding(0, 0, Theme.S3, 0),
            .UseMnemonic = False}
        totalBand.Controls.Add(_lblGrandTotal)
        totalBand.Controls.Add(lblTotL)
        sgrid.SetColumnSpan(totalBand, 2)
        sgrid.Controls.Add(totalBand, 0, 5)

        layout.Controls.Add(listHost, 0, 0)
        layout.Controls.Add(divider, 0, 1)
        layout.Controls.Add(sgrid, 0, 2)
        card.Controls.Add(layout)

        ' Header badges (added after the layout so they sit above it).
        _shiftBadge = New StatusBadge With {.Text = "Open shift", .Visible = Session.ShiftId > 0}
        Tips.Set(_shiftBadge, "Your shift is open. Sales are recorded against it.")
        _quotaBadge = New StatusBadge With {.Text = "Quota met", .Visible = False}
        card.Controls.Add(_shiftBadge)
        card.Controls.Add(_quotaBadge)
        _shiftBadge.BringToFront()
        _quotaBadge.BringToFront()
        AddHandler card.Resize, Sub() LayoutCartBadges()
        UpdateQuotaBadge()
        LayoutCartBadges()
        Return card
    End Function

    Private Shared Function MakeStat(grid As TableLayoutPanel, row As Integer, label As String, value As String) As Label
        Dim l As New Label With {.Text = label, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .Font = Theme.FontBody, .ForeColor = Theme.N600, .BackColor = Theme.Clear, .Margin = New Padding(0)}
        Dim v As New Label With {.Text = value, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleRight,
            .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900, .BackColor = Theme.Clear, .Margin = New Padding(0),
            .UseMnemonic = False}
        grid.Controls.Add(l, 0, row)
        grid.Controls.Add(v, 1, row)
        Return v
    End Function

    ' =========================================================================
    '  CART RENDER + ROWS
    ' =========================================================================
    Private Shared Sub RenderCart()
        Dim flashPid As Integer = _flashPid
        _flashPid = 0
        If _cartHost IsNot Nothing Then
            _cartHost.SuspendLayout()
            _cartHost.Controls.Clear()
            Dim flashRow As Control = Nothing
            If _cart.Count = 0 Then
                Dim empty = EmptyState.Create("Cart is empty", "Scan a barcode or click a product to add it.", Icons.Cart)
                empty.Height = Math.Max(140, _cartHost.ClientSize.Height - 8)
                empty.Margin = New Padding(0)
                _cartHost.Controls.Add(empty)
            Else
                For Each kv In _cart
                    Dim r = CreateCartRow(kv.Value)
                    _cartHost.Controls.Add(r)
                    If kv.Key = flashPid Then flashRow = r
                Next
            End If
            For Each c As Control In _cartHost.Controls
                c.Width = _cartHost.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4
            Next
            _cartHost.ResumeLayout()

            If flashRow IsNot Nothing Then
                _cartHost.ScrollControlIntoView(flashRow)
                If Motion.Enabled Then
                    flashRow.BackColor = Theme.Brand100
                    Motion.FadeBack(flashRow, Theme.N0, 600)
                End If
            End If

            If _cartCard IsNot Nothing AndAlso Not _cartCard.IsDisposed Then
                _cartCard.Subtitle = "Register 01  ·  " & Plural(_cart.Count, "product")
            End If
        End If

        ' Summary
        SyncPromoAmount()
        Dim items As Integer = 0
        Dim subtotal As Decimal = 0
        For Each kv In _cart
            items += kv.Value.Qty
            subtotal += kv.Value.Qty * kv.Value.UnitPrice
        Next
        ' One helper computes what the customer owes for every screen, so the
        ' cart summary, the payment prompt, the committed sale and the receipt
        ' cannot drift apart. It also applies the Senior/PWD VAT exemption.
        Dim t = StoreSettings.ComputeSaleTotals(subtotal, _discountAmount, _discountType)
        Dim disc As Decimal = t.discount
        Dim vat As Decimal = t.vat
        Dim grand As Decimal = t.total
        If _lblItems IsNot Nothing Then _lblItems.Text = Fmt.Qty(items)
        If _lblSubtotal IsNot Nothing Then _lblSubtotal.Text = Fmt.Peso(subtotal)
        If _lblDiscount IsNot Nothing Then
            _lblDiscount.Text = If(disc > 0, "−" & Fmt.Peso(disc), Fmt.Peso(0D))
            _lblDiscount.ForeColor = If(disc > 0, Theme.SuccessText, Theme.N900)
        End If
        If _lblVatable IsNot Nothing Then _lblVatable.Text = Fmt.Peso(If(t.vatExempt, 0D, t.netSales))
        If _lblVat IsNot Nothing Then _lblVat.Text = Fmt.Peso(vat)
        If _lblGrandTotal IsNot Nothing Then _lblGrandTotal.Text = Fmt.Peso(grand)

        ' DISCOUNT and payment only mean something with a cart behind them.
        ' Greying them out shows that up front rather than answering a click
        ' with a warning dialog. (Void stays enabled; it says "Cart is empty.")
        Dim hasCart As Boolean = (items > 0)
        If _btnDiscount IsNot Nothing Then _btnDiscount.Enabled = hasCart
        For Each pb In _payButtons
            pb.Enabled = hasCart
        Next
    End Sub

    Private Shared Function CreateCartRow(line As CartLine) As Panel
        Dim h As Integer = Theme.RowHTall
        Dim row As New Panel With {.Height = h, .Width = 360, .Margin = New Padding(0), .BackColor = Theme.N0}
        TableStyle.AttachDivider(row)

        ' Media chip (same source as the catalog/Item List).
        Dim p = _allProducts.FirstOrDefault(Function(x) x.Id = line.ProductId)
        Dim media As Panel = Nothing
        Dim chip As Integer = Theme.Dense(32, 28)
        If p IsNot Nothing Then
            media = BuildMediaChip(p, chip, False)
            media.Cursor = Cursors.Default
            media.Location = New Point(Theme.S2, (h - chip) \ 2)
        End If
        Dim textX As Integer = If(media IsNot Nothing, media.Right + Theme.S3, Theme.S2)

        ' Name, then the unit price; the line total has its own column on the
        ' right (Dec 2026: "unit x qty = total" in one grey line was hard to scan).
        Dim lblName As New Label With {
            .Text = line.Name, .Font = Theme.Semibold(10), .ForeColor = Theme.N900,
            .AutoSize = False, .BackColor = Theme.Clear, .TextAlign = ContentAlignment.BottomLeft,
            .AutoEllipsis = True, .UseMnemonic = False}
        Dim lblUnit As New Label With {
            .Text = Fmt.Peso(line.UnitPrice) & " each",
            .Font = Theme.FontSmall, .ForeColor = Theme.N500, .AutoSize = False,
            .BackColor = Theme.Clear, .TextAlign = ContentAlignment.TopLeft,
            .AutoEllipsis = True, .UseMnemonic = False}
        Dim lblLine As New Label With {
            .Text = Fmt.Peso(line.UnitPrice * line.Qty), .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900,
            .AutoSize = False, .BackColor = Theme.Clear, .TextAlign = ContentAlignment.MiddleRight,
            .UseMnemonic = False}

        ' Stepper pill: − qty +, drawn as ONE control so the two sides match -
        ' the same stroke length, weight and colour for minus and plus (two
        ' icon buttons drew a faint minus beside a bold green plus). Minus fades
        ' only when it cannot be used: the cashier cannot take a line out of
        ' the cart below 1; that is a Void (F6/F8) and needs an Admin. Plus
        ' stays live at the stock cap so SetQty can say why it stops. A panel
        ' never takes focus, so a scan after a click still lands in the search.
        Dim btnH As Integer = Theme.Dense(28, 26)
        Const QTY_W As Integer = 30
        Dim stepPanel As New BufferedPanel With {.Size = New Size(btnH * 2 + QTY_W, btnH), .BackColor = Theme.N0,
                                                 .Cursor = Cursors.Hand}
        Dim canMinus As Boolean = line.Qty > 1
        Dim hotSide As Integer = 0          ' -1 minus, +1 plus, 0 none
        Dim SideAt As Func(Of Integer, Integer) =
            Function(x As Integer) If(x < btnH, -1, If(x >= stepPanel.Width - btnH, 1, 0))
        AddHandler stepPanel.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                Surface.HighQuality(g)
                Dim r As New Rectangle(0, 0, stepPanel.Width - 1, stepPanel.Height - 1)
                Surface.Fill(g, r, btnH \ 2, Theme.N25)
                Surface.Stroke(g, r, btnH \ 2, Theme.N300)
                Dim cy As Single = stepPanel.Height / 2.0F
                Dim arm As Single = 4.5F
                Dim DrawSide As Action(Of Integer, Boolean) =
                    Sub(side As Integer, enabled As Boolean)
                        Dim cx As Single = If(side < 0, btnH / 2.0F + 1, stepPanel.Width - btnH / 2.0F - 1)
                        If hotSide = side AndAlso enabled Then
                            Using hb As New SolidBrush(Theme.N150)
                                g.FillEllipse(hb, cx - btnH / 2.0F + 3, 3, btnH - 6, btnH - 6)
                            End Using
                        End If
                        Using pen As New Pen(If(enabled, Theme.N700, Theme.N300), 1.6F)
                            pen.StartCap = LineCap.Round : pen.EndCap = LineCap.Round
                            g.DrawLine(pen, cx - arm, cy, cx + arm, cy)
                            If side > 0 Then g.DrawLine(pen, cx, cy - arm, cx, cy + arm)
                        End Using
                    End Sub
                DrawSide(-1, canMinus)
                DrawSide(1, True)
                TextRenderer.DrawText(g, line.Qty.ToString(), Theme.Semibold(10),
                    New Rectangle(btnH, 0, QTY_W, stepPanel.Height), Theme.N900,
                    TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPrefix)
            End Sub
        AddHandler stepPanel.MouseMove,
            Sub(s, e)
                Dim side As Integer = SideAt(e.X)
                If side <> hotSide Then
                    hotSide = side
                    stepPanel.Cursor = If(side = 0 OrElse (side < 0 AndAlso Not canMinus), Cursors.Default, Cursors.Hand)
                    stepPanel.Invalidate()
                End If
            End Sub
        AddHandler stepPanel.MouseLeave,
            Sub()
                hotSide = 0
                stepPanel.Invalidate()
            End Sub
        AddHandler stepPanel.MouseClick,
            Sub(s, e)
                Dim side As Integer = SideAt(e.X)
                If side < 0 AndAlso canMinus Then SetQty(line.ProductId, line.Qty - 1)
                If side > 0 Then SetQty(line.ProductId, line.Qty + 1)
            End Sub
        Tips.Set(stepPanel, If(line.Qty >= line.Stock, "Only " & line.Stock & " in stock", "− one less   + one more"))

        If media IsNot Nothing Then row.Controls.Add(media)
        row.Controls.AddRange({lblName, lblUnit, stepPanel, lblLine})

        Dim DoLayout As Action =
            Sub()
                Dim lineW As Integer = Math.Max(76, TextRenderer.MeasureText(lblLine.Text, lblLine.Font).Width + 4)
                Dim lineX = row.Width - Theme.S2 - lineW
                lblLine.SetBounds(lineX, 0, lineW, row.Height)
                Dim stepX = lineX - Theme.S3 - stepPanel.Width
                Dim tw = Math.Max(40, stepX - textX - Theme.S2)
                lblName.SetBounds(textX, 0, tw, row.Height \ 2)
                lblUnit.SetBounds(textX, row.Height \ 2 + 2, tw, row.Height \ 2 - 2)
                stepPanel.Location = New Point(stepX, (row.Height - stepPanel.Height) \ 2)
            End Sub

        AddHandler row.Resize, Sub() DoLayout()
        AddHandler row.HandleCreated, Sub() DoLayout()

        Return row
    End Function

    Private Shared Sub SetQty(pid As Integer, newQty As Integer)
        If Not _cart.ContainsKey(pid) Then Return
        Dim line = _cart(pid)
        ' Never below 1: the stepper must not delete a line. Removing one is a
        ' Void (F6/F8), which needs an Admin.
        If newQty < 1 Then newQty = 1
        If newQty > line.Stock Then
            WarnStockCap(line.Name, line.Stock)
            newQty = line.Stock   ' cap at available
        End If
        If newQty = line.Qty Then Return
        line.Qty = newQty
        RenderCart()
    End Sub

    ' A toast rather than a dialog: it does not take focus, so the next
    ' barcode scan still lands in the search box.
    Private Shared Sub WarnStockCap(productName As String, stock As Integer)
        If _mainContainer Is Nothing OrElse _mainContainer.IsDisposed Then Return
        Toast.Warning(_mainContainer, "Only " & stock & " in stock for " & productName & ".")
    End Sub

    Private Shared Function CartSubtotal() As Decimal
        Dim s As Decimal = 0
        For Each kv In _cart
            s += kv.Value.Qty * kv.Value.UnitPrice
        Next
        Return s
    End Function

    ' =========================================================================
    '  MEDIA CHIP + THUMBNAIL HELPERS  (shared by catalog + cart)
    ' =========================================================================
    ' Rounded chip: solid colour for paint, clipped photo for everything else,
    ' tinted initial tile as the universal fallback. Mirrors the Item List.
    Private Shared Function BuildMediaChip(p As ProductInfo, size As Integer, outOfStock As Boolean) As Panel
        Dim box As New Panel With {.Size = New Size(size, size), .BackColor = Theme.Clear,
                                   .Cursor = If(outOfStock, Cursors.Default, Cursors.Hand)}
        Dim img As Image = If(p.IsPaint, Nothing, GetThumb(p.ImagePath, size))
        Dim chipColor As Color = If(outOfStock AndAlso p.IsPaint, Theme.N300, p.Swatch)
        Dim initial As String = If(String.IsNullOrEmpty(p.Name), "?", p.Name.Substring(0, 1).ToUpperInvariant())

        AddHandler box.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim r As New Rectangle(0, 0, size - 1, size - 1)
                If p.IsPaint Then
                    ' A paint is a colour, so it shows as a round swatch with a
                    ' light ring and a soft highlight - a grey square read as a
                    ' missing picture (Dec 2026).
                    Dim dot As New Rectangle(2, 2, size - 5, size - 5)
                    Using br As New SolidBrush(chipColor) : g.FillEllipse(br, dot) : End Using
                    Using br As New SolidBrush(Theme.Alpha(Theme.White, 70))
                        g.FillEllipse(br, New Rectangle(dot.X + dot.Width \ 5, dot.Y + dot.Height \ 6, dot.Width \ 3, dot.Height \ 4))
                    End Using
                    Using pen As New Pen(Theme.Alpha(Theme.Shadow, 70), 1.0F) : g.DrawEllipse(pen, dot) : End Using
                    Using pen As New Pen(Theme.N150, 1.5F) : g.DrawEllipse(pen, New Rectangle(0, 0, size - 1, size - 1)) : End Using
                    Return
                End If
                Using path = Surface.RoundRect(r, Theme.RadiusMd)
                    If img IsNot Nothing Then
                        Dim oldClip = g.Clip
                        g.SetClip(path, CombineMode.Replace)
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic
                        g.DrawImage(img, r)
                        g.Clip = oldClip
                    Else
                        Using br As New SolidBrush(Theme.Brand50) : g.FillPath(br, path) : End Using
                        Dim f As Font = Theme.Bold(CSng(size * 0.4))
                        Using br As New SolidBrush(Theme.Brand700)
                            Dim sz = g.MeasureString(initial, f)
                            g.DrawString(initial, f, br, (size - sz.Width) / 2, (size - sz.Height) / 2)
                        End Using
                    End If
                    Using pen As New Pen(Theme.Alpha(Theme.Shadow, 60), 1.0F) : g.DrawPath(pen, path) : End Using
                End Using
            End Sub
        Return box
    End Function

    ' Decode an image without locking the file, scaled and cached.
    Private Shared Function GetThumb(path As String, maxSize As Integer) As Image
        If String.IsNullOrEmpty(path) Then Return Nothing
        ' image_path may be relative (current) or an absolute path baked to
        ' another machine (older rows); resolve both to something openable.
        path = ImageCache.ToFullPath(path)
        Dim key = path & "|" & maxSize
        If _thumbCache.ContainsKey(key) Then Return _thumbCache(key)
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
                    _thumbCache(key) = bmp
                    Return bmp
                End Using
            End Using
        Catch
            Return Nothing
        End Try
    End Function

    ' =========================================================================
    '  PAYMENT BAR + ACTION BAR
    ' =========================================================================
    Private Shared Function BuildPaymentBar() As Control
        Dim host As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Padding = New Padding(0)}

        ' One button per payment method, built from the payment_methods table
        ' (in method_id order) rather than a fixed three. A method the admin adds
        ' in Store Settings therefore shows up here for the cashier, and a removed
        ' one disappears - the row is not hardcoded (today Cash / E-Wallet / Cheque).
        Dim names As New List(Of String)
        For Each m In _payMethodList
            names.Add(m.Name)
        Next
        If names.Count = 0 Then
            ' No active methods configured: keep the till usable with a single
            ' Cash button, matching the old default, rather than an empty bar.
            names = New List(Of String) From {"Cash"}
        End If

        Dim count As Integer = names.Count
        Dim layout As New TableLayoutPanel With {.Dock = DockStyle.Fill, .RowCount = 1,
        .ColumnCount = count, .BackColor = Theme.Clear, .Margin = New Padding(0), .Padding = New Padding(0)}
        For i = 0 To count - 1
            layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F / count))
        Next
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        For i = 0 To count - 1
            Dim nm As String = names(i)
            Dim leftMargin As Integer = If(i = 0, 0, Theme.S2)
            layout.Controls.Add(MakePayBtn(nm, leftMargin), i, 0)
        Next

        host.Controls.Add(layout)
        Return host
    End Function

    ' The first method is the Primary button and carries the F9 key cap (F9
    ' takes payment with it); the others are Secondary, so one action leads.
    Private Shared Function MakePayBtn(dbName As String, leftMargin As Integer) As Button
        Dim isFirst As Boolean = (_payButtons.Count = 0)
        Dim btn As New AppButton With {
            .Text = dbName, .ButtonSize = AppButtonSize.PosPay,
            .Kind = If(isFirst, ButtonVariant.Primary, ButtonVariant.Secondary),
            .KeyHint = If(isFirst, "F9", ""),
            .Dock = DockStyle.Fill, .Margin = New Padding(leftMargin, 0, 0, 0)}
        Tips.Set(btn, "Take payment by " & dbName & If(isFirst, "  (F9)", ""))
        _payButtons.Add(btn)
        AddHandler btn.Click,
            Sub()
                If _cart.Count = 0 Then
                    AppModal.Show("Add at least one item to the cart before taking payment.",
                        "Empty Cart", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                    Return
                End If
                Dim mid As Integer = 0
                If Not _payMethods.TryGetValue(dbName, mid) OrElse mid = 0 Then
                    AppModal.Show("Payment method """ & dbName & """ was not found in the database.",
                        "Configuration Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
                    Return
                End If
                _payMethodId = mid : _payMethodName = dbName

                Dim subtotal As Decimal = CartSubtotal()
                ' Same helper the cart summary used, so the amount charged is
                ' exactly the amount the cashier just showed the customer.
                Dim payTotals = StoreSettings.ComputeSaleTotals(subtotal, _discountAmount, _discountType)
                Dim disc As Decimal = payTotals.discount
                Dim grand As Decimal = payTotals.total

                ' Checked here, before any money is asked for: the cart may have
                ' shrunk since the discount was approved (or a held sale brought
                ' a big discount back), and a sale cannot be refused once paid.
                If Not EnsurePromoApproved(_discountType, _discountPct, _discountOccasion) Then Return

                ' A Senior/PWD sale is only claimable with the cardholder's name
                ' and ID. They can be missing on a held sale brought back, so
                ' stop here rather than print a receipt with blank details.
                If payTotals.vatExempt AndAlso (_discountIdNo.Trim() = "" OrElse _discountIdName.Trim() = "") Then
                    AppModal.Show("This " & _discountType & " sale needs the cardholder's name and ID number." &
                                  Environment.NewLine & "Press Discount (F2) to enter them, then take payment.",
                                  "Details Required", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                    Return
                End If

                ' Per-method capture: cash needs the amount tendered (-> change);
                ' everything else needs a reference number (no change given).
                Dim tendered As Decimal = grand
                Dim changeDue As Decimal = 0
                Dim refNo As String = ""

                ' Cash vs reference now comes from the method's TYPE, not its
                ' name: a method typed 'Cash' asks for the amount tendered and
                ' gives change, everything else asks for a reference number. This
                ' fixes 'GCash' - whose name contains 'cash' - being wrongly
                ' treated as physical cash. On an un-migrated database the type
                ' falls back to the (gcash-aware) name guess inside PaymentMethods.
                Dim payMethod = FindPayMethod(dbName)
                Dim payIsCash As Boolean = payMethod IsNot Nothing AndAlso payMethod.IsCash
                Dim payIsCheque As Boolean = payMethod IsNot Nothing AndAlso payMethod.IsCheque
                ' Reference methods (E-Wallet: GCash, Maya, ...) take digits only.
                ' Card used to be the free-text exception; the store stopped
                ' taking cards in Dec 2026 (migrations.sql section 27).
                Dim payDigitsRef As Boolean = Not payIsCash AndAlso Not payIsCheque
                _chequeAccountName = ""
                If payIsCheque Then
                    ' Cheque: the account it is drawn on and its number. The
                    ' number goes in reference_no like any other reference.
                    Dim chq As ChequePromptModal.Result = ChequePromptModal.Show(dbName, grand)
                    If chq Is Nothing Then Return   ' cashier cancelled
                    refNo = chq.ChequeNo
                    _chequeAccountName = chq.AccountName
                ElseIf payIsCash Then
                    Do
                        ' Starts EMPTY: pre-filling the total let a cashier press
                        ' Enter without counting what the customer handed over.
                        Dim entry As String = PaymentPromptModal.Show("Cash", grand, PaymentPromptModal.FieldKind.AmountTendered, "")
                        If entry Is Nothing Then Return   ' cashier cancelled
                        Dim parsed As Decimal
                        If entry.Trim() = "" Then
                            AppModal.Show("Please enter the amount tendered.",
                                "Amount Required", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                        ElseIf Not Decimal.TryParse(entry.Trim(), parsed) Then
                            AppModal.Show("Please enter a valid amount (numbers only).",
                                "Invalid Amount", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                        ElseIf parsed < grand Then
                            AppModal.Show(String.Format("Amount tendered (P {0:N2}) is less than the total (P {1:N2}).",
                                parsed, grand), "Insufficient Amount", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                        Else
                            tendered = parsed
                            changeDue = parsed - grand
                            Exit Do
                        End If
                    Loop
                Else
                    Do
                        Dim entry As String = PaymentPromptModal.Show(dbName, grand, PaymentPromptModal.FieldKind.ReferenceNumber, "",
                                                                      digitsOnly:=payDigitsRef)
                        If entry Is Nothing Then Return   ' cashier cancelled
                        If entry.Trim().Length = 0 Then
                            AppModal.Show("A reference number is required for " & dbName & " payments.",
                                "Reference Required", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                        ElseIf payDigitsRef AndAlso Not PaymentPromptModal.IsValidDigitRef(entry.Trim()) Then
                            AppModal.Show("The " & dbName & " reference number must be " &
                                PaymentPromptModal.RefMinDigits & " to " & PaymentPromptModal.RefMaxDigits &
                                " digits, numbers only.",
                                "Invalid Reference", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                        Else
                            refNo = entry.Trim()
                            Exit Do
                        End If
                    Loop
                End If

                If ConfirmSaleModal.Show(dbName, grand, tendered, changeDue, refNo, _chequeAccountName) Then
                    CompleteSale(grand, tendered, changeDue, refNo)
                End If
            End Sub
        Return btn
    End Function

    Private Shared Function BuildActionBar() As Control
        Dim host As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Padding = New Padding(0)}
        ' Two equal halves, so the remaining actions fill the bar with no gaps.
        Dim layout As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1,
            .BackColor = Theme.Clear, .Margin = New Padding(0), .Padding = New Padding(0)}
        For i = 0 To 1
            layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        Next
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        ' Every action shows its key cap, so the shortcuts are learnt by use.
        Dim btnVoid = MakeActionBtn("Void", ButtonVariant.DangerGhost, Icons.Cancel, "F6", 0,
                                    "Remove an item from the cart; needs Admin approval  (F6 or F8)")
        Dim btnDiscount = MakeActionBtn("Discount", ButtonVariant.Secondary, Icons.Tag, "F2", Theme.S2,
                                        "Apply a discount to this sale  (F2)")
        _btnDiscount = btnDiscount
        AddHandler btnVoid.Click, Sub() VoidSale()
        AddHandler btnDiscount.Click, Sub() ApplyDiscount()
        layout.Controls.Add(btnVoid, 0, 0)
        layout.Controls.Add(btnDiscount, 1, 0)
        host.Controls.Add(layout)
        Return host
    End Function

    Private Shared Function MakeActionBtn(text As String, kind As ButtonVariant, glyph As String, key As String,
                                          leftMargin As Integer, tip As String) As AppButton
        Dim btn As New AppButton With {
            .Text = text, .Kind = kind, .Glyph = glyph, .KeyHint = key, .ButtonSize = AppButtonSize.PosAction,
            .Dock = DockStyle.Fill, .Margin = New Padding(leftMargin, 0, 0, 0)}
        Tips.Set(btn, tip)
        Return btn
    End Function

    ' =========================================================================
    '  PAINT + COLOUR HELPERS
    ' =========================================================================
    Private Shared Function ParseSwatchColor(hex As String, category As String) As Color
        If Not String.IsNullOrWhiteSpace(hex) Then
            Try
                Dim clean = hex.Trim().TrimStart("#"c)
                If clean.Length = 6 Then
                    Return Theme.FromRgb(
                        Convert.ToInt32(clean.Substring(0, 2), 16),
                        Convert.ToInt32(clean.Substring(2, 2), 16),
                        Convert.ToInt32(clean.Substring(4, 2), 16))
                End If
            Catch
            End Try
        End If
        Select Case category.Trim().ToLower()
            Case "paint", "paints" : Return Theme.InfoBorder
            Case "tools", "tool" : Return Theme.N350
            Case "thinner", "thinners", "solvent", "solvents" : Return Theme.WarningBorder
            Case "accessories", "accessory" : Return Theme.Brand200
            Case Else : Return Theme.N300
        End Select
    End Function

    ' Every category in the categories table, for the catalog dropdown.
    Private Shared Function LoadCategoryNames() As List(Of String)
        Dim names As New List(Of String)
        Try
            Using conn As MySqlConnection = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand("SELECT name FROM categories ORDER BY name", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            names.Add(rdr.GetString(0))
                        End While
                    End Using
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.WarnUser("TransactionPanelBuilder.LoadCategoryNames", swallowed)
            ' Without the list the dropdown still offers "All categories", so
            ' the till keeps selling.
        End Try
        Return names
    End Function

    ' Normalises spelling variants ("Paints", "tool") - used to decide which
    ' products draw as a colour swatch.
    Private Shared Function MapToTabCategory(dbCategory As String) As String
        Select Case dbCategory.Trim().ToLower()
            Case "paint", "paints" : Return "Paint"
            Case "tools", "tool" : Return "Tools"
            Case "thinner", "thinners", "solvent", "solvents" : Return "Thinner"
            Case "accessories", "accessory" : Return "Accessories"
            Case Else : Return dbCategory
        End Select
    End Function

    ' =========================================================================
    '  COMPLETE SALE (one DB transaction) -> then clears the cart
    ' =========================================================================
    Private Shared Sub CompleteSale(grandTotal As Decimal,
                                    amountTendered As Decimal,
                                    changeDue As Decimal,
                                    referenceNo As String)
        If Not Permissions.Require(Permissions.SellItems, "complete a sale") Then Return
        Dim items As New List(Of (pid As Integer, pname As String, qty As Integer, price As Decimal, lineTotal As Decimal))
        For Each kv In _cart
            If kv.Value.Qty > 0 Then
                items.Add((kv.Value.ProductId, kv.Value.Name, kv.Value.Qty, kv.Value.UnitPrice, kv.Value.Qty * kv.Value.UnitPrice))
            End If
        Next
        If items.Count = 0 Then
            AppModal.Show("No valid items in the cart.", "Cannot Complete Sale", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        Dim saleNo As String = DocNumber.Generate("TXN-")
        Dim subtotal As Decimal = 0
        For Each it In items : subtotal += it.lineTotal : Next

        ' Same helper the cart and the payment prompt used. On a Senior/PWD sale
        ' it strips VAT before the statutory 20%, so what is recorded matches
        ' what was charged and no output VAT is booked against an exempt sale.
        Dim saleTotals = StoreSettings.ComputeSaleTotals(subtotal, _discountAmount, _discountType)
        Dim discount As Decimal = saleTotals.discount
        ' The customer agreed to grandTotal at the confirmation dialog and, for
        ' cash, the change was computed from it. That figure is therefore the
        ' authoritative one to store -- recomputing here instead would let the
        ' recorded sale drift from what was actually collected if the cart or
        ' the VAT settings changed between confirming and committing.
        Dim total As Decimal = grandTotal

        ' A mismatch means the cart moved under the cashier after they confirmed;
        ' abandon rather than charge one amount and record another.
        If Math.Abs(total - saleTotals.total) > 0.01D Then
            AppModal.Show("The cart changed while the payment was being confirmed." & Environment.NewLine &
                          "The sale was not completed. Please review the cart and try again.",
                          "Sale Not Completed", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        ' A sale with no shift is recorded with shift_id NULL, which means the
        ' cash it brought in belongs to no drawer: it never appears in any
        ' shift's CASH SALES, so that drawer reconciles against money it cannot
        ' see and reads short by the amount of the sale. It used to happen
        ' silently. POS_STAFF opens a shift on load, so reaching here without
        ' one means that failed -- worth stopping for, because the alternative
        ' is an unreconcilable sale nobody notices until the drawer is counted.
        If Session.ShiftId <= 0 Then
            If AppModal.Show(
                "No cash shift is open, so this sale cannot be tied to a drawer." & Environment.NewLine & Environment.NewLine &
                "Its cash will not appear in any shift's takings and the drawer will read short by " &
                "₱ " & total.ToString("N2") & " when counted." & Environment.NewLine & Environment.NewLine &
                "Complete the sale anyway?",
                "No Open Shift", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) <> DialogResult.Yes Then
                Return
            End If
        End If

        ' Set once the sale row exists; the receipt is loaded back by it.
        Dim saleId As Long = 0
        Try
            Using conn As MySqlConnection = Db.GetConnection()
                conn.Open()
                Using txn As MySqlTransaction = conn.BeginTransaction()
                    Try
                        For Each item In items
                            Using cmd As New MySqlCommand("SELECT stock_qty FROM products WHERE product_id = @pid FOR UPDATE", conn, txn)
                                cmd.Parameters.AddWithValue("@pid", item.pid)
                                Dim avail As Integer = Convert.ToInt32(cmd.ExecuteScalar())
                                If avail < item.qty Then
                                    Throw New Exception(String.Format("Insufficient stock for '{0}'.  Available: {1}, Requested: {2}.", item.pname, avail, item.qty))
                                End If
                            End Using
                        Next

                        Dim withCheque As Boolean = _chequeAccountName <> "" AndAlso PaymentMethods.SupportsCheque()
                        ' Senior/PWD cardholder kept on the sale itself (section 24),
                        ' not only on the paper receipt.
                        Dim withExempt As Boolean = saleTotals.vatExempt AndAlso PaymentMethods.SupportsExemptHolder()
                        ' Promo occasion and percent (section 25).
                        Dim withPromo As Boolean = _discountType = "Promo" AndAlso discount > 0 AndAlso SupportsPromoDetails()
                        Using cmd As New MySqlCommand(
                            "INSERT INTO sales (sale_no, user_id, shift_id, method_id, sale_datetime, status, discount_type, " &
                            "subtotal, discount_amount, vat_amount, total, amount_tendered, change_due, reference_no" &
                            If(withCheque, ", cheque_account_name", "") &
                            If(withExempt, ", exempt_holder_name, exempt_id_no", "") &
                            If(withPromo, ", discount_occasion, discount_pct", "") & ") " &
                        "VALUES (@sno, @uid, @sid, @mid, NOW(), 'Completed', @dtype, @sub, @disc, @vat, @total, @tendered, @change, @ref" &
                            If(withCheque, ", @chqacct", "") &
                            If(withExempt, ", @exname, @exid", "") &
                            If(withPromo, ", @occasion, @pct", "") & ")", conn, txn)
                            If withCheque Then cmd.Parameters.AddWithValue("@chqacct", _chequeAccountName)
                            If withPromo Then
                                cmd.Parameters.AddWithValue("@occasion", Left(_discountOccasion, 100))
                                cmd.Parameters.AddWithValue("@pct", _discountPct)
                            End If
                            If withExempt Then
                                cmd.Parameters.AddWithValue("@exname", Left(_discountIdName, 120))
                                cmd.Parameters.AddWithValue("@exid", Left(_discountIdNo, 60))
                            End If
                            cmd.Parameters.AddWithValue("@sno", saleNo)
                            cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                            cmd.Parameters.AddWithValue("@sid", If(Session.ShiftId > 0, CType(Session.ShiftId, Object), CType(DBNull.Value, Object)))
                            cmd.Parameters.AddWithValue("@mid", _payMethodId)
                            cmd.Parameters.AddWithValue("@dtype", _discountType)
                            cmd.Parameters.AddWithValue("@sub", subtotal)
                            cmd.Parameters.AddWithValue("@disc", discount)
                            ' Straight from the shared helper: it already reports 0 on a
                            ' VAT-exempt Senior/PWD sale and derives VAT from the NET
                            ' amount otherwise (computing it from `total` under exclusive
                            ' pricing would report VAT on top of VAT).
                            cmd.Parameters.AddWithValue("@vat", saleTotals.vat)
                            cmd.Parameters.AddWithValue("@total", total)
                            cmd.Parameters.AddWithValue("@tendered", amountTendered)
                            cmd.Parameters.AddWithValue("@change", changeDue)
                            cmd.Parameters.AddWithValue("@ref",
                                If(String.IsNullOrEmpty(referenceNo), CType(DBNull.Value, Object), CType(referenceNo, Object)))
                            cmd.ExecuteNonQuery()
                        End Using

                        Using cmd As New MySqlCommand("SELECT LAST_INSERT_ID()", conn, txn)
                            saleId = Convert.ToInt64(cmd.ExecuteScalar())
                        End Using

                        For Each item In items
                            Using cmd As New MySqlCommand(
                                "INSERT INTO sale_items (sale_id, product_id, formula_id, description, qty, unit_price, unit_cost, line_total) " &
                                "SELECT @sid, @pid, NULL, @desc, @qty, @price, COALESCE(p.cost_price, 0), @ltotal " &
                                "FROM products p WHERE p.product_id = @pid", conn, txn)
                                cmd.Parameters.AddWithValue("@sid", saleId)
                                cmd.Parameters.AddWithValue("@pid", item.pid)
                                cmd.Parameters.AddWithValue("@desc", item.pname)
                                cmd.Parameters.AddWithValue("@qty", item.qty)
                                cmd.Parameters.AddWithValue("@price", item.price)
                                cmd.Parameters.AddWithValue("@ltotal", item.lineTotal)
                                cmd.ExecuteNonQuery()
                            End Using
                            Using cmd As New MySqlCommand(
                                "INSERT INTO stock_movements (product_id, user_id, movement_type, qty_change, created_at) " &
                                "VALUES (@pid, @uid, 'Sale', @qc, NOW())", conn, txn)
                                cmd.Parameters.AddWithValue("@pid", item.pid)
                                cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                                cmd.Parameters.AddWithValue("@qc", -item.qty)
                                cmd.ExecuteNonQuery()
                            End Using
                            Using cmd As New MySqlCommand("UPDATE products SET stock_qty = stock_qty - @qty WHERE product_id = @pid", conn, txn)
                                cmd.Parameters.AddWithValue("@qty", item.qty)
                                cmd.Parameters.AddWithValue("@pid", item.pid)
                                cmd.ExecuteNonQuery()
                            End Using
                        Next

                        txn.Commit()
                        UpdateQuotaBadge()

                    Catch ex As Exception
                        txn.Rollback()
                        Throw
                    End Try
                End Using
            End Using

            ' ── Post-commit: snapshot, UI, print ──────────────────────────
            ' These run OUTSIDE the transaction so a UI/print error can
            ' never trigger a Rollback on an already-committed transaction.
            ' Money changed hands: the audit trail records it. Logged after the
            ' commit so a rolled-back sale never appears as one that happened.
            ActivityLog.Record("SALE_COMPLETE", "sale", Nothing,
                saleNo & " — " & items.Count.ToString() &
                If(items.Count = 1, " item, ", " items, ") &
                ChrW(8369) & total.ToString("N2") &
                " via " & _payMethodName)

            _chequeAccountName = ""

            SaleCompleteModal.Show(_payMethodName, saleNo, items.Count, total)
            PrintReceipt(saleId)

            ' Fresh cart for the next customer
            _cart = New Dictionary(Of Integer, CartLine)
            ClearDiscount()
            LoadTransaction(_mainContainer)

        Catch ex As Exception
            AppModal.Show("The sale could not be completed:" & Environment.NewLine & Environment.NewLine & ErrorLog.ForUser(ex),
                "Sale Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' =========================================================================
    '  KEYBOARD SHORTCUTS
    '
    '  A till is a keyboard-first tool: a cashier with a queue should not have
    '  to find a button with the mouse to take payment. Called from the POS
    '  form ProcessCmdKey, which sees the key before any focused control does.
    '
    '  Returns True when the key was consumed, so the form can stop it there.
    ' =========================================================================
    Friend Shared Function HandleShortcut(keyData As Keys) As Boolean
        ' Only act while the transaction screen is actually the one on show --
        ' otherwise F6 would void a sale from the Returns or Cash tab.
        If _mainContainer Is Nothing OrElse _mainContainer.IsDisposed Then Return False
        If _cartHost Is Nothing OrElse _cartHost.IsDisposed Then Return False

        Select Case keyData
            Case Keys.F2
                ' Discount. Disabled with an empty cart, same as the button.
                If _btnDiscount IsNot Nothing AndAlso _btnDiscount.Enabled Then ApplyDiscount()
                Return True

            Case Keys.F3
                If _txtSearch IsNot Nothing AndAlso Not _txtSearch.IsDisposed Then
                    _txtSearch.Focus()
                    _txtSearch.SelectAll()
                End If
                Return True

            Case Keys.F6, Keys.F8
                ' F8 is a second Void key (owner decision, Dec 2026). Void only
                ' removes a line from the current cart, and only with Admin
                ' approval -- the shortcut opens the dialog, never voids outright.
                ' (F4 Hold, F5 Retrieve and F7 Reprint were removed Dec 2026.)
                VoidSale()
                Return True

            Case Keys.F9
                ' Take payment with the first available method. With several
                ' enabled the cashier still picks, so F9 is a fast path for the
                ' common single-method till rather than a blind charge.
                For Each pb In _payButtons
                    If pb.Enabled Then
                        pb.PerformClick()
                        Exit For
                    End If
                Next
                Return True

            Case Keys.Escape
                ' Clear the search filter rather than the cart: Escape wiping a
                ' part-built order would be a destructive surprise.
                If _txtSearch IsNot Nothing AndAlso Not _txtSearch.IsDisposed AndAlso _searchText <> "" Then
                    _txtSearch.Text = ""
                    _searchText = ""
                    RenderCatalog()
                    Return True
                End If
                Return False
        End Select

        Return False
    End Function
    ' =========================================================================
    '  DISCOUNT
    ' =========================================================================
    ' Promo only (Dec 2026): the cashier gives a percent and the occasion it
    ' is for. Senior/PWD and flat-peso amounts are no longer offered here;
    ' older Senior/PWD sales keep their records and receipt lines.
    Private Shared Sub ApplyDiscount()
        If Not Permissions.Require(Permissions.ApplyDiscount, "apply a discount") Then Return
        Dim subtotal As Decimal = CartSubtotal()
        If subtotal <= 0 Then
            AppModal.Show("Add items to the cart before applying a discount.", "Nothing to Discount", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        Dim r = PromptDiscount(subtotal)
        If Not r.ok Then Return
        If r.pct <= 0 Then
            ' 0% or "Remove discount": the sale goes back to full price.
            ClearDiscount()
            RenderCart()
            Return
        End If
        ' Over the limit needs an Admin before it touches the cart; cancelling
        ' leaves the previous discount exactly as it was.
        If Not EnsurePromoApproved("Promo", r.pct, r.occasion) Then Return
        Dim approvedPct As Decimal = _promoApprovedPct
        ClearDiscount()              ' also drops any old cardholder details
        _promoApprovedPct = approvedPct
        _discountType = "Promo"
        _discountPct = r.pct
        _discountOccasion = r.occasion
        SyncPromoAmount()
        RenderCart()
    End Sub

    ' A cashier may give up to StoreSettings.PromoApprovalPct percent on their
    ' own; more needs an Admin's password. Asked when the discount is applied
    ' AND again when payment starts. The percent is what is approved, so adding
    ' or removing items afterwards does not ask again.
    ' Returns False when an Admin was needed and did not approve.
    Private Shared Function EnsurePromoApproved(dtype As String, pct As Decimal,
                                                Optional occasion As String = "") As Boolean
        If dtype <> "Promo" OrElse pct <= StoreSettings.PromoApprovalPct Then Return True
        If _promoApprovedPct > 0 AndAlso pct <= _promoApprovedPct Then Return True

        Dim subtotal As Decimal = CartSubtotal()
        Dim amount As Decimal = Decimal.Round(subtotal * pct / 100D, 2)
        Dim approval = AdminApprovalModal.Show("Approve Discount",
            pct.ToString("0.##") & "% off (₱" & amount.ToString("N2") & " of a ₱" & subtotal.ToString("N2") & " cart)" &
            If(occasion <> "", " for " & occasion, "") & ". Over " &
            StoreSettings.PromoApprovalPct.ToString("0") & "% needs an Admin.",
            "Approve discount")
        If approval Is Nothing Then Return False

        _promoApprovedPct = pct
        Dim logLine As String = pct.ToString("0.##") & "% (P" & amount.ToString("N2") & ") on a P" &
            subtotal.ToString("N2") & " cart" & If(occasion <> "", " | Occasion: " & occasion, "") &
            " | Reason: " & approval.Reason & " | Approved by: " & approval.AdminName
        If logLine.Length > 255 Then logLine = logLine.Substring(0, 255)
        ActivityLog.Record("DISCOUNT_APPROVED", "sale", Nothing, logLine)
        Return True
    End Function

    Private Const OccasionMaxLen As Integer = 100   ' sales.discount_occasion

    ' Returns ok=False on Cancel. pct = 0 means "no discount".
    Private Shared Function PromptDiscount(subtotal As Decimal) As (ok As Boolean, pct As Decimal, occasion As String)
        Dim inv = Globalization.CultureInfo.InvariantCulture
        Dim dlg As New DialogShell("Apply Promo Discount", 400, Tone.Brand, Icons.Tag,
                                   "Subtotal " & Fmt.Peso(subtotal))
        Using f As Form = dlg.Form
            Dim bw As Integer = dlg.BodyWidth
            Dim hasPromo As Boolean = _discountType = "Promo" AndAlso _discountPct > 0

            Dim txtOcc As New AppTextBox With {.Label = "Occasion / Event", .Location = New Point(0, 0),
                .Width = bw, .MaxLength = OccasionMaxLen, .Placeholder = "e.g. Anniversary Sale"}
            Dim txtPct As New AppTextBox With {.Label = "Discount %", .Location = New Point(0, txtOcc.Bottom),
                .Width = 160, .MaxLength = 6,
                .Helper = "0 to 100, up to 2 decimals. Over " & StoreSettings.PromoApprovalPct.ToString("0") & "% needs an Admin."}
            Dim lblPreview As New Label With {.Location = New Point(0, txtPct.Bottom + Theme.S1), .AutoSize = False,
                .Size = New Size(bw, 24), .Font = Theme.Semibold(11), .ForeColor = Theme.Brand700,
                .BackColor = Theme.Clear, .TextAlign = ContentAlignment.MiddleLeft, .Text = "Discount:  " & Fmt.Peso(0D)}

            ' Numbers only, at most one point and two decimals -- typed or pasted.
            ' Anything else is refused as it happens, so the field can only ever
            ' hold something like 10, 12.5 or 7.25.
            Dim pctPattern As New System.Text.RegularExpressions.Regex("^\d{0,3}(\.\d{0,2})?$")
            AddHandler txtPct.Field.KeyPress,
                Sub(s As Object, e As KeyPressEventArgs)
                    If Char.IsControl(e.KeyChar) Then Return
                    If (e.KeyChar >= "0"c AndAlso e.KeyChar <= "9"c) OrElse e.KeyChar = "."c Then Return
                    e.Handled = True
                End Sub
            Dim lastGood As String = ""
            Dim busy As Boolean = False
            Dim parsePct = Function(text As String) As Decimal?
                               Dim v As Decimal
                               If text.Trim() = "" OrElse text.Trim() = "." Then Return Nothing
                               If Not Decimal.TryParse(text.Trim(), Globalization.NumberStyles.AllowDecimalPoint, inv, v) Then Return Nothing
                               Return v
                           End Function
            Dim upd As Action =
                Sub()
                    Dim v = parsePct(txtPct.Text)
                    Dim amt As Decimal = 0
                    If v.HasValue AndAlso v.Value >= 0 AndAlso v.Value <= 100 Then
                        amt = Decimal.Round(subtotal * v.Value / 100D, 2)
                    End If
                    lblPreview.Text = "Discount:  " & Fmt.Peso(amt)
                End Sub
            AddHandler txtPct.TextChanged,
                Sub()
                    If busy Then Return
                    If Not pctPattern.IsMatch(txtPct.Text) Then
                        busy = True
                        txtPct.Text = lastGood
                        txtPct.Field.SelectionStart = txtPct.Text.Length
                        busy = False
                        txtPct.ErrorText = "Numbers only, up to 2 decimals."
                        Return
                    End If
                    lastGood = txtPct.Text
                    txtPct.ErrorText = ""
                    upd()
                End Sub
            AddHandler txtOcc.TextChanged, Sub() txtOcc.ErrorText = ""

            dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
            Dim removed As Boolean = False
            If hasPromo Then
                Dim btnRemove = dlg.AddButton("Remove discount", ButtonVariant.Secondary)
                AddHandler btnRemove.Click,
                    Sub()
                        removed = True
                        f.DialogResult = DialogResult.OK
                        f.Close()
                    End Sub
            End If
            Dim btnOk = dlg.AddButton("Apply", ButtonVariant.Primary)

            Dim finalPct As Decimal = 0
            Dim finalOcc As String = ""
            AddHandler btnOk.Click,
                Sub()
                    Dim v = parsePct(txtPct.Text)
                    If Not v.HasValue Then
                        txtPct.ErrorText = "Enter the discount percent (0 to 100)."
                        txtPct.Field.Focus()
                        Return
                    End If
                    If v.Value < 0 OrElse v.Value > 100 Then
                        txtPct.ErrorText = "The percent must be from 0 to 100."
                        txtPct.Field.Focus()
                        Return
                    End If
                    Dim occ As String = txtOcc.Text.Trim()
                    If v.Value > 0 AndAlso occ = "" Then
                        txtOcc.ErrorText = "Enter the occasion or event for this promo."
                        txtOcc.Field.Focus()
                        Return
                    End If
                    finalPct = Decimal.Round(v.Value, 2)
                    finalOcc = occ
                    f.DialogResult = DialogResult.OK
                    f.Close()
                End Sub

            dlg.Body.Controls.AddRange({txtOcc, txtPct, lblPreview})
            dlg.Finish(lblPreview.Bottom)

            ' Reopening shows what was saved: the percent and the occasion.
            If hasPromo Then
                txtOcc.Text = _discountOccasion
                txtPct.Text = _discountPct.ToString("0.##", inv)
            End If
            upd()
            AddHandler f.Shown, Sub() If txtOcc.Text = "" Then txtOcc.Field.Focus() Else txtPct.Field.Focus()

            If f.ShowDialog() <> DialogResult.OK Then Return (False, 0D, "")
            If removed Then Return (True, 0D, "")
            Return (True, finalPct, finalOcc)
        End Using
    End Function

    ' =========================================================================
    '  VOID (current cart only)
    ' =========================================================================
    ' Void takes one line, or the whole cart ("All items (cancel sale)"), out
    ' of the sale being rung up, and only once an Admin types their own
    ' username and password and a reason. The stepper cannot go below 1, so
    ' this is the only way anything leaves the cart before payment.
    ' Voiding a past sale is no longer done from the cashier side (Dec 2026).
    ' The 'Voided' sale status stays in the database: older records carry it
    ' and the Admin and Accountant screens still read it.
    Private Const VoidAllId As Long = -1   ' picker id for "All items"; product ids are > 0

    Private Shared Sub VoidSale()
        If Not Permissions.Require(Permissions.VoidSale, "void a sale") Then Return
        If _cart.Count = 0 Then
            AppModal.Show("Cart is empty.", "Nothing to Void", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If

        Dim choices As New List(Of (id As Long, text As String))
        choices.Add((VoidAllId, "All items (cancel sale)"))
        For Each ln In _cart.Values
            choices.Add((CLng(ln.ProductId),
                         ln.Name & "   × " & ln.Qty & "   ₱" & (ln.UnitPrice * ln.Qty).ToString("N2")))
        Next
        ' PromptPickSale returns 0 when cancelled.
        Dim pickedId As Long = PromptPickSale("Void Cart Item", choices,
            "Choose the item to remove, or All items, then press Continue (or double-click it).")
        If pickedId = 0 Then Return

        If pickedId = VoidAllId Then
            VoidWholeCart()
            Return
        End If

        Dim pid As Integer = CInt(pickedId)
        If Not _cart.ContainsKey(pid) Then Return

        Dim line = _cart(pid)
        Dim lineTotal As Decimal = line.UnitPrice * line.Qty
        Dim approval = AdminApprovalModal.Show("Void Cart Item",
            line.Name & " × " & line.Qty & " (₱" & lineTotal.ToString("N2") & ") will be removed from this cart. " &
            "An Admin must approve this.", "Approve void")
        If approval Is Nothing Then Return
        If Not _cart.ContainsKey(pid) Then Return

        _cart.Remove(pid)

        ' Same log action as a sale void, so it shows (flagged) in the Admin
        ' activity log. No sale exists yet, so there is no sale id to attach.
        Dim logLine As String = "Cart item voided before payment: " & line.Name & " × " & line.Qty &
            " — " & ChrW(8369) & lineTotal.ToString("N2") &
            " | Reason: " & approval.Reason & " | Approved by: " & approval.AdminName
        If logLine.Length > 255 Then logLine = logLine.Substring(0, 255)
        ActivityLog.Record("SALE_VOID", "sale", Nothing, logLine)

        RenderCart()
        Toast.Success(_mainContainer, line.Name & " was removed from the cart.")
    End Sub

    ' "All items (cancel sale)": one Admin approval, the whole cart cleared,
    ' one SALE_VOID log line covering every item.
    Private Shared Sub VoidWholeCart()
        Dim lines = _cart.Values.ToList()
        Dim itemCount As Integer = lines.Sum(Function(l) l.Qty)
        Dim totals = StoreSettings.ComputeSaleTotals(CartSubtotal(), _discountAmount, _discountType)

        Dim approval = AdminApprovalModal.Show("Cancel Sale",
            "All " & Plural(lines.Count, "product") & " (" & Plural(itemCount, "item") & ", ₱" &
            totals.total.ToString("N2") & ") will be removed and this sale cancelled. An Admin must approve this.",
            "Approve void")
        If approval Is Nothing Then Return
        If _cart.Count = 0 Then Return

        ' Head first (total, reason, Admin), items last: activity_logs.details
        ' is VARCHAR(255), so only the item list is cut if the cart is long.
        Dim head As String = "Sale cancelled before payment (all items) — Total " & ChrW(8369) &
            totals.total.ToString("N2") & " | Reason: " & approval.Reason &
            " | Approved by: " & approval.AdminName & " | Items: "
        Dim itemList As String = String.Join("; ", lines.Select(Function(l) l.Name & " × " & l.Qty))
        Dim logLine As String = head & itemList
        If logLine.Length > 255 Then logLine = logLine.Substring(0, 254) & "…"
        ActivityLog.Record("SALE_VOID", "sale", Nothing, logLine)

        _cart = New Dictionary(Of Integer, CartLine)
        ' A cancelled sale's discount (and any Senior/PWD cardholder) must not
        ' carry over to the next customer.
        ClearDiscount()
        RenderCart()
        Toast.Success(_mainContainer, "Sale cancelled. The cart is empty.")
    End Sub

    Private Shared Function PromptPickSale(title As String, items As List(Of (id As Long, text As String)),
                                           Optional hint As String = "Choose a sale, then press Continue (or double-click it).") As Long
        Dim isVoid As Boolean = title.IndexOf("Void", StringComparison.OrdinalIgnoreCase) >= 0
        ' Wide enough for the longest line, so no sale is cut off.
        Dim longest As Integer = 0
        For Each it In items
            longest = Math.Max(longest, TextRenderer.MeasureText(it.text, Theme.Mono(9.5F)).Width)
        Next
        Dim dlgW As Integer = Math.Min(860, Math.Max(480, longest + Theme.S3 * 2 + SystemInformation.VerticalScrollBarWidth + ModalFrame.Pad * 2 + 8))
        Dim dlg As New DialogShell(title, dlgW, If(isVoid, Tone.Danger, Tone.Brand),
                                   If(isVoid, Icons.Cancel, Icons.History),
                                   hint)
        Using f As Form = dlg.Form
            ' Rows are owner-drawn in the table style; the text keeps its
            ' monospaced columns so the figures line up.
            Dim frame As New Panel With {.Location = New Point(0, 0), .Size = New Size(dlg.BodyWidth, 264),
                                         .BackColor = Theme.N0, .Padding = New Padding(1)}
            AddHandler frame.Paint,
                Sub(s2, e2)
                    Using pen As New Pen(Theme.N200)
                        e2.Graphics.DrawRectangle(pen, 0, 0, frame.Width - 1, frame.Height - 1)
                    End Using
                End Sub
            Dim lst As New ListBox With {.Dock = DockStyle.Fill, .Font = Theme.Mono(9.5F),
                .BorderStyle = BorderStyle.None, .DrawMode = DrawMode.OwnerDrawFixed,
                .ItemHeight = Theme.RowH, .IntegralHeight = False, .BackColor = Theme.N0}
            AddHandler lst.DrawItem,
                Sub(s2, e2)
                    If e2.Index < 0 Then Return
                    Dim r = e2.Bounds
                    Dim sel As Boolean = (e2.State And DrawItemState.Selected) = DrawItemState.Selected
                    Using br As New SolidBrush(If(sel, Theme.Brand50, Theme.N0))
                        e2.Graphics.FillRectangle(br, r)
                    End Using
                    If sel Then
                        Using br As New SolidBrush(Theme.Brand600)
                            e2.Graphics.FillRectangle(br, r.X, r.Y, 3, r.Height)
                        End Using
                    End If
                    Using pen As New Pen(Theme.N150)
                        e2.Graphics.DrawLine(pen, r.X, r.Bottom - 1, r.Right, r.Bottom - 1)
                    End Using
                    TextRenderer.DrawText(e2.Graphics, CStr(lst.Items(e2.Index)), lst.Font,
                        New Rectangle(r.X + Theme.S3, r.Y, r.Width - Theme.S3 * 2, r.Height),
                        If(sel, Theme.Brand800, Theme.N800), Surface.TextLeft)
                End Sub
            For Each it In items : lst.Items.Add(it.text) : Next
            If lst.Items.Count > 0 Then lst.SelectedIndex = 0
            frame.Controls.Add(lst)
            dlg.Body.Controls.Add(frame)
            dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
            dlg.AddButton("Continue", ButtonVariant.Primary, DialogResult.OK)
            dlg.Finish(frame.Height)
            AddHandler lst.DoubleClick, Sub() f.DialogResult = DialogResult.OK
            If f.ShowDialog() <> DialogResult.OK OrElse lst.SelectedIndex < 0 Then Return 0
            Return items(lst.SelectedIndex).id
        End Using
    End Function

    ' =========================================================================
    '  PRINT RECEIPT
    ' =========================================================================
    ' One receipt layout for the whole app (ReceiptDocs): the sale is read back
    ' from the database by id, so the receipt shows exactly what was saved.
    Private Shared Sub PrintReceipt(saleId As Long)
        If saleId <= 0 Then Return
        ReceiptDocs.ShowSaleReceipt(saleId)
    End Sub

End Class