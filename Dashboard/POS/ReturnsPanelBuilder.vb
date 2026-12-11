Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports System.Linq
Imports MySql.Data.MySqlClient

' =============================================================================
'  ReturnsPanelBuilder — Returns / Refund screen (DB-connected)
' =============================================================================
Public Class ReturnsPanelBuilder

    ' ── DATA MODEL ─────────────────────────────────────────────────────────────
    Public Class ReturnItem
        Public Property Sku As String
        Public Property Name As String
        Public Property Swatch As Color
        Public Property UnitPrice As Decimal
        Public Property Qty As Integer       ' originally purchased
        Public Property SelectedQty As Integer
        Public Property SaleItemId As Integer  ' FK → sale_items.sale_item_id
        Public Property ProductId As Integer   ' FK → products.product_id
    End Class

    ' ── LIVE STATE ─────────────────────────────────────────────────────────────
    Private Shared _items As List(Of ReturnItem)
    Private Shared _lblItems As Label
    Private Shared _lblMethod As Label
    Private Shared _lblTotal As Label
    ' Live list of the lines being returned, painted in the summary card.
    Private Shared _summaryList As BufferedPanel
    ' DB-session refs
    Private Shared _mainContainer As Panel
    Private Shared _saleId As Integer = 0
    Private Shared _saleNo As String = ""
    Private Shared _rowsHost As CardTableBody
    Private Shared _lblLoaded As Label
    ' Stored refund_method value ("Cash" / "EWallet"), or "" until a receipt
    ' is looked up and its payment method pre-selects one.
    Private Shared _selectedRefundMethod As String = ""
    Private Shared ReadOnly ReturnReasons() As String = {
        "Defective / damaged", "Wrong colour mixed", "Customer changed mind",
        "Wrong item given", "Expired stock", "Other"}
    Private Shared _reasonIdx As Integer = 0
    Private Shared _btnCash As AppButton
    Private Shared _btnWallet As AppButton
    Private Shared _receiptBox As AppTextBox
    ' Snapshot of the most recent processed refund, for PRINT SLIP.
    Private Shared _lastRtnNo As String = ""
    Private Shared _lastRtnSaleNo As String = ""
    Private Shared _lastRtnMethod As String = ""
    Private Shared _lastRtnRef As String = ""
    Private Shared _lastRtnReason As String = ""
    Private Shared _lastRtnTotal As Decimal = 0
    Private Shared _lastRtnAt As DateTime = DateTime.MinValue
    Private Shared _lastRtnLines As New List(Of (name As String, qty As Integer, amt As Decimal))

    ' =========================================================================
    '  SESSION RESET
    ' =========================================================================
    ' The refund snapshot behind PRINT SLIP is Shared and outlives the form, so
    ' without this the next cashier could reprint the previous cashier's refund
    ' slip -- stamped with their own name as the processor.
    Public Shared Sub ResetForNewSession()
        _saleId = 0
        _saleNo = ""
        _selectedRefundMethod = ""
        _items = New List(Of ReturnItem)

        _lastRtnNo = ""
        _lastRtnSaleNo = ""
        _lastRtnMethod = ""
        _lastRtnRef = ""
        _lastRtnReason = ""
        _lastRtnTotal = 0
        _lastRtnAt = DateTime.MinValue
        _lastRtnLines.Clear()
    End Sub

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadReturns(mainContainer As Panel)
        _mainContainer = mainContainer
        _saleId = 0
        _saleNo = ""
        _selectedRefundMethod = ""
        _btnCash = Nothing
        _btnWallet = Nothing

        ' ScreenHost, not Controls.Clear(): this screen rebuilds itself after
        ' every refund and Cancel, and Clear() alone leaked the old one.
        ScreenHost.Clear(mainContainer)
        mainContainer.BackColor = Theme.PageBg

        Dim root As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = Theme.PageBg}
        mainContainer.Controls.Add(root)
        root.BringToFront()

        BuildLayout(root)
        AddHandler root.Resize, Sub() root.Invalidate(True)
    End Sub

    Private Shared Sub BuildLayout(host As Panel)
        _items = New List(Of ReturnItem)()   ' start empty — no fake data

        Dim outer As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear,
            .ColumnCount = 1, .RowCount = 4,
            .Padding = New Padding(Theme.PagePad, Theme.S3, Theme.PagePad, Theme.S3), .Margin = New Padding(0)
        }
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.ControlH + Theme.S2))   ' info strip
        outer.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))                       ' items + summary
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.PosPayH + Theme.S3))   ' refund method
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.PosActionH + Theme.S2)) ' actions
        outer.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        host.Controls.Add(outer)

        Dim topBar As Control = BuildTopBar()
        Dim content As Control = BuildContentArea()
        Dim methodBar As Control = BuildMethodBar()
        Dim actionBar As Control = BuildActionBar()

        topBar.Dock = DockStyle.Fill
        content.Dock = DockStyle.Fill
        methodBar.Dock = DockStyle.Fill
        actionBar.Dock = DockStyle.Fill

        outer.Controls.Add(topBar, 0, 0)
        outer.Controls.Add(content, 0, 1)
        outer.Controls.Add(methodBar, 0, 2)
        outer.Controls.Add(actionBar, 0, 3)

        Recalc()
    End Sub

    ' =========================================================================
    '  1. TOP BAR
    ' =========================================================================
    Private Shared Function BuildTopBar() As Control
        ' A slim info strip: the shell's top bar already carries the page title
        ' and the live clock.
        Dim bar As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0, 0, 0, Theme.S2)
        }
        Dim lblInfo As New Label With {
            .Text = "Cashier " & Session.CurrentFullName & "  ·  Refunds are paid at the price the customer paid, and an Admin approves each one",
            .Font = Theme.FontBody, .ForeColor = Theme.N600, .AutoSize = True,
            .BackColor = Theme.Clear, .UseMnemonic = False
        }
        bar.Controls.Add(lblInfo)
        AddHandler bar.Resize, Sub() lblInfo.Location = New Point(0, (bar.Height - lblInfo.Height) \ 2)
        Return bar
    End Function

    ' =========================================================================
    '  2. CONTENT
    ' =========================================================================
    Private Shared Function BuildContentArea() As Control
        Dim split As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1,
            .BackColor = Theme.Clear, .Margin = New Padding(0), .Padding = New Padding(0)
        }
        split.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 68.0F))
        split.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 32.0F))
        split.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        Dim left As Control = BuildItemsCard()
        Dim right As Control = BuildSummaryCard()
        left.Dock = DockStyle.Fill
        right.Dock = DockStyle.Fill

        split.Controls.Add(left, 0, 0)
        split.Controls.Add(right, 1, 0)
        Return split
    End Function

    ' =========================================================================
    '  LEFT — RETURNABLE ITEMS CARD
    ' =========================================================================
    Private Shared ReadOnly ColSel As Integer = 44
    Private Shared ReadOnly ColPrice As Integer = 100
    Private Shared ReadOnly ColQty As Integer = 132
    Private Shared ReadOnly ColRefund As Integer = 110

    Private Shared Function BuildItemsCard() As Control
        Dim card As New BufferedPanel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.PageBg, .Margin = New Padding(0, 0, Theme.S2, 0)
        }
        AddHandler card.Paint,
            Sub(s As Object, e As PaintEventArgs) PanelRenderer.Draw(CType(s, Panel), e, True)

        Dim header = CardHeader.Create("Returnable Items", Icons.Returns, "Look up the receipt, then tick what comes back")
        card.Controls.Add(header)
        card.Controls.SetChildIndex(header, 0)

        ' ── Receipt lookup row ──
        ' The field keeps room under it for an inline message, so "enter a
        ' receipt number" and "not found" appear beside the receipt, not in a
        ' dialog.
        Dim lookupTop As Integer = CardHeader.Height + Theme.S3
        Dim lookupH As Integer = Theme.ControlH + 20
        Dim lookupRow As New Panel With {
            .Top = lookupTop, .Left = 2, .Height = lookupH, .BackColor = Theme.Clear,
            .Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
        }
        AddHandler card.Resize, Sub() lookupRow.Width = card.Width - 4

        Dim receiptBox As New AppTextBox With {
            .Glyph = Icons.Search, .Placeholder = "Receipt #  (e.g. TXN-0471)",
            .Width = Theme.Dense(280, 250), .Location = New Point(Theme.S4 - 3, 0)
        }
        _receiptBox = receiptBox
        Dim txtReceipt As TextBox = receiptBox.Field
        AddHandler receiptBox.TextChanged, Sub() receiptBox.ErrorText = ""
        AddHandler txtReceipt.KeyDown,
            Sub(s, e)
                If CType(e, KeyEventArgs).KeyCode = Keys.Enter Then
                    CType(e, KeyEventArgs).SuppressKeyPress = True
                    Dim raw = txtReceipt.Text.TrimStart("#"c).Trim()
                    If String.IsNullOrWhiteSpace(raw) Then
                        receiptBox.ErrorText = "Enter a receipt number first."
                    Else
                        LookupReceipt(raw)
                    End If
                End If
            End Sub

        ' Loaded-receipt line
        _lblLoaded = New Label With {
            .Text = "Enter a receipt number and press Look up",
            .Font = Theme.FontSmall, .ForeColor = Theme.N500,
            .AutoSize = True, .BackColor = Theme.Clear, .UseMnemonic = False
        }

        Dim btnLookup = AppButton.Create("Look up", ButtonVariant.Primary, "", Nothing)
        btnLookup.Location = New Point(receiptBox.Right + Theme.S2 - 3, 0)
        AddHandler btnLookup.Click,
            Sub()
                Dim raw = txtReceipt.Text.TrimStart("#"c).Trim()
                If String.IsNullOrWhiteSpace(raw) Then
                    receiptBox.ErrorText = "Enter a receipt number first."
                    txtReceipt.Focus()
                    Return
                End If
                LookupReceipt(raw)
            End Sub
        AddHandler lookupRow.Resize,
            Sub() _lblLoaded.Location = New Point(lookupRow.Width - _lblLoaded.Width - Theme.S4, (Theme.ControlH - _lblLoaded.Height) \ 2)
        AddHandler _lblLoaded.TextChanged,
            Sub() _lblLoaded.Location = New Point(lookupRow.Width - _lblLoaded.Width - Theme.S4, (Theme.ControlH - _lblLoaded.Height) \ 2)

        lookupRow.Controls.AddRange({receiptBox, btnLookup, _lblLoaded})
        card.Controls.Add(lookupRow)

        ' ── Column headers ──
        Dim bandTop As Integer = lookupTop + lookupH
        Dim colHeader As New Panel With {
            .Top = bandTop, .Left = 2,
            .Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
        }
        AddHandler card.Resize, Sub() colHeader.Width = card.Width - 4

        Dim colGrid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 5, .RowCount = 1,
            .BackColor = Theme.Clear, .Padding = New Padding(Theme.S4, 0, Theme.S4, 0)
        }
        colGrid.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        colGrid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, ColSel))
        colGrid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        colGrid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, ColPrice))
        colGrid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, ColQty))
        colGrid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, ColRefund))

        Dim hdrTxt() As String = {"", "Product", "Paid / Unit", "Return Qty", "Refund"}
        Dim hdrAl() As ContentAlignment = {
            ContentAlignment.MiddleLeft, ContentAlignment.MiddleLeft,
            ContentAlignment.MiddleRight, ContentAlignment.MiddleCenter, ContentAlignment.MiddleRight
        }
        For i = 0 To hdrTxt.Length - 1
            Dim h = TableStyle.HeaderLabel(hdrTxt(i), hdrAl(i))
            h.Dock = DockStyle.Fill
            h.Margin = New Padding(0)
            colGrid.Controls.Add(h, i, 0)
        Next
        colHeader.Controls.Add(colGrid)
        TableStyle.StyleHeader(colHeader)
        card.Controls.Add(colHeader)

        ' ── Scrollable row list ──
        Dim listTop As Integer = bandTop + Theme.HeaderRowH
        Dim footerH As Integer = Theme.Dense(40, 34)
        Dim rowList As New CardTableBody With {
            .Top = listTop, .Left = 2, .EmptyText = "",
            .Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top Or AnchorStyles.Bottom
        }
        AddHandler card.Resize,
            Sub()
                rowList.Width = card.Width - 4
                rowList.Height = card.Height - listTop - footerH - 1
            End Sub

        Dim SyncGutter As Action =
            Sub()
                Dim sbw As Integer = If(rowList.VerticalScroll.Visible, SystemInformation.VerticalScrollBarWidth, 0)
                colGrid.Padding = New Padding(Theme.S4, 0, Theme.S4 + sbw, 0)
            End Sub
        AddHandler rowList.Layout, Sub() SyncGutter()
        AddHandler card.Resize, Sub() SyncGutter()

        _rowsHost = rowList

        ' Show placeholder initially
        rowList.Controls.Add(MakeEmptyPlaceholder("Look up a receipt to see returnable items.",
                                                  "Type or scan the receipt number above."))

        card.Controls.Add(rowList)

        ' ── Footer ──
        ' Inset 1px with a rounded bottom so the card's corner + border survive.
        Dim footer As New CardFooterPanel With {
            .Height = footerH, .Left = 2, .BackColor = Theme.N25,
            .Padding = New Padding(Theme.S4, 0, Theme.S4, 0),
            .Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Bottom
        }
        AddHandler card.Resize,
            Sub()
                footer.Width = card.Width - 4
                footer.Top = card.Height - footer.Height - 1
            End Sub
        ' Inset + vertically centred; at x=0 / fixed y the text was clipped by
        ' the footer's rounded corner.
        Dim lblHint As New Label With {
            .Text = "Tick an item and set the quantity to include it in the refund.",
            .Font = Theme.FontSmall, .ForeColor = Theme.N500,
            .AutoSize = True, .BackColor = Theme.Clear
        }
        AddHandler footer.Resize,
            Sub() lblHint.Location = New Point(Theme.S4, (footer.Height - lblHint.Height) \ 2)
        footer.Controls.Add(lblHint)
        card.Controls.Add(footer)

        Return card
    End Function

    ' ── Empty-state placeholder ───────────────────────────────────────────────
    Private Shared Function MakeEmptyPlaceholder(msg As String, Optional hint As String = "",
                                                 Optional glyph As String = Nothing) As Control
        Dim ph = EmptyState.Create(msg, hint, If(glyph, Icons.Returns))
        ph.Dock = DockStyle.Fill
        Return ph
    End Function

    ' ── Single returnable row ─────────────────────────────────────────────────
    Private Shared Function BuildReturnRow(it As ReturnItem) As Panel
        Dim row As New Panel With {
            .Height = Theme.RowH, .Dock = DockStyle.Top, .BackColor = Theme.N0,
            .Margin = New Padding(0), .Padding = New Padding(Theme.S4, 0, Theme.S4, 0)
        }
        TableStyle.AttachDivider(row)

        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear,
            .ColumnCount = 5, .RowCount = 1, .Margin = New Padding(0)
        }
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, ColSel))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, ColPrice))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, ColQty))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, ColRefund))

        ' (0) Checkbox
        Dim selWrap As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0)}
        Dim chk As New Panel With {.Size = New Size(18, 18), .BackColor = Theme.Clear, .Cursor = Cursors.Hand}
        Dim isChecked As Boolean = False
        AddHandler chk.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                Surface.HighQuality(g)
                Dim r As New Rectangle(0, 0, 17, 17)
                If isChecked Then
                    Surface.Fill(g, r, Theme.RadiusXs, Theme.Brand600)
                    Icons.Draw(g, Icons.Check, r, Theme.N0, 12)
                Else
                    Surface.Fill(g, r, Theme.RadiusXs, Theme.N0)
                    Surface.Stroke(g, r, Theme.RadiusXs, Theme.N400)
                End If
            End Sub
        AddHandler selWrap.Resize, Sub() chk.Location = New Point(2, (selWrap.Height - chk.Height) \ 2)
        selWrap.Controls.Add(chk)
        grid.Controls.Add(selWrap, 0, 0)

        ' (1) Product + swatch
        Dim prodCell As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0)}
        Dim dot As New Panel With {.Size = New Size(12, 12), .BackColor = Theme.Clear}
        AddHandler dot.Paint,
            Sub(s, e)
                Surface.HighQuality(e.Graphics)
                Using br As New SolidBrush(it.Swatch) : e.Graphics.FillEllipse(br, 0, 0, 11, 11) : End Using
                Using pn As New Pen(Theme.N300, 0.8F) : e.Graphics.DrawEllipse(pn, 0, 0, 11, 11) : End Using
            End Sub
        AddHandler prodCell.Resize, Sub() dot.Location = New Point(0, (prodCell.Height - 12) \ 2)
        Dim lblProd As New Label With {
            .Text = it.Name & "  ·  " & it.Qty & " returnable", .Dock = DockStyle.Fill,
            .TextAlign = ContentAlignment.MiddleLeft, .Font = Theme.FontBody, .AutoEllipsis = True,
            .ForeColor = Theme.N900, .BackColor = Theme.Clear, .Padding = New Padding(Theme.S5, 0, 0, 0),
            .UseMnemonic = False
        }
        prodCell.Controls.Add(dot)
        prodCell.Controls.Add(lblProd)
        grid.Controls.Add(prodCell, 1, 0)

        ' (2) Unit price
        grid.Controls.Add(New Label With {
            .Text = Fmt.Peso(it.UnitPrice), .Dock = DockStyle.Fill, .Margin = New Padding(0),
            .TextAlign = ContentAlignment.MiddleRight, .Font = Theme.FontBody,
            .ForeColor = Theme.N600, .BackColor = Theme.Clear
        }, 2, 0)

        ' (3) Qty stepper
        Dim stepH As Integer = Theme.ButtonSmH
        Dim stepWrap As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0)}
        Dim lblQty As New Label With {
            .Text = "0", .Size = New Size(36, stepH), .TextAlign = ContentAlignment.MiddleCenter,
            .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900, .BackColor = Theme.Clear
        }
        Dim btnMinus = AppButton.IconOnly(Icons.Minus, "One less", ButtonVariant.Secondary, Nothing, stepH)
        Dim btnPlus = AppButton.IconOnly(Icons.Add, "One more", ButtonVariant.Secondary, Nothing, stepH)
        For Each b In {btnMinus, btnPlus}
            b.TabStop = False
            b.SurfaceColor = Theme.N0
        Next

        ' (4) Line refund
        Dim lblRefund As New Label With {
            .Text = Fmt.Peso(0D), .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleRight,
            .Font = Theme.FontBodyStrong, .ForeColor = Theme.N500, .BackColor = Theme.Clear, .Margin = New Padding(0)
        }

        Dim SyncRow As Action =
            Sub()
                lblQty.Text = it.SelectedQty.ToString()
                lblRefund.Text = Fmt.Peso(LinePaid(it))
                lblRefund.ForeColor = If(it.SelectedQty > 0, Theme.N900, Theme.N500)
                isChecked = (it.SelectedQty > 0)
                chk.Invalidate()
            End Sub

        AddHandler chk.Click,
            Sub()
                it.SelectedQty = If(it.SelectedQty > 0, 0, it.Qty)
                SyncRow() : Recalc()
            End Sub
        AddHandler btnMinus.Click,
            Sub()
                If it.SelectedQty > 0 Then it.SelectedQty -= 1
                SyncRow() : Recalc()
            End Sub
        AddHandler btnPlus.Click,
            Sub()
                If it.SelectedQty < it.Qty Then it.SelectedQty += 1
                SyncRow() : Recalc()
            End Sub

        Dim layoutStepper As Action =
            Sub()
                Dim total As Integer = btnMinus.Width + lblQty.Width + btnPlus.Width
                Dim sx As Integer = (stepWrap.Width - total) \ 2
                Dim cy As Integer = (stepWrap.Height - stepH) \ 2
                btnMinus.Location = New Point(sx, cy)
                lblQty.Location = New Point(btnMinus.Right, cy)
                btnPlus.Location = New Point(lblQty.Right, cy)
            End Sub
        AddHandler stepWrap.Resize, Sub() layoutStepper()
        stepWrap.Controls.AddRange({btnMinus, lblQty, btnPlus})
        grid.Controls.Add(stepWrap, 3, 0)
        grid.Controls.Add(lblRefund, 4, 0)

        row.Controls.Add(grid)
        SyncRow()
        Return row
    End Function

    ' =========================================================================
    '  RIGHT — REFUND SUMMARY CARD
    ' =========================================================================
    Private Shared Function BuildSummaryCard() As Control
        Dim card As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = Theme.PageBg, .Margin = New Padding(Theme.S2, 0, 0, 0)}
        AddHandler card.Paint,
            Sub(s As Object, e As PaintEventArgs) PanelRenderer.Draw(CType(s, Panel), e, True)

        Dim outer As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 3,
            .BackColor = Theme.Clear, .Padding = New Padding(2), .Margin = New Padding(0)
        }
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, CardHeader.Height))
        outer.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.Dense(88, 76)))

        ' Header
        Dim head = CardHeader.Create("Refund Summary", Icons.Document)
        head.Dock = DockStyle.Fill

        ' Stats panel
        ' There is no restocking fee any more (Dec 2026): the refund is what
        ' the customer paid for the units coming back, so the old fee field and
        ' "Refund subtotal" line (always equal to the total) are gone.
        Dim stats As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 6, .Margin = New Padding(0),
            .BackColor = Theme.Clear, .Padding = New Padding(Theme.S4, Theme.S3, Theme.S4, Theme.S1)
        }
        stats.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 52.0F))
        stats.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 48.0F))
        stats.RowStyles.Add(New RowStyle(SizeType.Absolute, 20))                   ' row 0 — reason label
        stats.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.ControlH + 8))   ' row 1 — reason select
        stats.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.Dense(32, 28)))  ' row 2 — refund method
        stats.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.Dense(32, 28)))  ' row 3 — items count
        stats.RowStyles.Add(New RowStyle(SizeType.Absolute, 12))                   ' row 4 — divider
        stats.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))                ' row 5 — returned lines

        ' Reason — the picked index is kept in a shared field so ProcessRefund
        ' can read it.
        Dim lblReason = DialogShell.FieldLabel("Reason for return", 0, 0)
        lblReason.Dock = DockStyle.Fill
        lblReason.AutoSize = False
        lblReason.Margin = New Padding(0)
        stats.SetColumnSpan(lblReason, 2)
        stats.Controls.Add(lblReason, 0, 0)

        _reasonIdx = 0
        Dim reasonHost As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0)}
        Dim reasonPick As Panel = AppSelect.Create(ReturnReasons.ToList(), 200, 0,
            Sub(i As Integer)
                If i >= 0 AndAlso i < ReturnReasons.Length Then _reasonIdx = i
            End Sub)
        reasonPick.Location = New Point(0, 0)
        reasonHost.Controls.Add(reasonPick)
        AddHandler reasonHost.Resize, Sub() reasonPick.Width = Math.Max(120, reasonHost.Width)
        stats.SetColumnSpan(reasonHost, 2)
        stats.Controls.Add(reasonHost, 0, 1)

        Dim AddStat As Func(Of Integer, String, Label) =
            Function(rowIdx As Integer, labelText As String) As Label
                Dim l As New Label With {
                    .Text = labelText, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
                    .Font = Theme.FontBody, .ForeColor = Theme.N600, .BackColor = Theme.Clear, .Margin = New Padding(0)
                }
                Dim v As New Label With {
                    .Text = "—", .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleRight,
                    .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900,
                    .BackColor = Theme.Clear, .Margin = New Padding(0)
                }
                stats.Controls.Add(l, 0, rowIdx)
                stats.Controls.Add(v, 1, rowIdx)
                Return v
            End Function

        _lblMethod = AddStat(2, "Refund method")
        _lblItems = AddStat(3, "Items to return")

        ' ── Returned lines: product, qty and refund, repainted by Recalc ──
        _summaryList = New BufferedPanel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.N0, .Margin = New Padding(0), .AutoScroll = True
        }
        Dim lst As BufferedPanel = _summaryList
        AddHandler lst.Paint, AddressOf PaintSummaryList
        AddHandler lst.Resize, Sub() lst.Invalidate()
        AddHandler lst.Scroll, Sub() lst.Invalidate()
        AddHandler lst.MouseWheel, Sub() lst.Invalidate()
        stats.SetColumnSpan(_summaryList, 2)
        stats.Controls.Add(_summaryList, 0, 5)

        Dim div As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0)}
        AddHandler div.Paint,
            Sub(s, e)
                Using pen As New Pen(Theme.N200, 1.0F)
                    e.Graphics.DrawLine(pen, 0, div.Height \ 2, div.Width, div.Height \ 2)
                End Using
            End Sub
        stats.SetColumnSpan(div, 2)
        stats.Controls.Add(div, 0, 4)

        ' Total block: the figure the customer is owed, large and on the light
        ' brand band so it is the first thing read on the card.
        Dim totalBlock As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0),
            .Padding = New Padding(Theme.S3, Theme.S1, Theme.S3, Theme.S3)
        }
        Dim totalCard As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0}
        AddHandler totalCard.Paint,
            Sub(s As Object, e As PaintEventArgs)
                Dim g = e.Graphics
                Surface.HighQuality(g)
                Surface.Fill(g, New Rectangle(0, 0, totalCard.Width - 1, totalCard.Height - 1), Theme.RadiusMd, Theme.Brand50)
            End Sub
        Dim tl As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1, .BackColor = Theme.Clear,
            .Margin = New Padding(0), .Padding = New Padding(Theme.S4, 0, Theme.S4, 0)
        }
        tl.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 42.0F))
        tl.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 58.0F))
        tl.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        Dim lblTL As New Label With {
            .Text = "Total refund", .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .Font = Theme.Semibold(10.5F), .ForeColor = Theme.Brand800,
            .BackColor = Theme.Clear, .Margin = New Padding(0)
        }
        _lblTotal = New Label With {
            .Text = Fmt.Peso(0D), .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleRight,
            .Font = Theme.FontDisplayKpi, .ForeColor = Theme.Brand800,
            .BackColor = Theme.Clear, .Margin = New Padding(0), .AutoEllipsis = True
        }
        tl.Controls.Add(lblTL, 0, 0)
        tl.Controls.Add(_lblTotal, 1, 0)
        totalCard.Controls.Add(tl)
        totalBlock.Controls.Add(totalCard)

        outer.Controls.Add(head, 0, 0)
        outer.Controls.Add(stats, 0, 1)
        outer.Controls.Add(totalBlock, 0, 2)
        card.Controls.Add(outer)
        Return card
    End Function

    ' =========================================================================
    '  REFUND MATH  (single source of truth)
    ' =========================================================================
    '  The refund is what the customer paid for the units coming back. There
    '  is no restocking fee (removed Dec 2026; returns.restocking_fee_pct is
    '  still written, as 0, so old fee refunds keep reading back).
    '
    '  The total can still be trimmed by a few centavos (ProcessRefund caps it
    '  at what is left to refund on the sale), so the per-line refunds are
    '  derived from that one total with the rounding remainder folded into the
    '  last line. SUM(lines) = total_refund exactly, by construction.

    ' What the selected units were paid for, to the centavo. UnitPrice is the
    ' unrounded paid price, so the sum is rounded here, once - every total on
    ' the screen, the slip and the saved refund comes from this one figure.
    Private Shared Function RefundSubtotal(sel As IEnumerable(Of ReturnItem)) As Decimal
        If sel Is Nothing Then Return 0D
        Return Decimal.Round(sel.Sum(Function(i) i.SelectedQty * i.UnitPrice), 2)
    End Function

    ' One line's paid value, for display.
    Private Shared Function LinePaid(it As ReturnItem) As Decimal
        Return Decimal.Round(it.SelectedQty * it.UnitPrice, 2)
    End Function

    ' Per-line refund amounts, in the order of the list passed in, guaranteed to
    ' sum to target (normally the subtotal itself).
    Private Shared Function LineRefunds(sel As List(Of ReturnItem),
                                        Optional targetOverride As Decimal? = Nothing) As List(Of Decimal)
        Dim result As New List(Of Decimal)
        If sel Is Nothing OrElse sel.Count = 0 Then Return result

        Dim subtotal As Decimal = RefundSubtotal(sel)
        Dim target As Decimal = If(targetOverride.HasValue, targetOverride.Value, subtotal)

        If subtotal <= 0D Then
            For Each it In sel : result.Add(0D) : Next
            Return result
        End If

        Dim running As Decimal = 0D
        For idx = 0 To sel.Count - 1
            Dim gross As Decimal = LinePaid(sel(idx))
            Dim amt As Decimal
            If idx = sel.Count - 1 Then
                ' Last line absorbs the remainder so the parts match the total.
                amt = target - running
            Else
                amt = Decimal.Round(target * gross / subtotal, 2)
                running += amt
            End If
            result.Add(amt)
        Next
        Return result
    End Function

    ' =========================================================================
    '  RECALC
    ' =========================================================================
    Private Shared Sub Recalc()
        If _items Is Nothing Then Return
        Dim qty As Integer = _items.Sum(Function(i) i.SelectedQty)
        Dim total As Decimal = RefundSubtotal(_items)

        If _lblItems IsNot Nothing Then _lblItems.Text = qty.ToString()
        If _lblMethod IsNot Nothing Then
            _lblMethod.Text = If(_selectedRefundMethod = "", "—", MethodDisplay(_selectedRefundMethod))
            _lblMethod.ForeColor = If(_selectedRefundMethod = "", Theme.N500, Theme.Brand800)
        End If
        If _lblTotal IsNot Nothing Then _lblTotal.Text = Fmt.Peso(total)
        If _summaryList IsNot Nothing Then
            Dim lineCount As Integer = _items.Where(Function(i) i.SelectedQty > 0).Count()
            _summaryList.AutoScrollMinSize = New Size(0, lineCount * SummaryLineH)
            _summaryList.Invalidate()
        End If
    End Sub

    ' ── Returned-lines list in the summary card ───────────────────────────────
    ' Painted rather than built from controls: it is redrawn on every tick and
    ' quantity change, and painting leaves nothing behind to dispose.
    Private Shared ReadOnly SummaryLineH As Integer = Theme.Dense(40, 36)

    Private Shared Sub PaintSummaryList(sender As Object, e As PaintEventArgs)
        Dim p = CType(sender, Panel)
        Dim g = e.Graphics
        g.Clear(p.BackColor)
        Dim sel = If(_items, New List(Of ReturnItem)).Where(Function(i) i.SelectedQty > 0).ToList()

        If sel.Count = 0 Then
            TextRenderer.DrawText(g, "No items ticked yet. Tick an item on the left to add it here.",
                                  Theme.FontSmall, New Rectangle(0, 4, p.ClientSize.Width, 40), Theme.N500,
                                  TextFormatFlags.Left Or TextFormatFlags.Top Or TextFormatFlags.WordBreak)
            Return
        End If

        Dim y As Integer = p.AutoScrollPosition.Y
        Dim w As Integer = p.ClientSize.Width
        Dim amtW As Integer = 96
        Dim half As Integer = SummaryLineH \ 2
        For Each it In sel
            If y + SummaryLineH >= 0 AndAlso y <= p.ClientSize.Height Then
                ' Line 1: product name, refund amount on the right.
                TextRenderer.DrawText(g, it.Name, Theme.FontBodyStrong,
                                      New Rectangle(0, y + 2, w - amtW - 4, half), Theme.N900,
                                      TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or
                                      TextFormatFlags.EndEllipsis Or TextFormatFlags.NoPrefix)
                TextRenderer.DrawText(g, Fmt.Peso(LinePaid(it)), Theme.FontBodyStrong,
                                      New Rectangle(w - amtW, y + 2, amtW, half), Theme.N900,
                                      TextFormatFlags.Right Or TextFormatFlags.VerticalCenter)
                ' Line 2: quantity at the paid unit price.
                TextRenderer.DrawText(g, "Qty " & it.SelectedQty & " × " & Fmt.Peso(it.UnitPrice),
                                      Theme.FontSmall, New Rectangle(0, y + half - 1, w, half - 2), Theme.N600,
                                      TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPrefix)
                Using pen As New Pen(Theme.N100)
                    g.DrawLine(pen, 0, y + SummaryLineH - 1, w, y + SummaryLineH - 1)
                End Using
            End If
            y += SummaryLineH
        Next
    End Sub

    ' =========================================================================
    '  3. REFUND METHOD BAR  (wired — click tracks _selectedRefundMethod)
    ' =========================================================================
    ''' <summary>
    ''' Readable spelling of a stored refund_method enum value.
    ''' </summary>
    ''' <remarks>
    ''' The column stores 'CardReversal'; a person reading a receipt or an
    ''' activity-log entry should see "Card Reversal". Keeping the two apart is
    ''' what lets the stored value match the enum exactly. Shared with the
    ''' refund slip Sales History reprints (ReceiptDocs).
    ''' </remarks>
    Private Shared Function MethodDisplay(stored As String) As String
        Return ReceiptDocs.RefundMethodDisplay(stored)
    End Function

    Private Shared Function BuildMethodBar() As Control
        Dim host As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Padding = New Padding(0, Theme.S3, 0, 0)}
        Dim layout As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1,
            .BackColor = Theme.Clear, .Margin = New Padding(0), .Padding = New Padding(0)
        }
        ' Two methods. Store Credit was removed because nothing tracked a
        ' credit balance, and Card Reversal (Dec 2026) because the store takes
        ' no cards. Both enum values stay in the database so old refunds
        ' recorded that way still read back.
        For i = 0 To 1
            layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        Next
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        ' The method name passed here is written straight into returns.
        ' refund_method, which is enum('Cash','CardReversal','EWallet',
        ' 'StoreCredit') -- no spaces, no hyphen. This used to pass the display
        ' spelling ("Card Reversal", "E-Wallet", "Store Credit"); MySQL is not
        ' running in STRICT mode here, so rather than failing it silently stored
        ' the empty string. Every non-cash refund lost its method, and the
        ' accountant's reports (which match on the method text) could not
        ' classify them. Only "Cash" ever round-tripped, because it happens to
        ' be spelled the same either way.
        _btnCash = MakePayBtn("Cash", Icons.Calculator, 0, "Cash")
        _btnWallet = MakePayBtn("E-Wallet", Icons.Phone, Theme.S2, "EWallet")

        ' Nothing is selected until a receipt is looked up; LookupReceipt then
        ' pre-selects the method the sale was paid with.
        SelectMethod(_selectedRefundMethod)

        layout.Controls.Add(_btnCash, 0, 0)
        layout.Controls.Add(_btnWallet, 1, 0)

        host.Controls.Add(layout)
        Return host
    End Function

    ''' <summary>
    ''' One refund-method choice. The method name and its normal icon ride on
    ''' Tag so SelectMethod can restore the icon when it is deselected.
    ''' </summary>
    Private Shared Function MakePayBtn(text As String, glyph As String, leftMargin As Integer,
                                       methodName As String) As AppButton
        Dim btn As New AppButton With {
            .Text = text, .Glyph = glyph, .Kind = ButtonVariant.Secondary, .ButtonSize = AppButtonSize.PosPay,
            .Margin = New Padding(leftMargin, 0, 0, 0), .Dock = DockStyle.Fill,
            .Tag = (methodName, glyph)
        }
        Tips.Set(btn, "Refund by " & MethodDisplay(methodName))
        AddHandler btn.Click, Sub() SelectMethod(methodName)
        Return btn
    End Function

    ''' <summary>
    ''' Makes methodName ("Cash", "EWallet", or "" for none) the refund method.
    ''' The chosen button turns solid brand with a check mark in place of its
    ''' icon; the other stays outlined. The summary card repeats the choice.
    ''' </summary>
    Private Shared Sub SelectMethod(methodName As String)
        _selectedRefundMethod = If(methodName, "")
        For Each b In {_btnCash, _btnWallet}
            If b Is Nothing Then Continue For
            Dim info = CType(b.Tag, (method As String, glyph As String))
            Dim isSel As Boolean = (info.method = _selectedRefundMethod)
            b.Kind = If(isSel, ButtonVariant.Primary, ButtonVariant.Secondary)
            b.Glyph = If(isSel, Icons.Check, info.glyph)
            b.AccessibleName = b.Text & If(isSel, " (selected)", "")
        Next
        Recalc()
    End Sub

    ''' <summary>
    ''' The refund method that matches how a sale was paid: e-wallet sales are
    ''' refunded to the e-wallet; cash and cheque sales (a cheque is never
    ''' "reversed" at the counter) are refunded in cash.
    ''' </summary>
    Private Shared Function RefundMethodForSale(methodType As String, methodName As String) As String
        Dim t As String = If(methodType, "").Trim()
        If t <> "" Then
            Return If(t.Equals("Reference", StringComparison.OrdinalIgnoreCase), "EWallet", "Cash")
        End If
        ' Un-migrated database (no payment_methods.type): judge by the name.
        Dim n As String = If(methodName, "").Trim().ToLowerInvariant()
        If n = "" Then Return "Cash"
        If n.Contains("cash") AndAlso Not n.Contains("gcash") Then Return "Cash"
        If n.Contains("cheque") OrElse n.Contains("check") Then Return "Cash"
        Return "EWallet"
    End Function

    ' =========================================================================
    '  4. ACTION BAR  (all buttons wired)
    ' =========================================================================
    Private Shared Function BuildActionBar() As Control
        Dim host As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Padding = New Padding(0, Theme.S2, 0, 0)}
        Dim layout As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 4, .RowCount = 1,
            .BackColor = Theme.Clear, .Margin = New Padding(0), .Padding = New Padding(0)
        }
        layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 18.0F))
        layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 18.0F))
        layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 26.0F))
        layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 38.0F))
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        ' CANCEL
        Dim btnCancel = MakeBarBtn("Cancel", ButtonVariant.DangerGhost, Icons.Close, 0,
                                   "Start over: clear the receipt and every selection")
        AddHandler btnCancel.Click, Sub() LoadReturns(_mainContainer)
        layout.Controls.Add(btnCancel, 0, 0)

        ' CLEAR — reset all selections, keep the loaded receipt
        Dim btnClear = MakeBarBtn("Clear", ButtonVariant.Secondary, Icons.Sync, Theme.S2,
                                  "Untick every item but keep this receipt")
        AddHandler btnClear.Click,
            Sub()
                If _items Is Nothing OrElse _items.Count = 0 Then Return
                For Each it In _items : it.SelectedQty = 0 : Next
                RebuildRows()
                Recalc()
            End Sub
        layout.Controls.Add(btnClear, 1, 0)

        ' PRINT SLIP
        Dim btnPrint = MakeBarBtn("Print Slip", ButtonVariant.Secondary, Icons.Print, Theme.S2,
                                  "Preview the last refund slip, or a draft of the current selection")
        AddHandler btnPrint.Click, Sub() PrintSlip()
        layout.Controls.Add(btnPrint, 2, 0)

        ' PROCESS REFUND
        Dim btnProcess = MakeBarBtn("Process Refund", ButtonVariant.Primary, Icons.Returns, Theme.S2,
                                    "Confirm, get Admin approval and pay the refund")
        AddHandler btnProcess.Click, Sub() ProcessRefund()
        layout.Controls.Add(btnProcess, 3, 0)

        host.Controls.Add(layout)
        Return host
    End Function

    Private Shared Function MakeBarBtn(text As String, kind As ButtonVariant, glyph As String,
                                       leftMargin As Integer, tip As String) As AppButton
        Dim btn As New AppButton With {
            .Text = text, .Kind = kind, .Glyph = glyph, .ButtonSize = AppButtonSize.PosAction,
            .Dock = DockStyle.Fill, .Margin = New Padding(leftMargin, 0, 0, 0)
        }
        Tips.Set(btn, tip)
        Return btn
    End Function

    ' =========================================================================
    '  DB — LOOKUP RECEIPT
    ' =========================================================================
    Private Shared Sub LookupReceipt(saleNo As String)
        If _rowsHost Is Nothing Then Return

        ' Strip common prefixes customers might type
        saleNo = saleNo.TrimStart("#"c).Trim()

        _rowsHost.SuspendLayout()
        _rowsHost.Controls.Clear()
        _rowsHost.Controls.Add(MakeEmptyPlaceholder("Searching…", "", Icons.Search))
        _rowsHost.ResumeLayout()
        _rowsHost.Refresh()

        Dim newItems As New List(Of ReturnItem)
        Dim foundSaleId As Integer = 0
        Dim foundSaleNo As String = ""
        Dim saleMethodType As String = ""
        Dim saleMethodName As String = ""

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                ' payment_methods.type arrived with a migration; without it the
                ' method is judged by its name (RefundMethodForSale).
                Dim hasType As Boolean = SupplierPayments.ColumnExists(conn, "payment_methods", "type")
                Using cmd As New MySqlCommand(
                    "SELECT s.sale_id, s.sale_no, s.sale_datetime, " &
                    "si.sale_item_id, si.product_id, si.qty, si.unit_price, si.line_total, " &
                    "s.total AS sale_total, " &
                    "pm.name AS method_name, " &
                    If(hasType, "pm.type", "NULL") & " AS method_type, " &
                    "(SELECT SUM(si2.line_total) FROM sale_items si2 " &
                    "  WHERE si2.sale_id = s.sale_id) AS lines_total, " &
                    "(si.qty - COALESCE(r.returned_qty, 0)) AS returnable_qty, " &
                    "p.name AS product_name, p.sku, p.color_hex " &
                    "FROM sales s " &
                    "JOIN sale_items si ON s.sale_id=si.sale_id " &
                    "JOIN products p ON si.product_id=p.product_id " &
                    "LEFT JOIN payment_methods pm ON pm.method_id = s.method_id " &
                    "LEFT JOIN (SELECT sale_item_id, SUM(qty_returned) AS returned_qty " &
                    "           FROM return_items GROUP BY sale_item_id) r " &
                    "       ON r.sale_item_id = si.sale_item_id " &
                    "WHERE s.sale_no=@sno AND s.status IN ('Completed','Partially Refunded') " &
                    "  AND (si.qty - COALESCE(r.returned_qty, 0)) > 0 " &
                    "ORDER BY si.sale_item_id", conn)
                    cmd.Parameters.AddWithValue("@sno", saleNo)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            If foundSaleId = 0 Then
                                foundSaleId = CInt(rdr("sale_id"))
                                foundSaleNo = rdr("sale_no").ToString()
                                saleMethodName = If(IsDBNull(rdr("method_name")), "", rdr("method_name").ToString())
                                saleMethodType = If(IsDBNull(rdr("method_type")), "", rdr("method_type").ToString())
                            End If
                            Dim colorHex As String = If(IsDBNull(rdr("color_hex")), "", rdr("color_hex").ToString().Trim())
                            Dim swatch As Color = Theme.N350
                            Try
                                If colorHex.StartsWith("#") Then swatch = ColorTranslator.FromHtml(colorHex)
                            Catch : End Try

                            ' What was actually PAID per unit, not the shelf
                            ' price - see StoreSettings.PaidUnitPrice. The line's
                            ' own total / qty is the base, so a price changed on
                            ' that line is honoured; the sale-level discount
                            ' (promo, Senior/PWD) then comes from total / lines.
                            Dim lineQty As Integer = CInt(rdr("qty"))
                            Dim lineBase As Decimal = If(lineQty > 0 AndAlso Not IsDBNull(rdr("line_total")),
                                                         CDec(rdr("line_total")) / lineQty,
                                                         CDec(rdr("unit_price")))
                            Dim paidUnit As Decimal = StoreSettings.PaidUnitPrice(
                                lineBase,
                                CDec(rdr("sale_total")),
                                If(IsDBNull(rdr("lines_total")), 0D, CDec(rdr("lines_total"))))

                            newItems.Add(New ReturnItem With {
                                .SaleItemId = CInt(rdr("sale_item_id")),
                                .ProductId = CInt(rdr("product_id")),
                                .Sku = rdr("sku").ToString(),
                                .Name = rdr("product_name").ToString(),
                                .Swatch = swatch,
                                .UnitPrice = paidUnit,
                                .Qty = CInt(rdr("returnable_qty")),
                                .SelectedQty = 0
                            })
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Database error: " & ErrorLog.ForUser(ex), "Lookup Failed", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try

        _rowsHost.SuspendLayout()
        _rowsHost.Controls.Clear()

        If foundSaleId = 0 Then
            _saleId = 0
            _saleNo = ""
            _items = New List(Of ReturnItem)()
            _rowsHost.Controls.Add(MakeEmptyPlaceholder($"No completed sale found for #{saleNo}.",
                "Check the number on the receipt. Voided and fully refunded sales cannot be returned.", Icons.Search))
            If _lblLoaded IsNot Nothing Then _lblLoaded.Text = ""
            If _receiptBox IsNot Nothing Then _receiptBox.ErrorText = "No completed sale with that number."
            SelectMethod("")
        Else
            _saleId = foundSaleId
            _saleNo = foundSaleNo
            _items = newItems
            ' Refund the way the customer paid (cheque sales -> Cash); the
            ' cashier can still pick the other method.
            SelectMethod(RefundMethodForSale(saleMethodType, saleMethodName))

            For Each it In _items
                _rowsHost.Controls.Add(BuildReturnRow(it))
            Next
            ' Reverse z-order so first item shows on top
            For i = _rowsHost.Controls.Count - 1 To 0 Step -1
                _rowsHost.Controls.SetChildIndex(_rowsHost.Controls(i), _rowsHost.Controls.Count - 1 - i)
            Next

            If _lblLoaded IsNot Nothing Then
                ' Say how the sale was paid, so the pre-selected refund method
                ' is explained rather than a guess the cashier has to trust.
                _lblLoaded.Text = "Loaded #" & _saleNo & "  ·  " & newItems.Count & " item(s)" &
                    If(saleMethodName = "", "", "  ·  paid by " & saleMethodName)
            End If
        End If

        _rowsHost.ResumeLayout()
        _rowsHost.Invalidate(True)
        Recalc()
    End Sub

    ' ── Rebuild rows after CLEAR (keep loaded receipt, reset qtys) ────────────
    Private Shared Sub RebuildRows()
        If _rowsHost Is Nothing OrElse _items Is Nothing Then Return
        _rowsHost.SuspendLayout()
        _rowsHost.Controls.Clear()
        If _items.Count = 0 Then
            _rowsHost.Controls.Add(MakeEmptyPlaceholder("Look up a receipt to see returnable items.",
                                                        "Type or scan the receipt number above."))
        Else
            For Each it In _items
                _rowsHost.Controls.Add(BuildReturnRow(it))
            Next
            For i = _rowsHost.Controls.Count - 1 To 0 Step -1
                _rowsHost.Controls.SetChildIndex(_rowsHost.Controls(i), _rowsHost.Controls.Count - 1 - i)
            Next
        End If
        _rowsHost.ResumeLayout()
        _rowsHost.Invalidate(True)
    End Sub

    ' =========================================================================
    '  DB — PROCESS REFUND  (full InnoDB transaction)
    ' =========================================================================
    Private Shared Sub ProcessRefund()
        If Not Permissions.Require(Permissions.RefundSale, "process a refund") Then Return
        ' Guards
        If _saleId <= 0 Then
            AppModal.Show("Please look up a receipt first.", "No Receipt Loaded",
                MessageBoxButtons.OK, MessageBoxIcon.Warning) : Return
        End If

        Dim selectedItems = _items.Where(Function(i) i.SelectedQty > 0).ToList()
        If selectedItems.Count = 0 Then
            AppModal.Show("No items are ticked for return." & vbCrLf & vbCrLf &
                          "Tick each item the customer is bringing back and set its quantity, then press Process Refund again.",
                          "Nothing Selected", MessageBoxButtons.OK, MessageBoxIcon.Warning) : Return
        End If

        If _selectedRefundMethod <> "Cash" AndAlso _selectedRefundMethod <> "EWallet" Then
            AppModal.Show("No refund method is selected." & vbCrLf & vbCrLf &
                          "Choose Cash or E-Wallet below the item list, then press Process Refund again.",
                          "Choose a Refund Method", MessageBoxButtons.OK, MessageBoxIcon.Warning) : Return
        End If

        Dim totalRefund As Decimal = RefundSubtotal(selectedItems)
        Dim reason As String = If(_reasonIdx >= 0 AndAlso _reasonIdx < ReturnReasons.Length,
                                   ReturnReasons(_reasonIdx), "Other")

        ' An e-wallet refund is a transfer the cashier sends from the store's
        ' wallet; its reference number is what proves it was sent.
        Dim walletRef As String = ""
        If _selectedRefundMethod = "EWallet" Then
            walletRef = AskWalletReference(totalRefund)
            If walletRef Is Nothing Then Return
        End If

        ' Confirm
        Dim msg As String =
            $"Refund Summary:{vbCrLf}" &
            $"  Receipt:   #{_saleNo}{vbCrLf}" &
            $"  Items:      {selectedItems.Sum(Function(i) i.SelectedQty)} unit(s), {selectedItems.Count} line(s){vbCrLf}" &
            $"  Method:    {MethodDisplay(_selectedRefundMethod)}{vbCrLf}" &
            If(walletRef = "", "", $"  Reference: {walletRef}{vbCrLf}") &
            $"  TOTAL:     {Fmt.Peso(totalRefund)}{vbCrLf}{vbCrLf}" &
            "Process this refund?"

        If Not AppModal.Confirm(msg, "Confirm Refund", "Process Refund", danger:=True) Then
            Return
        End If

        ' A refund pays money out of the drawer just like a void does, and voids
        ' already need an Admin. Without the same check here, "refund it in
        ' full" was the way around the void approval.
        Dim approval As AdminApprovalModal.Result = AdminApprovalModal.Show(
            "Approve Refund",
            ChrW(8369) & " " & totalRefund.ToString("N2") & " back to the customer for receipt #" &
            _saleNo & ". An Admin must approve this.",
            "Approve refund")
        If approval Is Nothing Then Return

        Dim returnNo As String = DocNumber.Generate("RTN-")
        Dim committed As Boolean = False

        Try
            Dim lineAmounts As List(Of Decimal) =
                CommitRefund(_saleId, _saleNo, selectedItems, _selectedRefundMethod, walletRef,
                             reason, returnNo, totalRefund)
            committed = True

            ' Refunds move cash out of the drawer; without this the log
            ' showed the sale but never the money going back.
            Dim logLine As String =
                returnNo & " against " & _saleNo & " — " &
                ChrW(8369) & totalRefund.ToString("N2") &
                " via " & MethodDisplay(_selectedRefundMethod) &
                If(walletRef = "", "", " ref " & walletRef) &
                If(reason = "", "", " (" & reason & ")") &
                " | Approved by: " & approval.AdminName & " | Note: " & approval.Reason
            If logLine.Length > 255 Then logLine = logLine.Substring(0, 255)
            ActivityLog.Record("SALE_REFUND", "sale", CInt(_saleId), logLine)

            ' Snapshot for PRINT SLIP before the screen resets.
            _lastRtnNo = returnNo
            _lastRtnSaleNo = _saleNo
            _lastRtnMethod = _selectedRefundMethod
            _lastRtnRef = walletRef
            _lastRtnReason = reason
            _lastRtnTotal = totalRefund
            _lastRtnAt = DateTime.Now
            _lastRtnLines.Clear()
            For snapIdx = 0 To selectedItems.Count - 1
                _lastRtnLines.Add((selectedItems(snapIdx).Name,
                                   selectedItems(snapIdx).SelectedQty,
                                   lineAmounts(snapIdx)))
            Next

            ' Reset the screen, then confirm with a toast (a modal here only
            ' added a click between refunds).
            LoadReturns(_mainContainer)
            Toast.Success(_mainContainer, "Refund " & returnNo & " processed. " & Fmt.Peso(totalRefund) & " refunded.")

        Catch ex As Exception
            If committed Then
                ' The money moved and stock was restored; only the follow-up work
                ' (receipt snapshot, dialog, screen reset) failed. Saying "failed"
                ' here would invite a second refund for the same items.
                AppModal.Show(
                    "Refund " & returnNo & " was processed, but the screen could not be refreshed:" &
                    Environment.NewLine & ErrorLog.ForUser(ex) & Environment.NewLine & Environment.NewLine &
                    "Do NOT process this refund again - reopen Returns to continue.",
                    "Refund Processed", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Else
                AppModal.Show("Failed to process refund: " & ErrorLog.ForUser(ex), "Refund Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error)
            End If
        End Try
    End Sub

    ' =========================================================================
    '  DB — SAVE A REFUND  (one InnoDB transaction; no UI)
    ' =========================================================================
    ''' <summary>
    ''' Saves an approved refund: re-checks what is still returnable with the
    ''' sale locked, writes returns + return_items, restores stock and sets the
    ''' sale's status. Throws (after rolling back) when anything fails.
    ''' </summary>
    ''' <param name="method">Stored refund_method: "Cash" or "EWallet".</param>
    ''' <param name="walletRef">Digits-only e-wallet reference, or "" for Cash.</param>
    ''' <param name="totalRefund">In: the refund. Out: the same, or trimmed by
    ''' a few centavos to what is left to refund on the sale.</param>
    ''' <returns>The per-line refund amounts, in the order of selectedItems.</returns>
    ''' <remarks>
    ''' Kept free of dialogs so the money path can be tested on its own. The
    ''' caller does the confirmation, Admin approval and activity log.
    ''' </remarks>
    Friend Shared Function CommitRefund(saleId As Integer, saleNo As String,
                                        selectedItems As List(Of ReturnItem),
                                        method As String, walletRef As String,
                                        reason As String, returnNo As String,
                                        ByRef totalRefund As Decimal) As List(Of Decimal)
        Dim committed As Boolean = False
        Using conn = Db.GetConnection()
            conn.Open()
            ' returns.refund_reference arrived with migration 26; an older
            ' database saves the refund without it (the reference is still in
            ' the activity log).
            Dim hasRefCol As Boolean = SupplierPayments.ColumnExists(conn, "returns", "refund_reference")
            Dim tx = conn.BeginTransaction()
            Try
                ' 0. Re-check what is still returnable, with the sale row locked.
                '    The list on screen was read before the confirmation dialog,
                '    so a refund raised on another till in between would let the
                '    same units be refunded twice and restocked twice.
                Using cmd As New MySqlCommand(
                    "SELECT status FROM sales WHERE sale_id = @sid FOR UPDATE", conn, tx)
                    cmd.Parameters.AddWithValue("@sid", saleId)
                    Dim st = cmd.ExecuteScalar()
                    If st Is Nothing OrElse IsDBNull(st) Then
                        Throw New Exception("That sale no longer exists.")
                    End If
                    Dim liveStatus As String = st.ToString()
                    If liveStatus <> "Completed" AndAlso liveStatus <> "Partially Refunded" Then
                        Throw New Exception("Sale #" & saleNo & " is now marked '" & liveStatus &
                                            "' and can no longer be refunded.")
                    End If
                End Using

                For Each chk In selectedItems
                    If chk.SelectedQty < 1 Then
                        Throw New Exception(chk.Name & ": the return quantity must be at least 1.")
                    End If
                    Dim stillReturnable As Integer
                    Using cmd As New MySqlCommand(
                        "SELECT si.qty - COALESCE(SUM(ri.qty_returned), 0) " &
                        "FROM sale_items si " &
                        "LEFT JOIN return_items ri ON ri.sale_item_id = si.sale_item_id " &
                        "WHERE si.sale_item_id = @siid GROUP BY si.sale_item_id, si.qty", conn, tx)
                        cmd.Parameters.AddWithValue("@siid", chk.SaleItemId)
                        Dim o = cmd.ExecuteScalar()
                        stillReturnable = If(o Is Nothing OrElse IsDBNull(o), 0, Convert.ToInt32(o))
                    End Using
                    If chk.SelectedQty > stillReturnable Then
                        Throw New Exception(
                            chk.Name & " has already been refunded elsewhere." & vbCrLf &
                            "Requested " & chk.SelectedQty & ", only " & stillReturnable &
                            " still returnable. Re-scan the receipt and try again.")
                    End If
                Next

                ' Never pay out more than the sale took in. Per-unit paid
                ' prices are exact, but each refund rounds to the centavo, so
                ' several partial refunds of one sale can drift a few centavos
                ' over. That drift is trimmed; anything bigger means the
                ' figures are wrong and the refund is refused.
                Dim remaining As Decimal
                Using cmd As New MySqlCommand(
                    "SELECT s.total - COALESCE((SELECT SUM(r.total_refund) FROM returns r " &
                    "                           WHERE r.sale_id = s.sale_id), 0) " &
                    "FROM sales s WHERE s.sale_id = @sid", conn, tx)
                    cmd.Parameters.AddWithValue("@sid", saleId)
                    remaining = Convert.ToDecimal(cmd.ExecuteScalar())
                End Using
                If totalRefund > remaining Then
                    If totalRefund - remaining > 0.05D Then
                        Throw New Exception(
                            "This refund (" & ChrW(8369) & totalRefund.ToString("N2") & ") is more than is left " &
                            "to refund on sale #" & saleNo & " (" & ChrW(8369) & Math.Max(0D, remaining).ToString("N2") & ")." &
                            vbCrLf & "Re-scan the receipt and try again.")
                    End If
                    totalRefund = Math.Max(0D, remaining)
                End If

                ' 1. INSERT into returns
                Dim returnId As Integer
                ' restocking_fee_pct is always 0 now; refund_reference holds the
                ' e-wallet transfer number and is NULL for cash.
                Using cmd As New MySqlCommand(
                    "INSERT INTO returns (return_no, sale_id, processed_by, return_datetime, " &
                    "reason, refund_method, " & If(hasRefCol, "refund_reference, ", "") &
                    "restocking_fee_pct, total_refund) " &
                    "VALUES (@rno, @sid, @uid, NOW(), @reason, @method, " & If(hasRefCol, "@ref, ", "") &
                    "0, @total)", conn, tx)
                    cmd.Parameters.AddWithValue("@rno", returnNo)
                    cmd.Parameters.AddWithValue("@sid", saleId)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    cmd.Parameters.AddWithValue("@reason", reason)
                    cmd.Parameters.AddWithValue("@method", method)
                    If hasRefCol Then
                        cmd.Parameters.AddWithValue("@ref",
                            If(method = "EWallet" AndAlso Not String.IsNullOrEmpty(walletRef),
                               CObj(walletRef), DBNull.Value))
                    End If
                    cmd.Parameters.AddWithValue("@total", totalRefund)
                    cmd.ExecuteNonQuery()
                End Using

                ' Get the new return_id
                Using cmd As New MySqlCommand("SELECT LAST_INSERT_ID()", conn, tx)
                    returnId = CInt(cmd.ExecuteScalar())
                End Using

                ' 2. For each selected item: INSERT return_items + restore stock
                Dim lineAmounts = LineRefunds(selectedItems, totalRefund)
                For itemIdx = 0 To selectedItems.Count - 1
                    Dim it = selectedItems(itemIdx)
                    Dim refundAmt As Decimal = lineAmounts(itemIdx)

                    Using cmd As New MySqlCommand(
                        "INSERT INTO return_items (return_id, sale_item_id, qty_returned, refund_amount) " &
                        "VALUES (@rid, @siid, @qty, @amt)", conn, tx)
                        cmd.Parameters.AddWithValue("@rid", returnId)
                        cmd.Parameters.AddWithValue("@siid", it.SaleItemId)
                        cmd.Parameters.AddWithValue("@qty", it.SelectedQty)
                        cmd.Parameters.AddWithValue("@amt", refundAmt)
                        cmd.ExecuteNonQuery()
                    End Using

                    ' Restore stock
                    Using cmd As New MySqlCommand(
                        "UPDATE products SET stock_qty=stock_qty+@qty WHERE product_id=@pid", conn, tx)
                        cmd.Parameters.AddWithValue("@qty", it.SelectedQty)
                        cmd.Parameters.AddWithValue("@pid", it.ProductId)
                        cmd.ExecuteNonQuery()
                    End Using

                    ' Log the stock movement for the audit trail (mirrors Sale / Void)
                    Using cmd As New MySqlCommand(
                        "INSERT INTO stock_movements (product_id, user_id, movement_type, qty_change, reference_type, reference_id, note, created_at) " &
                        "VALUES (@pid, @uid, 'Adjustment', @qc, 'return', @rid, 'Return of sale', NOW())", conn, tx)
                        cmd.Parameters.AddWithValue("@pid", it.ProductId)
                        cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                        cmd.Parameters.AddWithValue("@qc", it.SelectedQty)
                        cmd.Parameters.AddWithValue("@rid", returnId)
                        cmd.ExecuteNonQuery()
                    End Using
                Next

                ' Mark the sale Refunded (all units returned) or Partially Refunded.
                ' The just-inserted return_items rows are visible in this same transaction.
                Dim soldQty As Integer = 0
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(qty),0) FROM sale_items WHERE sale_id=@sid", conn, tx)
                    cmd.Parameters.AddWithValue("@sid", saleId)
                    soldQty = CInt(cmd.ExecuteScalar())
                End Using
                Dim returnedQty As Integer = 0
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(ri.qty_returned),0) FROM return_items ri " &
                    "JOIN sale_items si ON ri.sale_item_id=si.sale_item_id " &
                    "WHERE si.sale_id=@sid", conn, tx)
                    cmd.Parameters.AddWithValue("@sid", saleId)
                    returnedQty = CInt(cmd.ExecuteScalar())
                End Using
                Dim newStatus As String = If(returnedQty >= soldQty, "Refunded", "Partially Refunded")
                Using cmd As New MySqlCommand(
                    "UPDATE sales SET status=@st WHERE sale_id=@sid", conn, tx)
                    cmd.Parameters.AddWithValue("@st", newStatus)
                    cmd.Parameters.AddWithValue("@sid", saleId)
                    cmd.ExecuteNonQuery()
                End Using

                tx.Commit()
                committed = True
                Return lineAmounts

            Catch
                ' Only roll back work that is still open. Once the commit has
                ' landed the refund is final, and rolling back here would throw
                ' over it and report a successful refund as a failure.
                If Not committed Then tx.Rollback()
                Throw
            End Try
        End Using
    End Function

    ' Asks for the e-wallet transfer's reference number: digits only, the same
    ' 6-20 digits a sale's E-Wallet payment takes. Spaces and dashes copied
    ' from a phone screen are dropped. Returns Nothing if the cashier cancels.
    Private Shared Function AskWalletReference(amount As Decimal) As String
        Dim lead As String = "Send " & Fmt.Peso(amount) & " to the customer's e-wallet, then enter the " &
                             "transfer's reference number (digits only, " &
                             PaymentPromptModal.RefMinDigits & "–" & PaymentPromptModal.RefMaxDigits & ")."
        Dim message As String = lead
        Dim typed As String = ""
        Do
            Dim raw As String = AppModal.Prompt(message, "E-Wallet Refund Reference", typed,
                                                "e.g. 1234567890", "Continue",
                                                "Enter the reference number.")
            If raw Is Nothing Then Return Nothing
            typed = raw.Trim()
            Dim cleaned As String = typed.Replace(" ", "").Replace("-", "")
            If PaymentPromptModal.IsValidDigitRef(cleaned) Then Return cleaned
            message = lead & vbCrLf & vbCrLf & "“" & typed & "” is not valid: use digits only, " &
                      PaymentPromptModal.RefMinDigits & " to " & PaymentPromptModal.RefMaxDigits & " of them."
        Loop
    End Function

    ' =========================================================================
    '  PRINT SLIP — reprint the last processed refund, or preview the current
    '  selection if no refund has been processed yet this session.
    ' =========================================================================
    Private Shared Sub PrintSlip()
        Dim lines As New List(Of ReceiptPrinter.RLine)
        ' Header, processed-refund body and footer come from ReceiptDocs, the
        ' same layout Sales History uses to reprint a refund.
        ReceiptDocs.AddSlipHeader(lines)

        If Not String.IsNullOrEmpty(_lastRtnNo) Then
            Dim slip As New ReceiptDocs.RefundSlip With {
                .ReturnNo = _lastRtnNo, .SaleNo = _lastRtnSaleNo, .At = _lastRtnAt,
                .ProcessedBy = Session.CurrentFullName, .Reason = _lastRtnReason,
                .Method = _lastRtnMethod, .Reference = _lastRtnRef,
                .Subtotal = _lastRtnTotal, .Total = _lastRtnTotal}
            For Each it In _lastRtnLines
                slip.Lines.Add((it.name, it.qty, it.amt))
            Next
            ReceiptDocs.AddRefundSlipBody(lines, slip)
        ElseIf _saleId > 0 AndAlso _items IsNot Nothing AndAlso _items.Any(Function(i) i.SelectedQty > 0) Then
            ' Draft preview of the current selection (not yet processed).
            Dim sel = _items.Where(Function(i) i.SelectedQty > 0).ToList()
            Dim total As Decimal = RefundSubtotal(sel)
            lines.Add(New ReceiptPrinter.RLine("** DRAFT — NOT PROCESSED **", , ReceiptPrinter.LineStyle.Muted))
            lines.Add(New ReceiptPrinter.RLine("Orig. Receipt:", _saleNo))
            lines.Add(New ReceiptPrinter.RLine("Method:",
                If(_selectedRefundMethod = "", "(not chosen)", MethodDisplay(_selectedRefundMethod))))
            lines.Add(ReceiptPrinter.Divider())
            For Each it In sel
                lines.Add(New ReceiptPrinter.RLine(it.Name, "", ReceiptPrinter.LineStyle.Bold))
                lines.Add(New ReceiptPrinter.RLine("  qty " & it.SelectedQty.ToString(),
                                                   "₱ " & LinePaid(it).ToString("N2")))
            Next
            lines.Add(ReceiptPrinter.DoubleDivider())
            lines.Add(ReceiptPrinter.Total("REFUND", "₱ " & total.ToString("N2")))
            lines.Add(ReceiptPrinter.DoubleDivider())
        Else
            AppModal.Show("Process a refund or select items first.",
                            "Nothing to Print", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If

        ReceiptDocs.AddSlipFooter(lines)
        ReceiptPrinter.Preview("Return Slip", lines)
    End Sub

End Class