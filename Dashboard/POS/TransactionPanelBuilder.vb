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
    ' The Promo discount an Admin has approved for this cart (see
    ' EnsurePromoApproved). Valid while the discount is no bigger and the cart
    ' no smaller than when it was approved.
    Private Shared _promoApprovedAmount As Decimal = 0
    Private Shared _promoApprovedSubtotal As Decimal = 0

    ' Drops the discount and everything that belongs to it. Clearing only the
    ' amount and type used to leave the last Senior/PWD cardholder's name and ID
    ' behind, to be printed on a later sale's receipt.
    Private Shared Sub ClearDiscount()
        _discountAmount = 0
        _discountType = "None"
        _discountIdNo = ""
        _discountIdName = ""
        _promoApprovedAmount = 0
        _promoApprovedSubtotal = 0
    End Sub


    ' Summary labels
    Private Shared _lblItems As Label
    Private Shared _lblSubtotal As Label
    ' Cart-dependent actions, disabled while the cart is empty.
    Private Shared _btnDiscount As Button
    ' Held so the F3 shortcut can put the caret in the product search.
    Private Shared _txtSearch As TextBox
    Private Shared _btnHold As Button
    Private Shared ReadOnly _payButtons As New List(Of Button)
    Private Shared _lblDiscount As Label
    Private Shared _lblVat As Label
    Private Shared _lblGrandTotal As Label

    ' Last completed sale snapshot (for PRINT RECEIPT)
    Private Shared _lastSaleNo As String = ""
    Private Shared _lastSaleAt As DateTime = DateTime.MinValue
    Private Shared _lastSalePay As String = ""
    Private Shared _lastSaleSubtotal As Decimal = 0
    Private Shared _lastSaleDiscount As Decimal = 0
    Private Shared _lastSaleVat As Decimal = 0
    ' Receipt breakdown fields. BIR requires a VATable / VAT-exempt split on
    ' the printed receipt, and the cardholder's name and ID number on any
    ' Senior or PWD sale -- a bare 'Discount' line is not a valid record.
    Private Shared _lastSaleNetSales As Decimal = 0
    Private Shared _lastSaleVatExempt As Boolean = False
    Private Shared _lastSaleDiscType As String = "None"
    Private Shared _lastSaleExemptId As String = ""
    Private Shared _lastSaleExemptName As String = ""
    Private Shared _lastSaleTotal As Decimal = 0
    Private Shared _lastSaleTendered As Decimal = 0
    Private Shared _lastSaleChange As Decimal = 0
    Private Shared _lastSaleRef As String = ""
    Private Shared _lastSaleChequeAcct As String = ""
    ' Account name typed at the cheque prompt, carried to CompleteSale.
    Private Shared _chequeAccountName As String = ""
    Private Shared _lastSaleLines As New List(Of (name As String, qty As Integer, price As Decimal, line As Decimal))

    ' =========================================================================
    '  SESSION RESET
    ' =========================================================================
    ' The cart, the discount and the last-sale receipt snapshot are Shared, so
    ' they outlive the form and survive a logout. Without this the next cashier
    ' inherited the previous one's cart, and REPRINT re-issued the previous
    ' cashier's receipt with the NEW cashier's name printed on it.
    Public Shared Sub ResetForNewSession()
        _cart = New Dictionary(Of Integer, CartLine)
        ClearDiscount()
        _searchText = ""
        _activeCategory = ALL_CATEGORIES

        _lastSaleNo = ""
        _lastSaleAt = DateTime.MinValue
        _lastSalePay = ""
        _lastSaleSubtotal = 0
        _lastSaleDiscount = 0
        _lastSaleVat = 0
        _lastSaleNetSales = 0
        _lastSaleVatExempt = False
        _lastSaleDiscType = "None"
        _lastSaleExemptId = ""
        _lastSaleExemptName = ""
        _lastSaleTotal = 0
        _lastSaleTendered = 0
        _lastSaleChange = 0
        _lastSaleRef = ""
        _lastSaleChequeAcct = ""
        _chequeAccountName = ""
        _lastSaleLines.Clear()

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
        _btnDiscount = Nothing : _btnHold = Nothing
        _txtSearch = Nothing
        _payButtons.Clear()
        _lblDiscount = Nothing : _lblVat = Nothing : _lblGrandTotal = Nothing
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
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(total),0) FROM sales " &
                    "WHERE shift_id=@sid AND status IN ('Completed','Partially Refunded')", conn)
                    cmd.Parameters.AddWithValue("@sid", Session.ShiftId)
                    shiftTotal = CDec(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("UpdateQuotaBadge error", ex)
            Return
        End Try

        Dim isOvertime As Boolean = shiftTotal >= Session.UserQuota
        _quotaBadge.Text = If(isOvertime, "Overtime", "Quota met")
        _quotaBadge.BadgeTone = If(isOvertime, Tone.Danger, Tone.Success)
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
                Return ' at stock cap — silently ignore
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
        layout.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.S2 + statH * 4 + Theme.S2 + totalH))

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
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 5, .BackColor = Theme.N0,
            .Margin = New Padding(0), .Padding = New Padding(0, Theme.S2, 0, 0)}
        sgrid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        sgrid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        For i = 0 To 3
            sgrid.RowStyles.Add(New RowStyle(SizeType.Absolute, statH))
        Next
        sgrid.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        _lblItems = MakeStat(sgrid, 0, "Items", "0")
        _lblSubtotal = MakeStat(sgrid, 1, "Subtotal", Fmt.Peso(0D))
        _lblDiscount = MakeStat(sgrid, 2, "Discount", Fmt.Peso(0D))
        _lblVat = MakeStat(sgrid, 3, StoreSettings.VatLabel, Fmt.Peso(0D))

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
        sgrid.Controls.Add(totalBand, 0, 4)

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
        If _lblVat IsNot Nothing Then _lblVat.Text = Fmt.Peso(vat)
        If _lblGrandTotal IsNot Nothing Then _lblGrandTotal.Text = Fmt.Peso(grand)

        ' HOLD and DISCOUNT only mean something with a cart behind them. Greying
        ' them out shows that up front rather than answering a click with a
        ' warning dialog.
        Dim hasCart As Boolean = (items > 0)
        If _btnDiscount IsNot Nothing Then _btnDiscount.Enabled = hasCart
        If _btnHold IsNot Nothing Then _btnHold.Enabled = hasCart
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

        ' Name, then "unit × qty = line total" under it.
        Dim lblName As New Label With {
            .Text = line.Name, .Font = Theme.Semibold(10), .ForeColor = Theme.N900,
            .AutoSize = False, .BackColor = Theme.Clear, .TextAlign = ContentAlignment.BottomLeft,
            .AutoEllipsis = True, .UseMnemonic = False}
        Dim lblUnit As New Label With {
            .Text = Fmt.Peso(line.UnitPrice) & "  ×  " & line.Qty & "  =  " & Fmt.Peso(line.UnitPrice * line.Qty),
            .Font = Theme.FontSmall, .ForeColor = Theme.N500, .AutoSize = False,
            .BackColor = Theme.Clear, .TextAlign = ContentAlignment.TopLeft,
            .AutoEllipsis = True, .UseMnemonic = False}

        ' Stepper: − qty +. Plus is disabled at the stock cap (SetQty caps it
        ' there anyway; this only shows it).
        Dim btnH As Integer = Theme.Dense(28, 26)
        Dim stepPanel As New Panel With {.Size = New Size(btnH * 2 + 34, btnH), .BackColor = Theme.N0}
        AddHandler stepPanel.Paint,
            Sub(s, e)
                Surface.HighQuality(e.Graphics)
                Dim r As New Rectangle(0, 0, stepPanel.Width - 1, stepPanel.Height - 1)
                Surface.Fill(e.Graphics, r, Theme.RadiusSm, Theme.N0)
                Surface.Stroke(e.Graphics, r, Theme.RadiusSm, Theme.N300)
            End Sub
        Dim btnMinus = AppButton.IconOnly(Icons.Minus, "One less", ButtonVariant.Ghost,
                                          Sub() SetQty(line.ProductId, line.Qty - 1), btnH)
        Dim lblQty As New Label With {
            .Text = line.Qty.ToString(), .Size = New Size(34, btnH), .Location = New Point(btnH, 0),
            .TextAlign = ContentAlignment.MiddleCenter, .Font = Theme.Semibold(10),
            .ForeColor = Theme.N900, .BackColor = Theme.Clear}
        Dim btnPlus = AppButton.IconOnly(Icons.Add, If(line.Qty >= line.Stock, "Only " & line.Stock & " in stock", "One more"),
                                         ButtonVariant.Ghost, Sub() SetQty(line.ProductId, line.Qty + 1), btnH)
        btnMinus.Location = New Point(0, 0)
        btnPlus.Location = New Point(btnH + 34, 0)
        btnPlus.Enabled = line.Qty < line.Stock
        stepPanel.Controls.AddRange({btnMinus, lblQty, btnPlus})

        Dim btnDel = AppButton.IconOnly(Icons.Delete, "Remove from cart", ButtonVariant.DangerGhost,
                                        Sub() RemoveFromCart(line.ProductId), btnH)
        ' Cart buttons never take focus, so a scan after a click still lands in
        ' the search box.
        For Each b As AppButton In {btnMinus, btnPlus, btnDel}
            ScreenHost.MakeNavButton(b)
        Next

        If media IsNot Nothing Then row.Controls.Add(media)
        row.Controls.AddRange({lblName, lblUnit, stepPanel, btnDel})

        Dim DoLayout As Action =
            Sub()
                Dim delX = row.Width - Theme.S2 - btnDel.Width
                Dim stepX = delX - Theme.S2 - stepPanel.Width
                Dim tw = Math.Max(40, stepX - textX - Theme.S2)
                lblName.SetBounds(textX, 0, tw, row.Height \ 2)
                lblUnit.SetBounds(textX, row.Height \ 2 + 2, tw, row.Height \ 2 - 2)
                stepPanel.Location = New Point(stepX, (row.Height - stepPanel.Height) \ 2)
                btnDel.Location = New Point(delX, (row.Height - btnDel.Height) \ 2)
            End Sub

        AddHandler row.Resize, Sub() DoLayout()
        AddHandler row.HandleCreated, Sub() DoLayout()

        Return row
    End Function

    Private Shared Sub SetQty(pid As Integer, newQty As Integer)
        If Not _cart.ContainsKey(pid) Then Return
        Dim line = _cart(pid)
        If newQty <= 0 Then
            _cart.Remove(pid)
        Else
            If newQty > line.Stock Then newQty = line.Stock   ' cap at available
            line.Qty = newQty
        End If
        RenderCart()
    End Sub

    Private Shared Sub RemoveFromCart(pid As Integer)
        If _cart.ContainsKey(pid) Then _cart.Remove(pid)
        RenderCart()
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
                Using path = Surface.RoundRect(r, Theme.RadiusMd)
                    If p.IsPaint Then
                        Using br As New SolidBrush(chipColor) : g.FillPath(br, path) : End Using
                    ElseIf img IsNot Nothing Then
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
        ' one disappears - the row is no longer hardcoded to Cash / Card / E-Wallet.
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
                If Not EnsurePromoApproved(_discountType, subtotal, disc) Then Return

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
                Dim payIsCash As Boolean = False
                Dim payIsCheque As Boolean = False
                For Each pm In _payMethodList
                    If String.Equals(pm.Name, dbName, StringComparison.OrdinalIgnoreCase) Then
                        payIsCash = pm.IsCash
                        payIsCheque = pm.IsCheque
                        Exit For
                    End If
                Next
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
                        Dim entry As String = PaymentPromptModal.Show("Cash", grand, PaymentPromptModal.FieldKind.AmountTendered, grand.ToString("0.00"))
                        If entry Is Nothing Then Return   ' cashier cancelled
                        Dim parsed As Decimal
                        If Not Decimal.TryParse(entry.Trim(), parsed) Then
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
                        Dim entry As String = PaymentPromptModal.Show(dbName, grand, PaymentPromptModal.FieldKind.ReferenceNumber, "")
                        If entry Is Nothing Then Return   ' cashier cancelled
                        If entry.Trim().Length = 0 Then
                            AppModal.Show("A reference number is required for " & dbName & " payments.",
                                "Reference Required", MessageBoxButtons.OK, MessageBoxIcon.Warning)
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
        Dim layout As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 5, .RowCount = 1,
            .BackColor = Theme.Clear, .Margin = New Padding(0), .Padding = New Padding(0)}
        For i = 0 To 4
            layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 20.0F))
        Next
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        ' Every action shows its key cap, so the shortcuts are learnt by use.
        Dim btnVoid = MakeActionBtn("Void", ButtonVariant.DangerGhost, Icons.Cancel, "F6", 0,
                                    "Void a completed sale  (F6 or F8)")
        Dim btnDiscount = MakeActionBtn("Discount", ButtonVariant.Secondary, Icons.Tag, "F2", Theme.S2,
                                        "Apply a discount to this sale  (F2)")
        Dim btnHold = MakeActionBtn("Hold", ButtonVariant.Secondary, Icons.Pause, "F4", Theme.S2,
                                    "Put this sale on hold  (F4)")
        Dim btnRetrieve = MakeActionBtn("Retrieve", ButtonVariant.Secondary, Icons.History, "F5", Theme.S2,
                                        "Bring back a held sale  (F5)")
        Dim btnPrint = MakeActionBtn("Reprint", ButtonVariant.Secondary, Icons.Print, "F7", Theme.S2,
                                     "Reprint the last receipt  (F7)")
        _btnDiscount = btnDiscount
        _btnHold = btnHold
        AddHandler btnVoid.Click, Sub() VoidSale()
        AddHandler btnDiscount.Click, Sub() ApplyDiscount()
        AddHandler btnHold.Click, Sub() HoldSale()
        AddHandler btnRetrieve.Click, Sub() RetrieveSale()
        AddHandler btnPrint.Click, Sub() PrintReceipt()
        layout.Controls.Add(btnVoid, 0, 0)
        layout.Controls.Add(btnDiscount, 1, 0)
        layout.Controls.Add(btnHold, 2, 0)
        layout.Controls.Add(btnRetrieve, 3, 0)
        layout.Controls.Add(btnPrint, 4, 0)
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
                        Using cmd As New MySqlCommand(
                            "INSERT INTO sales (sale_no, user_id, shift_id, method_id, sale_datetime, status, discount_type, " &
                            "subtotal, discount_amount, vat_amount, total, amount_tendered, change_due, reference_no" &
                            If(withCheque, ", cheque_account_name", "") &
                            If(withExempt, ", exempt_holder_name, exempt_id_no", "") & ") " &
                        "VALUES (@sno, @uid, @sid, @mid, NOW(), 'Completed', @dtype, @sub, @disc, @vat, @total, @tendered, @change, @ref" &
                            If(withCheque, ", @chqacct", "") &
                            If(withExempt, ", @exname, @exid", "") & ")", conn, txn)
                            If withCheque Then cmd.Parameters.AddWithValue("@chqacct", _chequeAccountName)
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

                        Dim saleId As Long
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

            _lastSaleNo = saleNo
            _lastSaleAt = DateTime.Now
            _lastSalePay = _payMethodName
            _lastSaleSubtotal = subtotal
            _lastSaleDiscount = discount
            _lastSaleVat = saleTotals.vat
            _lastSaleNetSales = saleTotals.netSales
            _lastSaleVatExempt = saleTotals.vatExempt
            _lastSaleDiscType = _discountType
            _lastSaleExemptId = _discountIdNo
            _lastSaleExemptName = _discountIdName
            _lastSaleTotal = total
            _lastSaleTendered = amountTendered
            _lastSaleChange = changeDue
            _lastSaleRef = referenceNo
            _lastSaleChequeAcct = _chequeAccountName
            _chequeAccountName = ""
            _lastSaleLines = items.Select(Function(it) (it.pname, it.qty, it.price, it.lineTotal)).ToList()

            SaleCompleteModal.Show(_payMethodName, saleNo, items.Count, total)
            PrintReceipt()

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

            Case Keys.F4
                If _btnHold IsNot Nothing AndAlso _btnHold.Enabled Then HoldSale()
                Return True

            Case Keys.F5
                RetrieveSale()
                Return True

            Case Keys.F6, Keys.F8
                ' F8 is a second Void key (owner decision, Dec 2026). Voiding
                ' reverses stock and money, so it keeps its own confirmation
                ' dialog -- the shortcut only opens it, it never voids outright.
                VoidSale()
                Return True

            Case Keys.F7
                PrintReceipt()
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
    Private Shared Sub ApplyDiscount()
        If Not Permissions.Require(Permissions.ApplyDiscount, "apply a discount") Then Return
        Dim subtotal As Decimal = CartSubtotal()
        If subtotal <= 0 Then
            AppModal.Show("Add items to the cart before applying a discount.", "Nothing to Discount", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        Dim r = PromptDiscount(subtotal, _discountType, _discountAmount)
        If Not r.ok Then Return
        ' A big Promo needs an Admin before it touches the cart; cancelling
        ' leaves the previous discount exactly as it was.
        If Not EnsurePromoApproved(r.dtype, subtotal, r.amount) Then Return
        _discountType = r.dtype
        _discountAmount = r.amount
        _discountIdNo = r.idNo
        _discountIdName = r.idName
        RenderCart()
    End Sub

    ' A cashier may give up to StoreSettings.PromoApprovalPct of the cart on
    ' their own; more needs an Admin's password. Asked when the discount is
    ' applied AND again when payment starts, because removing items after a
    ' 10% discount can turn the same peso amount into 50% of what is left.
    ' Returns False when an Admin was needed and did not approve.
    Private Shared Function EnsurePromoApproved(dtype As String, subtotal As Decimal, discount As Decimal) As Boolean
        If Not StoreSettings.PromoNeedsApproval(dtype, discount, subtotal) Then Return True
        If _promoApprovedAmount > 0 AndAlso discount <= _promoApprovedAmount AndAlso
           subtotal >= _promoApprovedSubtotal Then Return True

        Dim pct As Decimal = If(subtotal > 0, Math.Round(discount * 100D / subtotal, 1), 100D)
        Dim approval = AdminApprovalModal.Show("Approve Discount",
            "₱" & discount.ToString("N2") & " off a ₱" & subtotal.ToString("N2") & " cart (" &
            pct.ToString("0.#") & "%). Over " & StoreSettings.PromoApprovalPct.ToString("0") &
            "% needs an Admin.",
            "Approve discount")
        If approval Is Nothing Then Return False

        _promoApprovedAmount = discount
        _promoApprovedSubtotal = subtotal
        Dim logLine As String = "P" & discount.ToString("N2") & " (" & pct.ToString("0.#") & "%) on a P" &
            subtotal.ToString("N2") & " cart | Reason: " & approval.Reason & " | Approved by: " & approval.AdminName
        If logLine.Length > 255 Then logLine = logLine.Substring(0, 255)
        ActivityLog.Record("DISCOUNT_APPROVED", "sale", Nothing, logLine)
        Return True
    End Function

    Private Shared Function PromptDiscount(subtotal As Decimal, currentType As String, currentAmount As Decimal) As (ok As Boolean, dtype As String, amount As Decimal, idNo As String, idName As String)
        Dim dlg As New DialogShell("Apply Discount", 400, Tone.Brand, Icons.Tag,
                                   "Subtotal " & Fmt.Peso(subtotal))
        Using f As Form = dlg.Form
            Dim bw As Integer = dlg.BodyWidth
            Dim colB As Integer = 176
            Dim selType As String = If({"None", "Senior", "PWD", "Promo"}.Contains(currentType), currentType, "None")
            Dim typeItems As New List(Of String) From {"None", "Senior", "PWD", "Promo"}
            Dim lblType = DialogShell.FieldLabel("Discount type", 0, 0)
            Dim onTypePicked As Action(Of Integer) = Nothing
            Dim cboType As Panel = AppSelect.Create(typeItems, 160, typeItems.IndexOf(selType),
                Sub(i As Integer)
                    If i < 0 OrElse i >= typeItems.Count Then Return
                    selType = typeItems(i)
                    If onTypePicked IsNot Nothing Then onTypePicked(i)
                End Sub)
            cboType.Location = New Point(0, 20)
            Dim lblAs = DialogShell.FieldLabel("Amount as", colB, 0)
            Dim rdoPct As New AppRadio With {.Text = "Percent (%)", .Location = New Point(colB, 20 + (Theme.ControlH - 24) \ 2), .Width = 104, .Checked = True}
            Dim rdoFlat As New AppRadio With {.Text = "Flat (" & Fmt.PesoSign & ")", .Location = New Point(colB + 108, rdoPct.Top), .Width = 84}
            Dim txtVal As New AppTextBox With {.Label = "Value", .Location = New Point(0, 20 + Theme.ControlH + Theme.S3), .Width = 160, .Text = "0"}

            ' Senior/PWD capture. RA 9994 and RA 10754 require the cardholder''s
            ' name and ID number on the sale record, so these appear only for
            ' those types and are mandatory before Apply will close the dialog.
            Dim exemptTop As Integer = txtVal.Bottom
            Dim lblExempt As New Label With {
                .Location = New Point(0, exemptTop), .AutoSize = False, .Size = New Size(bw, 36),
                .ForeColor = Theme.InfoText, .BackColor = Theme.InfoBg, .Font = Theme.FontSmall,
                .Padding = New Padding(Theme.S2, 0, Theme.S2, 0), .TextAlign = ContentAlignment.MiddleLeft,
                .Text = "VAT-exempt sale: VAT is removed first, then 20% off the VAT-less base. Rate is fixed by law.", .Visible = False}
            Dim txtIdName As New AppTextBox With {.Label = "Cardholder name", .Location = New Point(0, lblExempt.Bottom + Theme.S2), .Width = bw, .Visible = False}
            Dim txtIdNo As New AppTextBox With {.Label = "Senior / PWD ID no.", .Location = New Point(0, txtIdName.Bottom), .Width = bw, .Visible = False}

            Dim lblPreview As New Label With {.Location = New Point(0, txtIdNo.Bottom + Theme.S1), .AutoSize = False,
                .Size = New Size(bw, 24), .Font = Theme.Semibold(11), .ForeColor = Theme.Brand700,
                .BackColor = Theme.Clear, .TextAlign = ContentAlignment.MiddleLeft, .Text = "Discount:  " & Fmt.Peso(0D)}

            ' Preview runs through the same helper the sale itself uses, so the
            ' figure quoted here is exactly what will be charged and recorded.
            Dim resolve As Func(Of Decimal) =
                Function() As Decimal
                    Dim t = selType
                    If StoreSettings.IsVatExemptDiscount(t) Then
                        Return StoreSettings.ComputeSaleTotals(subtotal, 0D, t).discount
                    End If
                    Dim v As Decimal = 0
                    Decimal.TryParse(txtVal.Text.Replace("P", "").Replace(ChrW(8369), "").Replace(",", "").Trim(), v)
                    If v < 0 Then v = 0
                    Dim amt As Decimal = If(rdoPct.Checked, subtotal * v / 100D, v)
                    If amt > subtotal Then amt = subtotal
                    Return Decimal.Round(amt, 2)
                End Function

            Dim upd As Action =
                Sub()
                    Dim t = selType
                    Dim exempt As Boolean = StoreSettings.IsVatExemptDiscount(t)
                    lblExempt.Visible = exempt
                    txtIdName.Visible = exempt
                    txtIdNo.Visible = exempt
                    ' The 20% is statutory, so the cashier cannot edit it away.
                    rdoPct.Enabled = Not exempt : rdoFlat.Enabled = Not exempt
                    txtVal.Enabled = Not exempt
                    If exempt Then rdoPct.Checked = True : txtVal.Text = "20"
                    Dim amt As Decimal = resolve()
                    lblPreview.Text = "Discount:  " & Fmt.Peso(amt) &
                                      If(exempt, "   (VAT exempt)", "")
                    ' The cardholder fields take space only when they apply.
                    lblPreview.Top = If(exempt, txtIdNo.Bottom + Theme.S1, txtVal.Bottom)
                    If f.IsHandleCreated Then dlg.Relayout(lblPreview.Bottom)
                End Sub

            AddHandler txtVal.TextChanged, Sub() upd()
            AddHandler rdoPct.CheckedChanged, Sub() upd()
            AddHandler rdoFlat.CheckedChanged, Sub() upd()
            onTypePicked =
                Sub(i As Integer)
                    Dim t = selType
                    If t = "None" Then txtVal.Text = "0"
                    upd()
                End Sub
            AddHandler txtIdName.TextChanged, Sub() txtIdName.ErrorText = ""
            AddHandler txtIdNo.TextChanged, Sub() txtIdNo.ErrorText = ""

            Dim btnCancel = dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
            Dim btnOk = dlg.AddButton("Apply", ButtonVariant.Primary)

            ' Validated on click rather than via DialogResult: an exempt sale
            ' without the cardholder details is not a record BIR accepts, so the
            ' dialog must refuse to close instead of silently saving a blank ID.
            AddHandler btnOk.Click,
                Sub()
                    Dim t = selType
                    If StoreSettings.IsVatExemptDiscount(t) Then
                        If txtIdName.Text.Trim() = "" OrElse txtIdNo.Text.Trim() = "" Then
                            ' Shown under the empty field(s): both are required on the sale record.
                            If txtIdName.Text.Trim() = "" Then txtIdName.ErrorText = "Required for a " & t & " discount."
                            If txtIdNo.Text.Trim() = "" Then txtIdNo.ErrorText = "Required for a " & t & " discount."
                            If txtIdName.Text.Trim() = "" Then txtIdName.Focus() Else txtIdNo.Focus()
                            Return
                        End If
                    End If
                    f.DialogResult = DialogResult.OK
                    f.Close()
                End Sub

            dlg.Body.Controls.AddRange({lblType, cboType, lblAs, rdoPct, rdoFlat, txtVal,
                                        lblExempt, txtIdName, txtIdNo, lblPreview})
            dlg.Finish(txtIdNo.Bottom + Theme.S1 + lblPreview.Height)
            If currentAmount > 0 AndAlso Not StoreSettings.IsVatExemptDiscount(currentType) Then
                rdoFlat.Checked = True : txtVal.Text = currentAmount.ToString("0.##")
            End If
            If StoreSettings.IsVatExemptDiscount(currentType) Then
                txtIdName.Text = _discountIdName : txtIdNo.Text = _discountIdNo
            End If
            upd()
            dlg.Relayout(lblPreview.Bottom)
            If f.ShowDialog() <> DialogResult.OK Then Return (False, currentType, currentAmount, _discountIdNo, _discountIdName)
            Dim finalType As String = selType
            Dim finalAmt As Decimal = resolve()
            If finalAmt > 0 AndAlso finalType = "None" Then finalType = "Promo"
            If finalAmt = 0 AndAlso Not StoreSettings.IsVatExemptDiscount(finalType) Then finalType = "None"
            If StoreSettings.IsVatExemptDiscount(finalType) Then
                Return (True, finalType, finalAmt, txtIdNo.Text.Trim(), txtIdName.Text.Trim())
            End If
            Return (True, finalType, finalAmt, "", "")
        End Using
    End Function

    ' =========================================================================
    '  HOLD / RETRIEVE / VOID
    ' =========================================================================
    Private Shared Sub HoldSale()
        Dim items As New List(Of (pid As Integer, pname As String, qty As Integer, price As Decimal, lineTotal As Decimal))
        For Each kv In _cart
            If kv.Value.Qty > 0 Then items.Add((kv.Value.ProductId, kv.Value.Name, kv.Value.Qty, kv.Value.UnitPrice, kv.Value.Qty * kv.Value.UnitPrice))
        Next
        If items.Count = 0 Then
            AppModal.Show("There is nothing in the cart to hold.", "Cannot Hold", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        Dim subtotal As Decimal = 0
        For Each it In items : subtotal += it.lineTotal : Next
        ' The same helper checkout uses, so the parked figures match what the
        ' sale will actually charge when it is retrieved. Hand-rolled maths here
        ' missed the Senior/PWD exemption: a P1,000 Senior cart was parked at
        ' P821.43 with VAT, when checkout charges P714.29 with none.
        Dim heldTotals = StoreSettings.ComputeSaleTotals(subtotal, _discountAmount, _discountType)
        Dim withExempt As Boolean = heldTotals.vatExempt AndAlso PaymentMethods.SupportsExemptHolder()
        Dim saleNo As String = DocNumber.Generate("HOLD-")
        Try
            Using conn As MySqlConnection = Db.GetConnection()
                conn.Open()
                Using txn As MySqlTransaction = conn.BeginTransaction()
                    Try
                        Using cmd As New MySqlCommand(
                            "INSERT INTO sales (sale_no, user_id, shift_id, method_id, sale_datetime, status, discount_type, " &
                            "subtotal, discount_amount, vat_amount, total, amount_tendered, change_due" &
                            If(withExempt, ", exempt_holder_name, exempt_id_no", "") & ") " &
                            "VALUES (@sno, @uid, @sid, NULL, NOW(), 'OnHold', @dtype, @sub, @disc, @vat, @total, NULL, NULL" &
                            If(withExempt, ", @exname, @exid", "") & ")", conn, txn)
                            cmd.Parameters.AddWithValue("@sno", saleNo)
                            cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                            cmd.Parameters.AddWithValue("@sid", If(Session.ShiftId > 0, CType(Session.ShiftId, Object), CType(DBNull.Value, Object)))
                            cmd.Parameters.AddWithValue("@dtype", _discountType)
                            cmd.Parameters.AddWithValue("@sub", subtotal)
                            cmd.Parameters.AddWithValue("@disc", heldTotals.discount)
                            cmd.Parameters.AddWithValue("@vat", heldTotals.vat)
                            cmd.Parameters.AddWithValue("@total", heldTotals.total)
                            If withExempt Then
                                cmd.Parameters.AddWithValue("@exname", Left(_discountIdName, 120))
                                cmd.Parameters.AddWithValue("@exid", Left(_discountIdNo, 60))
                            End If
                            cmd.ExecuteNonQuery()
                        End Using
                        Dim saleId As Long
                        Using cmd As New MySqlCommand("SELECT LAST_INSERT_ID()", conn, txn)
                            saleId = Convert.ToInt64(cmd.ExecuteScalar())
                        End Using
                        For Each item In items
                            Using cmd As New MySqlCommand(
                                "INSERT INTO sale_items (sale_id, product_id, formula_id, description, qty, unit_price, line_total) " &
                                "VALUES (@sid, @pid, NULL, @desc, @qty, @price, @ltotal)", conn, txn)
                                cmd.Parameters.AddWithValue("@sid", saleId)
                                cmd.Parameters.AddWithValue("@pid", item.pid)
                                cmd.Parameters.AddWithValue("@desc", item.pname)
                                cmd.Parameters.AddWithValue("@qty", item.qty)
                                cmd.Parameters.AddWithValue("@price", item.price)
                                cmd.Parameters.AddWithValue("@ltotal", item.lineTotal)
                                cmd.ExecuteNonQuery()
                            End Using
                        Next
                        txn.Commit()
                    Catch
                        txn.Rollback()
                        Throw
                    End Try
                End Using
            End Using
            ActivityLog.Record("SALE_HOLD", "sale", Nothing, saleNo)
            _cart = New Dictionary(Of Integer, CartLine)
            ClearDiscount()
            LoadTransaction(_mainContainer)
            ' Routine success: a toast, so the next customer is not held up by an OK.
            Toast.Success(_mainContainer, "Sale held as " & saleNo & ". Press Retrieve (F5) to bring it back.")
        Catch ex As Exception
            AppModal.Show("Could not hold the sale:" & Environment.NewLine & Environment.NewLine & ErrorLog.ForUser(ex),
                "Hold Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Sub RetrieveSale()
        Dim held As New List(Of (id As Long, no As String, total As Decimal, dt As DateTime))
        Try
            Using conn As MySqlConnection = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand("SELECT sale_id, sale_no, total, sale_datetime FROM sales WHERE status = 'OnHold' AND user_id = @uid ORDER BY sale_datetime DESC", conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            held.Add((rdr.GetInt64("sale_id"), rdr.GetString("sale_no"), rdr.GetDecimal("total"), rdr.GetDateTime("sale_datetime")))
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load held sales:" & Environment.NewLine & ErrorLog.ForUser(ex), "Retrieve Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End Try
        If held.Count = 0 Then
            AppModal.Show("There are no held sales to retrieve.", "Nothing on Hold", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        Dim chosenId As Long = PromptPickSale("Retrieve Held Sale",
            held.Select(Function(h) (h.id, h.no & "   ₱" & h.total.ToString("N2") & "   " & h.dt.ToString("MMM d, h:mm tt"))).ToList())
        If chosenId <= 0 Then Return

        ' The held row carries the discount that was in force when it was parked;
        ' dropping it here silently re-prices the sale at full price.
        Dim qtyByPid As New Dictionary(Of Integer, Integer)
        Dim heldDiscount As Decimal = 0
        Dim heldDiscountType As String = "None"
        Dim heldExemptName As String = ""
        Dim heldExemptId As String = ""
        Dim withExempt As Boolean = PaymentMethods.SupportsExemptHolder()
        Try
            Using conn As MySqlConnection = Db.GetConnection()
                conn.Open()
                ' One transaction: the row is only deleted once its lines have been
                ' read back. Reading and deleting on separate statements meant a
                ' failure between the two destroyed the held sale with nothing to
                ' restore it from.
                Using txn As MySqlTransaction = conn.BeginTransaction()
                    Try
                        ' Lock the row and confirm it is still on hold — the picker
                        ' list was built before the dialog, so another till may have
                        ' already retrieved or voided this sale.
                        Using cmd As New MySqlCommand(
                            "SELECT status, discount_amount, discount_type" &
                            If(withExempt, ", exempt_holder_name, exempt_id_no", "") & " FROM sales " &
                            "WHERE sale_id = @sid FOR UPDATE", conn, txn)
                            cmd.Parameters.AddWithValue("@sid", chosenId)
                            Using rdr = cmd.ExecuteReader()
                                If Not rdr.Read() Then
                                    Throw New Exception("That held sale no longer exists.")
                                End If
                                Dim liveStatus As String = rdr.GetString("status")
                                If liveStatus <> "OnHold" Then
                                    Throw New Exception(
                                        "That sale is now marked '" & liveStatus &
                                        "' and can no longer be retrieved.")
                                End If
                                If Not rdr.IsDBNull(rdr.GetOrdinal("discount_amount")) Then
                                    heldDiscount = rdr.GetDecimal("discount_amount")
                                End If
                                If Not rdr.IsDBNull(rdr.GetOrdinal("discount_type")) Then
                                    heldDiscountType = rdr.GetString("discount_type")
                                End If
                                If withExempt Then
                                    If Not rdr.IsDBNull(rdr.GetOrdinal("exempt_holder_name")) Then
                                        heldExemptName = rdr.GetString("exempt_holder_name")
                                    End If
                                    If Not rdr.IsDBNull(rdr.GetOrdinal("exempt_id_no")) Then
                                        heldExemptId = rdr.GetString("exempt_id_no")
                                    End If
                                End If
                            End Using
                        End Using

                        Using cmd As New MySqlCommand("SELECT product_id, qty FROM sale_items WHERE sale_id = @sid AND product_id IS NOT NULL", conn, txn)
                            cmd.Parameters.AddWithValue("@sid", chosenId)
                            Using rdr = cmd.ExecuteReader()
                                While rdr.Read()
                                    qtyByPid(rdr.GetInt32("product_id")) = rdr.GetInt32("qty")
                                End While
                            End Using
                        End Using

                        Using cmd As New MySqlCommand("DELETE FROM sales WHERE sale_id = @sid", conn, txn)
                            cmd.Parameters.AddWithValue("@sid", chosenId)
                            cmd.ExecuteNonQuery()
                        End Using
                        txn.Commit()
                    Catch
                        txn.Rollback()
                        Throw
                    End Try
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load the held sale:" & Environment.NewLine & ErrorLog.ForUser(ex), "Retrieve Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End Try

        ' Rebuild the cart from the held quantities (clamped to current stock).
        ' Stock can have been sold down while the sale sat on hold, so anything
        ' that no longer fits is reported rather than silently dropped.
        _cart = New Dictionary(Of Integer, CartLine)
        Dim shortfalls As New List(Of String)
        For Each kv In qtyByPid
            Dim p = _allProducts.FirstOrDefault(Function(x) x.Id = kv.Key)
            If p Is Nothing Then
                shortfalls.Add("Product #" & kv.Key & " is no longer available (" & kv.Value & " dropped)")
                Continue For
            End If
            Dim qn As Integer = kv.Value
            If qn > p.Stock Then
                shortfalls.Add(p.Name & ": held " & kv.Value & ", only " & p.Stock & " in stock")
                qn = p.Stock
            End If
            If qn > 0 Then
                _cart(kv.Key) = New CartLine With {.ProductId = kv.Key, .Name = p.Name, .UnitPrice = p.UnitPrice, .Qty = qn, .Stock = p.Stock}
            End If
        Next

        ' Restore the parked discount, re-clamped to the cart it now applies to.
        Dim newSubtotal As Decimal = 0
        For Each kv In _cart : newSubtotal += kv.Value.Qty * kv.Value.UnitPrice : Next
        If heldDiscount < 0 Then heldDiscount = 0
        If heldDiscount > newSubtotal Then heldDiscount = newSubtotal
        ' Start clean so nothing from the previous customer - an approval, a
        ' cardholder ID - rides along. A big Promo is re-approved at payment,
        ' and a Senior/PWD sale with no saved cardholder asks for one there.
        ClearDiscount()
        _discountAmount = heldDiscount
        _discountType = If(heldDiscount > 0, heldDiscountType, "None")
        If StoreSettings.IsVatExemptDiscount(_discountType) Then
            _discountIdName = heldExemptName
            _discountIdNo = heldExemptId
        End If

        ActivityLog.Record("SALE_RETRIEVE", "sale", CInt(chosenId), "Brought a held sale back to the cart")
        LoadTransaction(_mainContainer)

        If shortfalls.Count > 0 Then
            AppModal.Show("Held sale loaded, but stock changed while it was on hold:" &
                Environment.NewLine & Environment.NewLine & String.Join(Environment.NewLine, shortfalls),
                "Retrieved with Changes", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Else
            Toast.Success(_mainContainer, "Held sale loaded into the cart.")
        End If
    End Sub

    Private Shared Sub VoidSale()
        If Not Permissions.Require(Permissions.VoidSale, "void a sale") Then Return
        Dim candidates As New List(Of (id As Long, no As String, total As Decimal, status As String, dt As DateTime))
        Try
            Using conn As MySqlConnection = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand("SELECT sale_id, sale_no, total, status, sale_datetime FROM sales WHERE status IN ('Completed','OnHold') AND user_id = @uid ORDER BY sale_datetime DESC LIMIT 50", conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            candidates.Add((rdr.GetInt64("sale_id"), rdr.GetString("sale_no"), rdr.GetDecimal("total"), rdr.GetString("status"), rdr.GetDateTime("sale_datetime")))
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load sales:" & Environment.NewLine & ErrorLog.ForUser(ex), "Void Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End Try
        If candidates.Count = 0 Then
            AppModal.Show("There are no completed or held sales to void.", "Nothing to Void", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        Dim chosenId As Long = PromptPickSale("Void Sale",
            candidates.Select(Function(c) (c.id, c.no & "   [" & c.status & "]   ₱" & c.total.ToString("N2") & "   " & c.dt.ToString("MMM d, h:mm tt"))).ToList())
        If chosenId <= 0 Then Return
        Dim chosen = candidates.First(Function(c) c.id = chosenId)
        ' A held sale never took money or stock, so dropping it only needs a
        ' confirmation. A completed one did: it needs a reason and an Admin.
        Dim approval As AdminApprovalModal.Result = Nothing
        If chosen.status = "Completed" Then
            approval = AdminApprovalModal.Show("Void Sale " & chosen.no,
                "₱" & chosen.total.ToString("N2") & " will be reversed and the stock restored. " &
                "An Admin must approve this. It cannot be undone.", "Approve void")
            If approval Is Nothing Then Return
        ElseIf Not AppModal.Confirm("Void held sale " & chosen.no & "?" & Environment.NewLine & "This cannot be undone.",
                "Confirm Void", "Void sale", danger:=True) Then
            Return
        End If
        Dim voidNote As String = If(approval Is Nothing, "Void of held sale",
            "Void: " & approval.Reason & " (approved by " & approval.AdminName & ")")
        ' stock_movements.note is VARCHAR(150).
        If voidNote.Length > 150 Then voidNote = voidNote.Substring(0, 150)
        Try
            Using conn As MySqlConnection = Db.GetConnection()
                conn.Open()
                Using txn As MySqlTransaction = conn.BeginTransaction()
                    Try
                        ' Re-read the status from the LOCKED row. chosen.status was
                        ' captured before the confirmation prompt; if the sale was
                        ' refunded or voided in the meantime, restoring stock again
                        ' here would inflate inventory for the same sale twice.
                        Dim liveStatus As String = ""
                        Using cmd As New MySqlCommand(
                            "SELECT status FROM sales WHERE sale_id = @sid FOR UPDATE", conn, txn)
                            cmd.Parameters.AddWithValue("@sid", chosenId)
                            Dim o = cmd.ExecuteScalar()
                            If o Is Nothing OrElse IsDBNull(o) Then
                                Throw New Exception("That sale no longer exists.")
                            End If
                            liveStatus = o.ToString()
                        End Using
                        If liveStatus <> "Completed" AndAlso liveStatus <> "OnHold" Then
                            Throw New Exception(
                                "Sale " & chosen.no & " is now marked '" & liveStatus &
                                "' and can no longer be voided.")
                        End If

                        If liveStatus = "Completed" Then
                            Dim lines As New List(Of (pid As Integer, qty As Integer))
                            Using cmd As New MySqlCommand("SELECT product_id, qty FROM sale_items WHERE sale_id = @sid AND product_id IS NOT NULL", conn, txn)
                                cmd.Parameters.AddWithValue("@sid", chosenId)
                                Using rdr = cmd.ExecuteReader()
                                    While rdr.Read()
                                        lines.Add((rdr.GetInt32("product_id"), rdr.GetInt32("qty")))
                                    End While
                                End Using
                            End Using
                            For Each ln In lines
                                Using cmd As New MySqlCommand("UPDATE products SET stock_qty = stock_qty + @qty WHERE product_id = @pid", conn, txn)
                                    cmd.Parameters.AddWithValue("@qty", ln.qty)
                                    cmd.Parameters.AddWithValue("@pid", ln.pid)
                                    cmd.ExecuteNonQuery()
                                End Using
                                Using cmd As New MySqlCommand(
                                    "INSERT INTO stock_movements (product_id, user_id, movement_type, qty_change, reference_type, reference_id, note, created_at) " &
                                    "VALUES (@pid, @uid, 'Adjustment', @qc, 'void', @sid, @note, NOW())", conn, txn)
                                    cmd.Parameters.AddWithValue("@note", voidNote)
                                    cmd.Parameters.AddWithValue("@pid", ln.pid)
                                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                                    cmd.Parameters.AddWithValue("@qc", ln.qty)
                                    cmd.Parameters.AddWithValue("@sid", chosenId)
                                    cmd.ExecuteNonQuery()
                                End Using
                            Next
                        End If
                        Using cmd As New MySqlCommand("UPDATE sales SET status = 'Voided' WHERE sale_id = @sid", conn, txn)
                            cmd.Parameters.AddWithValue("@sid", chosenId)
                            cmd.ExecuteNonQuery()
                        End Using
                        txn.Commit()
                    Catch
                        txn.Rollback()
                        Throw
                    End Try
                End Using
            End Using
            ' A void reverses a completed sale and restores stock, so it is the
            ' action an audit is most likely to be looking for.
            Dim logLine As String = chosen.no & " — " & ChrW(8369) & chosen.total.ToString("N2") &
                " (was " & chosen.status & ")"
            If approval IsNot Nothing Then
                logLine &= " | Reason: " & approval.Reason & " | Approved by: " & approval.AdminName
            End If
            If logLine.Length > 255 Then logLine = logLine.Substring(0, 255)
            ActivityLog.Record("SALE_VOID", "sale", CInt(chosenId), logLine)

            LoadTransaction(_mainContainer)
            Toast.Success(_mainContainer, "Sale " & chosen.no & " was voided.")
        Catch ex As Exception
            AppModal.Show("Could not void the sale:" & Environment.NewLine & Environment.NewLine & ErrorLog.ForUser(ex), "Void Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Function PromptPickSale(title As String, items As List(Of (id As Long, text As String))) As Long
        Dim isVoid As Boolean = title.IndexOf("Void", StringComparison.OrdinalIgnoreCase) >= 0
        ' Wide enough for the longest line, so no sale is cut off.
        Dim longest As Integer = 0
        For Each it In items
            longest = Math.Max(longest, TextRenderer.MeasureText(it.text, Theme.Mono(9.5F)).Width)
        Next
        Dim dlgW As Integer = Math.Min(860, Math.Max(480, longest + Theme.S3 * 2 + SystemInformation.VerticalScrollBarWidth + ModalFrame.Pad * 2 + 8))
        Dim dlg As New DialogShell(title, dlgW, If(isVoid, Tone.Danger, Tone.Brand),
                                   If(isVoid, Icons.Cancel, Icons.History),
                                   "Choose a sale, then press Continue (or double-click it).")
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
    Private Shared Sub PrintReceipt()
        If String.IsNullOrEmpty(_lastSaleNo) Then
            AppModal.Show("No completed sale to reprint yet. Take a payment first and the receipt will print automatically.",
                "Reprint Receipt", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If

        ' Laid out like a real 80mm thermal receipt: store header, receipt
        ' details, itemised lines, a large TOTAL, payment and change, the VAT
        ' breakdown, "sold to" lines, then a scannable barcode of the receipt
        ' number (the Returns screen looks a sale up by it).
        Dim peso As String = ChrW(8369)
        Dim money = Function(v As Decimal) v.ToString("N2")
        Dim lines As New List(Of ReceiptPrinter.RLine)

        ' ── Store header ─────────────────────────────────────────────────────
        lines.Add(New ReceiptPrinter.RLine(StoreSettings.StoreName, , ReceiptPrinter.LineStyle.Title))
        If StoreSettings.StoreAddress <> "" Then
            lines.Add(New ReceiptPrinter.RLine(StoreSettings.StoreAddress, , ReceiptPrinter.LineStyle.Muted))
        End If
        If StoreSettings.StoreContact <> "" Then
            lines.Add(New ReceiptPrinter.RLine(StoreSettings.StoreContact, , ReceiptPrinter.LineStyle.Muted))
        End If
        If StoreSettings.StoreTin <> "" Then
            lines.Add(New ReceiptPrinter.RLine("VAT REG TIN: " & StoreSettings.StoreTin, , ReceiptPrinter.LineStyle.Muted))
        End If
        lines.Add(ReceiptPrinter.Spacer())
        lines.Add(ReceiptPrinter.DoubleDivider())
        lines.Add(ReceiptPrinter.Center(StoreSettings.StoreTagline.ToUpperInvariant()))
        lines.Add(ReceiptPrinter.DoubleDivider())

        ' ── Receipt details ──────────────────────────────────────────────────
        lines.Add(New ReceiptPrinter.RLine("Receipt No:", _lastSaleNo))
        lines.Add(New ReceiptPrinter.RLine("Date:", _lastSaleAt.ToString("MMM dd, yyyy")))
        lines.Add(New ReceiptPrinter.RLine("Time:", _lastSaleAt.ToString("hh:mm:ss tt")))
        lines.Add(New ReceiptPrinter.RLine("Cashier:", Session.CurrentFullName))
        lines.Add(New ReceiptPrinter.RLine("Register:", "01"))
        lines.Add(ReceiptPrinter.Divider())

        ' ── Items ────────────────────────────────────────────────────────────
        lines.Add(New ReceiptPrinter.RLine("ITEM", "AMOUNT", ReceiptPrinter.LineStyle.Bold))
        lines.Add(ReceiptPrinter.Divider())
        Dim units As Integer = 0
        For Each it In _lastSaleLines
            lines.Add(New ReceiptPrinter.RLine(it.name))
            lines.Add(New ReceiptPrinter.RLine("   " & it.qty.ToString() & " x " & money(it.price), money(it.line)))
            units += it.qty
        Next
        lines.Add(ReceiptPrinter.Divider())
        lines.Add(New ReceiptPrinter.RLine(_lastSaleLines.Count & If(_lastSaleLines.Count = 1, " item", " items") &
                                           ", " & units & If(units = 1, " unit", " units")))
        lines.Add(New ReceiptPrinter.RLine("Subtotal", money(_lastSaleSubtotal)))
        If _lastSaleDiscount > 0 Then
            Dim discLabel As String = If(_lastSaleVatExempt, _lastSaleDiscType & " Discount (20%)",
                                         If(_lastSaleDiscType = "Promo", "Promo Discount", "Discount"))
            lines.Add(New ReceiptPrinter.RLine(discLabel, "-" & money(_lastSaleDiscount)))
        End If

        ' ── Total ────────────────────────────────────────────────────────────
        lines.Add(ReceiptPrinter.DoubleDivider())
        lines.Add(ReceiptPrinter.Total("TOTAL", peso & " " & money(_lastSaleTotal)))
        lines.Add(ReceiptPrinter.DoubleDivider())

        ' ── Payment ──────────────────────────────────────────────────────────
        ' Same content match the payment prompt uses, so a method named
        ' "CASH" or "Cash on Hand" still prints Tendered and Change.
        Dim payName As String = If(String.IsNullOrEmpty(_lastSalePay), "Payment", _lastSalePay)
        Dim isCash As Boolean = payName.IndexOf("cash", StringComparison.OrdinalIgnoreCase) >= 0
        If isCash Then
            lines.Add(New ReceiptPrinter.RLine(payName & " Tendered", money(_lastSaleTendered)))
            lines.Add(New ReceiptPrinter.RLine("CHANGE", money(_lastSaleChange), ReceiptPrinter.LineStyle.Bold))
        Else
            lines.Add(New ReceiptPrinter.RLine(payName, money(_lastSaleTotal)))
        End If
        If Not String.IsNullOrEmpty(_lastSaleChequeAcct) Then
            lines.Add(New ReceiptPrinter.RLine("Account Name:", _lastSaleChequeAcct))
            lines.Add(New ReceiptPrinter.RLine("Check No:", _lastSaleRef))
        ElseIf Not String.IsNullOrEmpty(_lastSaleRef) Then
            lines.Add(New ReceiptPrinter.RLine("Ref No:", _lastSaleRef))
        End If
        lines.Add(ReceiptPrinter.Divider())

        ' ── VAT breakdown ────────────────────────────────────────────────────
        ' BIR requires the sale broken into VATable / VAT-exempt / zero-rated
        ' with the VAT shown separately -- a single "VAT" line is not a valid
        ' receipt. An exempt sale reports its base under VAT-Exempt Sales and
        ' zero VAT; a normal sale reports the same figures under VATable Sales.
        If _lastSaleVatExempt Then
            lines.Add(New ReceiptPrinter.RLine("VATable Sales", money(0D)))
            lines.Add(New ReceiptPrinter.RLine("VAT-Exempt Sales", money(_lastSaleNetSales)))
            lines.Add(New ReceiptPrinter.RLine("Zero-Rated Sales", money(0D)))
            lines.Add(New ReceiptPrinter.RLine("VAT Amount", money(0D)))
        Else
            lines.Add(New ReceiptPrinter.RLine("VATable Sales", money(_lastSaleNetSales)))
            lines.Add(New ReceiptPrinter.RLine("VAT-Exempt Sales", money(0D)))
            lines.Add(New ReceiptPrinter.RLine("Zero-Rated Sales", money(0D)))
            lines.Add(New ReceiptPrinter.RLine(StoreSettings.VatLabel, money(_lastSaleVat)))
        End If
        lines.Add(ReceiptPrinter.Divider())

        ' ── Customer ─────────────────────────────────────────────────────────
        ' The cardholder name and ID must appear on the receipt for the
        ' discount to be claimable, so they print on every exempt sale.
        If _lastSaleVatExempt Then
            lines.Add(New ReceiptPrinter.RLine(_lastSaleDiscType & " Name:", _lastSaleExemptName))
            lines.Add(New ReceiptPrinter.RLine(_lastSaleDiscType & " ID No:", _lastSaleExemptId))
            lines.Add(New ReceiptPrinter.RLine("Signature:", "__________________"))
        Else
            lines.Add(New ReceiptPrinter.RLine("Sold to:", "__________________"))
            lines.Add(New ReceiptPrinter.RLine("Address:", "__________________"))
            lines.Add(New ReceiptPrinter.RLine("TIN:", "__________________"))
        End If

        ' ── Footer ───────────────────────────────────────────────────────────
        lines.Add(ReceiptPrinter.Barcode(_lastSaleNo))
        lines.Add(ReceiptPrinter.Spacer())
        lines.Add(ReceiptPrinter.Center("THANK YOU FOR SHOPPING!"))
        lines.Add(New ReceiptPrinter.RLine("Please keep this receipt for returns and exchanges.", ,
                                           ReceiptPrinter.LineStyle.Muted))
        ReceiptPrinter.Preview("Sales Receipt", lines, receiptNo:=_lastSaleNo)
    End Sub

End Class