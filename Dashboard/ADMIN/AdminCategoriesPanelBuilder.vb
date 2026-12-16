Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  AdminCategoriesPanelBuilder  —  Admin ▸ Categories
'
'  Product CRUD belongs to InventoryItemListPanelBuilder; this screen owns the
'  one thing Inventory does not — the category list itself. Inventory only ever
'  reads categories (to assign and filter), so add / rename / remove live here.
'
'  LAYOUT  mirrors AdminRolesPanelBuilder / AdminUserPanelBuilder:
'    TopRegion (Dock = Top, 72px):
'      └─ TitleBar : "Categories" + Refresh + "+ New Category"
'    TableWrapper (Dock = Fill, 24px side spacers + 16px top/bottom):
'      └─ listArea (BufferedPanel, PanelRenderer card, Dock = Top):
'           ├─ ColHeader   (Dock = Top,    44px)
'           ├─ _scrollHost (Dock = Fill,   AutoScroll)
'           └─ bottomPad   (Dock = Bottom, 12px)
'
'  The card is sized to its content and capped at the viewport, so a short list
'  is not a mostly-empty full-height card and a long one cannot overflow.
'
'  A category in use by any product cannot be deleted — products.category_id
'  references it, and removing it would orphan those rows.
' =============================================================================
Public Class AdminCategoriesPanelBuilder

    ' ── PALETTE  (matches the other ADMIN panels) ────────────────────────────
    Private Shared ReadOnly MintDark As Color = Theme.Dark
    Private Shared ReadOnly MintPrimary As Color = Theme.Primary
    Private Shared ReadOnly MintBg As Color = Theme.PageBg
    Private Shared ReadOnly CardBg As Color = Theme.White
    Private Shared ReadOnly SubText As Color = Theme.SubText
    Private Shared ReadOnly FaintText As Color = Theme.FaintText
    Private Shared ReadOnly RowDivider As Color = Theme.RowDivider
    Private Shared ReadOnly RowHover As Color = Theme.RowHover
    Private Shared ReadOnly AccentRed As Color = Theme.Danger

    Private Shared ReadOnly TintMint As (fore As Color, back As Color) =
        (Theme.Brand700, Theme.SuccessBg)
    Private Shared ReadOnly TintGrey As (fore As Color, back As Color) =
        (Theme.N500, Theme.N100)

    ' ── DATA MODEL ────────────────────────────────────────────────────────────
    Private Class CategoryRecord
        Public CategoryId As Integer
        Public Name As String
        Public ProductCount As Integer
    End Class

    ' ── STATE ─────────────────────────────────────────────────────────────────
    Private Const SIDE_PAD As Integer = 24
    Private Shared ReadOnly ROW_H As Integer = Theme.Dense(64, 54)
    Private Const HDR_H As Integer = 44
    Private Const PAD_TOP As Integer = 4
    Private Const PAD_BOTTOM As Integer = 12

    Private Shared _container As Panel
    Private Shared _scrollHost As Panel
    Private Shared _rows As New List(Of CategoryRecord)
    Private Shared _reflowAttached As Boolean = False

    ' ── Waiting on you / live (Dec 2026) ─────────────────────────────────────
    Private Shared _onlyEmpty As Boolean = False   ' "Empty categories" tile
    Private Shared _lowN As Integer                ' active items at/near restock level
    Private Shared _outN As Integer                ' active items with nothing on hand
    Private Shared _live As Timer

    ' The rows the list shows: all, or only the empty ones.
    Private Shared Function Shown() As List(Of CategoryRecord)
        If Not _onlyEmpty Then Return _rows
        Return _rows.Where(Function(r) r.ProductCount = 0).ToList()
    End Function

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadCategories(container As Panel)
        _container = container
        _onlyEmpty = False
        LoadData()
        Render()
    End Sub

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Sub LoadData()
        _rows.Clear()

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Dim sql As String =
                    "SELECT c.category_id, c.name, COUNT(p.product_id) AS product_count " &
                    "FROM categories c LEFT JOIN products p ON p.category_id = c.category_id " &
                    "GROUP BY c.category_id, c.name ORDER BY c.name ASC"

                Using cmd As New MySqlCommand(sql, conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _rows.Add(New CategoryRecord With {
                                .CategoryId = SafeInt(rdr("category_id")),
                                .Name = SafeStr(rdr("name")),
                                .ProductCount = SafeInt(rdr("product_count"))
                            })
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load categories: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Function SafeInt(o As Object) As Integer
        If o Is Nothing OrElse IsDBNull(o) Then Return 0
        Return Convert.ToInt32(o)
    End Function

    Private Shared Function SafeStr(o As Object) As String
        If o Is Nothing OrElse IsDBNull(o) Then Return ""
        Return o.ToString()
    End Function

    ' Case-insensitive duplicate check. excludeId lets a rename keep its own name.
    ' True when the name is one the POS tab strip / SKU prefix logic recognises.
    Private Shared Function IsPosMappedName(categoryName As String) As Boolean
        Select Case If(categoryName, "").Trim().ToLowerInvariant()
            Case "paint", "paints", "tools", "tool",
                 "thinner", "thinners", "solvent", "solvents",
                 "accessories", "accessory"
                Return True
            Case Else
                Return False
        End Select
    End Function

    ' categories.name is VARCHAR(50) UNIQUE. Checking the length here turns a
    ' raw MySQL truncation error - surfaced as an unactionable 'Database Error'
    ' - into something the admin can act on, matching how payment methods and
    ' other master data validate their names.
    Private Shared Function ValidateCategoryName(name As String) As String
        If String.IsNullOrWhiteSpace(name) Then Return "The category name cannot be empty."
        If name.Length > 50 Then
            Return "Use 50 characters or fewer (that name is " & name.Length.ToString() & ")."
        End If
        Return ""
    End Function

    Private Shared Function NameTaken(name As String, Optional excludeId As Integer = 0) As Boolean
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Dim sql As String = "SELECT COUNT(*) FROM categories WHERE LOWER(name) = LOWER(@n)"
                If excludeId > 0 Then sql &= " AND category_id <> @id"
                Using cmd As New MySqlCommand(sql, conn)
                    cmd.Parameters.AddWithValue("@n", name)
                    If excludeId > 0 Then cmd.Parameters.AddWithValue("@id", excludeId)
                    Return Convert.ToInt32(cmd.ExecuteScalar()) > 0
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not verify the category name: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
            ' Fail closed — never insert a possible duplicate blind.
            Return True
        End Try
    End Function

    ' =========================================================================
    '  RENDER
    ' =========================================================================
    Private Shared Sub Render()
        LiveKit.Unwatch(_live)
        LoadStock()
        _container.SuspendLayout()
        ScreenHost.Clear(_container)
        _reflowAttached = False
        _container.BackColor = MintBg

        Dim tableWrapper As New Panel With {
            .Dock = DockStyle.Fill,
            .BackColor = MintBg,
            .Padding = New Padding(0)
        }

        ' Height follows the row count, capped at the viewport.
        Dim contentH As Integer = If(Shown().Count = 0, 170, Shown().Count * ROW_H)
        Dim cardH As Integer = HDR_H + PAD_TOP + contentH + PAD_BOTTOM + PanelRenderer.ContentInset * 2
        Dim maxH As Integer = _container.ClientSize.Height - 72 - (SUMMARY_H + 12) - LiveKit.StripH - 32
        If maxH > 160 AndAlso cardH > maxH Then cardH = maxH

        Dim listArea As New BufferedPanel With {
            .Dock = DockStyle.Top,
            .Height = cardH,
            .BackColor = MintBg,
            .Padding = New Padding(PanelRenderer.ContentInset)
        }
        AddHandler listArea.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

        _scrollHost = New Panel With {
            .Dock = DockStyle.Fill,
            .BackColor = Theme.Clear,
            .AutoScroll = True,
            .Padding = New Padding(0)
        }

        Dim colHdr As Panel = BuildColHeader()
        colHdr.Dock = DockStyle.Top

        Dim bottomPad As New Panel With {
            .Dock = DockStyle.Bottom,
            .Height = PAD_BOTTOM,
            .BackColor = Theme.Clear
        }

        listArea.Controls.Add(bottomPad)
        listArea.Controls.Add(colHdr)
        listArea.Controls.Add(_scrollHost)
        colHdr.BringToFront()
        _scrollHost.BringToFront()
        _scrollHost.AutoScrollMinSize = New Size(0, 1)

        Dim spacerBottom As New Panel With {.Dock = DockStyle.Bottom, .Height = 16, .BackColor = MintBg}
        Dim spacerTop As New Panel With {.Dock = DockStyle.Top, .Height = 16, .BackColor = MintBg}
        Dim spacerLeft As New Panel With {.Dock = DockStyle.Left, .Width = SIDE_PAD, .BackColor = MintBg}
        Dim spacerRight As New Panel With {.Dock = DockStyle.Right, .Width = SIDE_PAD, .BackColor = MintBg}

        tableWrapper.Controls.Add(listArea)
        tableWrapper.Controls.Add(spacerBottom)
        tableWrapper.Controls.Add(spacerTop)
        tableWrapper.Controls.Add(spacerLeft)
        tableWrapper.Controls.Add(spacerRight)

        Dim topRegion As Panel = BuildTopRegion()
        topRegion.Dock = DockStyle.Top

        Dim tileStrip As Panel = BuildTileStrip()
        tileStrip.Dock = DockStyle.Top

        ' Docked-Top children stack in reverse add order, so the last added
        ' sits nearest the top: table, then tiles, then the title bar.
        _container.Controls.Add(tableWrapper)
        _container.Controls.Add(BuildWaitingStrip())
        _container.Controls.Add(tileStrip)
        _container.Controls.Add(topRegion)

        _container.ResumeLayout()

        PopulateRows()
        ' Live: redraw when categories or the products in them change.
        _live = LiveKit.Watch(_container, tableWrapper, AddressOf LiveSignature,
                              Sub()
                                  LoadData()
                                  Render()
                              End Sub)
    End Sub

    ' =========================================================================
    '  WAITING ON YOU  +  LIVE
    ' =========================================================================
    Private Shared Sub LoadStock()
        _lowN = 0 : _outN = 0
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(" & LowStockAlert.NeedsRestockSql() & "),0) AS low_n, " &
                    "COALESCE(SUM(stock_qty <= 0),0) AS out_n FROM products WHERE is_active = 1", conn)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            _lowN = SafeInt(rdr("low_n"))
                            _outN = SafeInt(rdr("out_n"))
                        End If
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("AdminCategories LoadStock", ex)
        End Try
    End Sub

    Private Shared Function BuildWaitingStrip() As Panel
        Dim empties As Integer = _rows.Where(Function(r) r.ProductCount = 0).Count()
        Dim t1 As Card
        If _onlyEmpty Then
            t1 = LiveKit.WaitTile(Icons.Folder, Tone.Warning,
                empties & If(empties = 1, " empty category", " empty categories"),
                "Showing only these - click to show all", empties > 0, Sub() ToggleEmpty())
        ElseIf empties = 0 Then
            t1 = LiveKit.WaitTile(Icons.Folder, Tone.Warning, "No empty categories",
                "Every category holds products", False, Sub() ToggleEmpty())
        Else
            t1 = LiveKit.WaitTile(Icons.Folder, Tone.Warning,
                empties & If(empties = 1, " empty category", " empty categories"),
                "No products - use or remove them", True, Sub() ToggleEmpty())
        End If

        ' Low stock counts out-of-stock items too (the app's one rule).
        Dim t2 As Card
        If _lowN = 0 Then
            t2 = LiveKit.WaitTile(Icons.Box, Tone.Info, "Stock levels are fine",
                "Nothing at or near its restock level", False, Sub() Go("lowstock"))
        Else
            t2 = LiveKit.WaitTile(Icons.Box, Tone.Info,
                _lowN & If(_lowN = 1, " item", " items") & " low on stock",
                "At or near the restock level - click to list", True, Sub() Go("lowstock"))
        End If

        Dim t3 As Card
        If _outN = 0 Then
            t3 = LiveKit.WaitTile(Icons.Warning, Tone.Danger, "Nothing out of stock",
                "Every active item has stock on hand", False, Sub() Go("outstock"))
        Else
            t3 = LiveKit.WaitTile(Icons.Warning, Tone.Danger,
                _outN & If(_outN = 1, " item", " items") & " out of stock",
                "Nothing on hand - click to list", True, Sub() Go("outstock"))
        End If
        Return LiveKit.StripHost(SIDE_PAD, {t1, t2, t3}, MintBg)
    End Function

    Private Shared Sub ToggleEmpty()
        _onlyEmpty = Not _onlyEmpty
        Render()
    End Sub

    Private Shared Sub Go(key As String)
        LiveKit.Unwatch(_live)
        If AdminDashPanelBuilder.NavigateTo IsNot Nothing Then AdminDashPanelBuilder.NavigateTo(key)
    End Sub

    Private Shared Function LiveSignature() As String
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT CONCAT_WS('|', (SELECT COUNT(*) FROM categories), (SELECT COALESCE(SUM(LENGTH(name)),0) FROM categories), " &
                    "COUNT(*), COALESCE(SUM(category_id),0), COALESCE(SUM(is_active),0), " &
                    "COALESCE(SUM(" & LowStockAlert.NeedsRestockSql() & " AND is_active = 1),0), " &
                    "COALESCE(SUM(stock_qty <= 0 AND is_active = 1),0)) FROM products", conn)
                    Return LiveKit.SigText(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("AdminCategories LiveSignature", ex)
            Return ""
        End Try
    End Function

    ' =========================================================================
    '  SUMMARY TILES  —  the shape of the catalogue at a glance
    ' =========================================================================
    Private Shared ReadOnly SUMMARY_H As Integer = Theme.KpiH

    Private Shared Function BuildTileStrip() As Panel
        Dim bar As New Panel With {
            .Height = SUMMARY_H + 12,
            .BackColor = MintBg,
            .Padding = New Padding(SIDE_PAD, 0, SIDE_PAD, 12)
        }
        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 3, .RowCount = 1,
            .BackColor = Theme.Clear,
            .CellBorderStyle = TableLayoutPanelCellBorderStyle.None
        }
        For i As Integer = 0 To 2
            grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 33.33F))
        Next
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100))

        Dim total As Integer = _rows.Count
        Dim withProducts As Integer = 0
        Dim totalProducts As Integer = 0
        For Each r In _rows
            If r.ProductCount > 0 Then withProducts += 1
            totalProducts += r.ProductCount
        Next
        Dim empties As Integer = total - withProducts

        Dim defs = {
            ("Categories", total.ToString("N0"), "in the catalogue", MintPrimary, ""),
            ("Products Filed", totalProducts.ToString("N0"), "across all categories", MintDark, ""),
            ("Empty", empties.ToString("N0"), "with no products yet", SubText,
             If(empties > 0, "Review", ""))
        }
        For i As Integer = 0 To 2
            Dim d = defs(i)
            Dim card = MakeSummaryCard(d.Item1, d.Item4, d.Item2, d.Item3, d.Item5)
            card.Margin = New Padding(0, 0, If(i < 2, 12, 0), 0)
            grid.Controls.Add(card, i, 0)
        Next
        bar.Controls.Add(grid)
        Return bar
    End Function

    Private Shared Function MakeSummaryCard(caption As String, valueClr As Color,
                                            value As String, subLabel As String,
                                            badgeText As String) As Panel
        Dim v As Label = Nothing
        Dim card As KpiCard = PageKit.SummaryCard(caption, valueClr, If(badgeText <> "", subLabel & " · " & badgeText, subLabel), v)
        v.Text = value
        Return card
    End Function
    ' =========================================================================
    '  TOP REGION  —  72px title bar
    ' =========================================================================
    Private Shared Function BuildTopRegion() As Panel
        Dim region As New Panel With {
            .BackColor = MintBg, .AutoSize = False, .Height = 72
        }

        Dim titleBar As New Panel With {
            .Height = 72, .Dock = DockStyle.Top, .BackColor = Theme.Clear
        }

        Dim lblTitle As New Label With {
            .Text = "Categories",
            .Font = Theme.Bold(28),
            .ForeColor = MintDark,
            .AutoSize = True,
            .Location = New Point(SIDE_PAD, 16)
        }

        Dim btnNew As New Button With {
            .Text = "+  New Category",
            .FlatStyle = FlatStyle.Flat,
            .Cursor = Cursors.Hand,
            .Size = New Size(150, 34),
            .Font = Theme.Semibold(9.5F),
            .BackColor = MintPrimary,
            .ForeColor = Theme.White,
            .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }
        btnNew.FlatAppearance.BorderSize = 0
        AddHandler btnNew.Paint, AddressOf PaintPillButton
        AddHandler btnNew.MouseEnter, Sub()
                                          Motion.FadeBack(btnNew, MintDark)
                                          btnNew.Invalidate()
                                      End Sub
        AddHandler btnNew.MouseLeave, Sub()
                                          Motion.FadeBack(btnNew, MintPrimary)
                                          btnNew.Invalidate()
                                      End Sub
        AddHandler btnNew.Click, Sub() AddCategory()

        AddHandler titleBar.Resize,
            Sub()
                btnNew.Left = titleBar.Width - btnNew.Width - SIDE_PAD
                btnNew.Top = (titleBar.Height - btnNew.Height) \ 2
            End Sub

        titleBar.Controls.Add(lblTitle)
        titleBar.Controls.Add(btnNew)

        region.Controls.Add(titleBar)
        Return region
    End Function

    Private Shared Sub PaintPillButton(s As Object, e As PaintEventArgs)
        Dim bb = CType(s, Button)
        Dim g = e.Graphics
        g.SmoothingMode = SmoothingMode.AntiAlias
        Dim rect = bb.ClientRectangle : rect.Inflate(-1, -1)
        Using br As New SolidBrush(bb.BackColor)
            g.FillRoundedRectangle(br, rect, Theme.RadiusMd)
        End Using
        TextRenderer.DrawText(g, bb.Text, bb.Font, bb.ClientRectangle, bb.ForeColor,
            TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
    End Sub

    ' =========================================================================
    '  COLUMN HEADER  —  44px (must match BuildDataRow)
    ' =========================================================================
    Private Shared Function BuildColHeader() As Panel
        Dim hdr As New Panel With {.Height = HDR_H, .BackColor = Theme.Clear}

        Dim labels As Label() = {
            MakeColLabel("CATEGORY", New Point(24, 13)),
            MakeColLabel("PRODUCTS", New Point(0, 13)),
            MakeColLabel("ACTIONS", New Point(0, 13))
        }
        hdr.Controls.AddRange(labels)

        AddHandler hdr.Resize,
            Sub()
                Dim w = hdr.Width
                labels(0).Left = 24
                labels(1).Left = CInt(w * 0.42)
                labels(2).Left = CInt(w * 0.7)
            End Sub


        Return hdr
    End Function

    Private Shared Function MakeColLabel(text As String, loc As Point) As Label
        Return PageKit.ColLabel(text)
    End Function
    ' =========================================================================
    '  ROWS
    ' =========================================================================
    Private Shared Sub PopulateRows()
        If _scrollHost Is Nothing Then Return

        _scrollHost.SuspendLayout()
        ScreenHost.Clear(_scrollHost)

        If _reflowAttached Then
            RemoveHandler _scrollHost.Resize, AddressOf ReflowScrollHost
            _reflowAttached = False
        End If

        If Shown().Count = 0 Then
            _scrollHost.Controls.Add(BuildEmptyRow(
                If(_onlyEmpty, "No empty categories.", "No categories yet. Use the New Category button to add one.")))
        Else
            Dim y As Integer = PAD_TOP
            For Each r As CategoryRecord In Shown()
                Dim row As Panel = BuildDataRow(r, ROW_H)
                row.Location = New Point(0, y)
                row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                _scrollHost.Controls.Add(row)
                row.Width = _scrollHost.ClientSize.Width - 4
                y += ROW_H
            Next

            If Not _reflowAttached Then
                _reflowAttached = True
                AddHandler _scrollHost.Resize, AddressOf ReflowScrollHost
            End If
        End If

        _scrollHost.ResumeLayout()
        _scrollHost.Invalidate(True)
    End Sub

    Private Shared Sub ReflowScrollHost(sender As Object, e As EventArgs)
        If _scrollHost Is Nothing Then Return
        Dim w As Integer = _scrollHost.ClientSize.Width - 4
        For Each c As Control In _scrollHost.Controls
            c.Width = w
        Next
    End Sub

    Private Shared Function BuildDataRow(r As CategoryRecord, height As Integer) As Panel
        Dim p As New BufferedPanel With {
            .Height = height, .BackColor = Theme.Clear
        }

        Dim inUse As Boolean = (r.ProductCount > 0)

        AddHandler p.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                If TypeOf p.Tag Is Boolean AndAlso CBool(p.Tag) Then
                    Dim rect As New Rectangle(8, 3, p.Width - 16, height - 6)
                    Using br As New SolidBrush(RowHover)
                        e.Graphics.FillRoundedRectangle(br, rect, Theme.RadiusMd)
                    End Using
                End If
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 20, p.Height - 1, p.Width - 20, p.Height - 1)
                End Using
            End Sub

        Dim lblName As New Label With {
            .Text = If(r.Name = "", "—", r.Name),
            .Font = Theme.Bold(11),
            .ForeColor = MintDark,
            .AutoSize = True, .BackColor = Theme.Clear
        }

        Dim tint = If(inUse, TintMint, TintGrey)
        Dim countPill As New Label With {
            .Text = r.ProductCount.ToString("N0") &
                    If(r.ProductCount = 1, " product", " products"),
            .Font = Theme.Semibold(9.0F),
            .ForeColor = tint.fore,
            .BackColor = tint.back,
            .AutoSize = True,
            .Padding = New Padding(10, 4, 10, 4)
        }
        RoundLabel(countPill, Theme.RadiusMd)

        ' Merge folds this category's products into another, then deletes it -
        ' the way to clear an in-use category that Remove refuses to touch.
        Dim canMerge As Boolean = (_rows.Count > 1)
        Dim btnMerge As Button
        If canMerge Then
            btnMerge = MakeActionButton("Merge", Theme.InfoBg, Theme.InfoText)
        Else
            btnMerge = MakeActionButton("Merge", Theme.N100, FaintText)
        End If
        AddHandler btnMerge.Click, Sub() If canMerge Then MergeCategory(r)

        Dim btnRename As Button = MakeActionButton("Rename", Theme.N200, MintDark)
        AddHandler btnRename.Click, Sub() RenameCategory(r)

        ' Deleting an in-use category would orphan products, so the button is
        ' visibly inert there and explains itself on click.
        Dim btnRemove As Button
        If inUse Then
            btnRemove = MakeActionButton("Remove", Theme.N100, FaintText)
        Else
            btnRemove = MakeActionButton("Remove", Theme.DangerBg, AccentRed)
        End If
        AddHandler btnRemove.Click, Sub() RemoveCategory(r)

        p.Controls.AddRange({lblName, countPill, btnMerge, btnRename, btnRemove})

        AddHandler p.Resize,
            Sub()
                Dim w = p.Width
                lblName.Left = 24 : lblName.Top = (height - lblName.Height) \ 2
                countPill.Left = CInt(w * 0.42)
                countPill.Top = (height - countPill.Height) \ 2

                Dim ax As Integer = CInt(w * 0.7)
                Dim ay As Integer = (height - btnRename.Height) \ 2
                btnMerge.Left = ax : btnMerge.Top = ay
                btnRename.Left = btnMerge.Right + 6 : btnRename.Top = ay
                btnRemove.Left = btnRename.Right + 6 : btnRemove.Top = ay
            End Sub

        PropagateHover(p)
        Return p
    End Function

    Private Shared Function BuildEmptyRow(message As String) As Panel
        Return PageKit.EmptyHost(message, Icons.Tag)
    End Function
    ' =========================================================================
    '  CRUD
    ' =========================================================================
    Private Shared Sub AddCategory()
        If Not Permissions.Require(Permissions.ManageSettings, "add categories") Then Return
        Dim name As String = AppModal.Prompt("Name of the new category:", "New Category")
        If name Is Nothing Then Return
        name = name.Trim()

        Dim vErr As String = ValidateCategoryName(name)
        If vErr <> "" Then
            AppModal.Show(vErr, "New Category",
                          MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        If NameTaken(name) Then
            AppModal.Show("A category named """ & name & """ already exists.",
                          "Duplicate Category", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        Dim newId As Integer = 0
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "INSERT INTO categories (name) VALUES (@n)", conn)
                    cmd.Parameters.AddWithValue("@n", name)
                    cmd.ExecuteNonQuery()
                End Using
                Using cmd As New MySqlCommand("SELECT LAST_INSERT_ID()", conn)
                    newId = Convert.ToInt32(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As MySqlException When ex.Number = 1062
            ' Unique index on name - someone added it between the NameTaken
            ' check and this insert.
            AppModal.Show("A category named """ & name & """ was just added. Please refresh.",
                          "Duplicate Category", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        Catch ex As Exception
            AppModal.Show("Could not add the category: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End Try

        ActivityLog.Record("CATEGORY_ADD", "category", newId, name)
        LoadCategories(_container)
    End Sub

    Private Shared Sub RenameCategory(r As CategoryRecord)
        If Not Permissions.Require(Permissions.ManageSettings, "rename categories") Then Return
        Dim name As String = AppModal.Prompt("New name for """ & r.Name & """:",
                                             "Rename Category", r.Name)
        If name Is Nothing Then Return
        name = name.Trim()

        Dim vErr As String = ValidateCategoryName(name)
        If vErr <> "" Then
            AppModal.Show(vErr, "Rename Category",
                          MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        If name = r.Name Then Return
        If NameTaken(name, r.CategoryId) Then
            AppModal.Show("A category named """ & name & """ already exists.",
                          "Duplicate Category", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        ' The POS tab strip and the SKU prefix generator both match the category
        ' NAME as a string ("paint", "tools", "thinner", "accessories"). Renaming
        ' away from one of those does not lose any product, but they stop landing
        ' under the fixed POS tab and new SKUs change prefix. Say so first.
        If IsPosMappedName(r.Name) AndAlso Not IsPosMappedName(name) Then
            If AppModal.Show(
                "The POS product tabs and SKU prefixes are matched on the category name." &
                Environment.NewLine & Environment.NewLine &
                "Renaming """ & r.Name & """ to """ & name & """ means its products no longer " &
                "appear under the " & r.Name & " tab in the POS, and new items in it get a " &
                "different SKU prefix. Existing SKUs are unchanged." &
                Environment.NewLine & Environment.NewLine & "Rename anyway?",
                "Rename Category", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) <> DialogResult.Yes Then
                Return
            End If
        End If

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "UPDATE categories SET name=@n WHERE category_id=@id", conn)
                    cmd.Parameters.AddWithValue("@n", name)
                    cmd.Parameters.AddWithValue("@id", r.CategoryId)
                    cmd.ExecuteNonQuery()
                End Using
            End Using
        Catch ex As MySqlException When ex.Number = 1062
            AppModal.Show("A category named """ & name & """ was just added. Please refresh.",
                          "Duplicate Category", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        Catch ex As Exception
            AppModal.Show("Could not rename the category: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End Try

        ActivityLog.Record("CATEGORY_EDIT", "category", r.CategoryId, name)
        LoadCategories(_container)
    End Sub

    ' =========================================================================
    '  MERGE  -  fold a category products into another, then delete it.
    '
    '  The way out of the dead-end where an in-use category cannot be removed:
    '  instead of the admin hand-reassigning every product in Inventory first,
    '  this moves them all in one step and removes the now-empty source. Both
    '  writes run in a transaction so a failure leaves nothing half-done.
    ' =========================================================================
    Private Shared Sub MergeCategory(source As CategoryRecord)
        If Not Permissions.Require(Permissions.ManageSettings, "merge categories") Then Return
        Dim targets As New List(Of CategoryRecord)
        For Each r In _rows
            If r.CategoryId <> source.CategoryId Then targets.Add(r)
        Next
        If targets.Count = 0 Then Return

        Dim targetId As Integer = PickTarget(source, targets)
        If targetId <= 0 Then Return

        Dim targetName As String = ""
        For Each r In targets
            If r.CategoryId = targetId Then targetName = r.Name
        Next

        Dim moved As Integer = source.ProductCount
        If AppModal.Show(
            "Move " & moved.ToString("N0") & If(moved = 1, " product", " products") &
            " from """ & source.Name & """ into """ & targetName & """, then delete """ &
            source.Name & """?" & vbCrLf & vbCrLf &
            If(Archive.HasArchiveTable(), "The empty category goes to the Recycle Bin.", "This cannot be undone."),
            "Confirm Merge", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) <> DialogResult.Yes Then
            Return
        End If

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using tx = conn.BeginTransaction()
                    Using cmd As New MySqlCommand(
                        "UPDATE products SET category_id=@to WHERE category_id=@from", conn, tx)
                        cmd.Parameters.AddWithValue("@to", targetId)
                        cmd.Parameters.AddWithValue("@from", source.CategoryId)
                        cmd.ExecuteNonQuery()
                    End Using
                    Archive.Capture(conn, tx, "categories", "category_id", source.CategoryId,
                                    source.Name & " (merged into " & targetName & ")")
                    Using cmd As New MySqlCommand(
                        "DELETE FROM categories WHERE category_id=@id", conn, tx)
                        cmd.Parameters.AddWithValue("@id", source.CategoryId)
                        cmd.ExecuteNonQuery()
                    End Using
                    tx.Commit()
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not merge the category: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End Try

        ActivityLog.Record("CATEGORY_MERGE", "category", source.CategoryId,
                           source.Name & " merged into " & targetName &
                           " (" & moved.ToString() & " products)")
        LoadCategories(_container)
    End Sub

    ' Merge picker on DialogShell: brand chip + title, a short explanation and
    ' a drop-down of the target categories in a field frame. Returns the
    ' chosen category_id, or 0 if cancelled.
    Private Shared Function PickTarget(source As CategoryRecord,
                                       targets As List(Of CategoryRecord)) As Integer
        Dim chosen As Integer = 0

        Dim d As New DialogShell("Merge " & source.Name, 420, Tone.Brand, Icons.Folder,
                                 targets.Count.ToString("N0") & If(targets.Count = 1, " category", " categories") & " to choose from")
        Dim f As Form = d.Form
        Dim w As Integer = d.BodyWidth

        Dim lblBody As New Label With {
            .Text = "Its products will move into the category you pick, and """ &
                    source.Name & """ will be deleted.",
            .Font = Theme.FontBody, .ForeColor = Theme.N700, .UseMnemonic = False,
            .AutoSize = False, .Location = New Point(0, 0),
            .Size = New Size(w, 40), .BackColor = Theme.Clear
        }
        Dim lblPick = DialogShell.FieldLabel("Merge into", 0, lblBody.Bottom + Theme.S2)
        ' Owner-drawn so the drop-down list uses the app's selected-row tint
        ' instead of the Windows-blue bar, with comfortable row padding.
        Dim cbo As New ComboBox With {
            .DropDownStyle = ComboBoxStyle.DropDownList,
            .Font = Theme.FontBody,
            .Location = New Point(Theme.S2, 0),
            .Width = w - Theme.S2 * 2,
            .FlatStyle = FlatStyle.Flat,
            .DrawMode = DrawMode.OwnerDrawFixed,
            .ItemHeight = 26
        }
        For Each r In targets
            cbo.Items.Add(r.Name)
        Next
        cbo.SelectedIndex = 0
        AddHandler cbo.DrawItem,
            Sub(s As Object, e As DrawItemEventArgs)
                If e.Index < 0 Then Return
                Dim selected As Boolean =
                    (e.State And DrawItemState.Selected) = DrawItemState.Selected
                Dim inEdit As Boolean = (e.State And DrawItemState.ComboBoxEdit) = DrawItemState.ComboBoxEdit
                Using bg As New SolidBrush(If(selected AndAlso Not inEdit, Theme.SelectedFill, Theme.N0))
                    e.Graphics.FillRectangle(bg, e.Bounds)
                End Using
                Dim txt As String = cbo.Items(e.Index).ToString()
                TextRenderer.DrawText(e.Graphics, txt, cbo.Font,
                    New Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height),
                    Theme.N900, TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPrefix)
            End Sub
        Dim cboHost = DialogShell.FieldHost(cbo, 0, lblPick.Bottom + Theme.S1, w)
        d.Body.Controls.AddRange({lblBody, lblPick, cboHost})

        d.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
        Dim btnOk = d.AddButton("Merge", ButtonVariant.Primary)
        AddHandler btnOk.Click,
            Sub()
                Dim idx As Integer = cbo.SelectedIndex
                If idx >= 0 AndAlso idx < targets.Count Then chosen = targets(idx).CategoryId
                f.Close()
            End Sub
        d.Finish(cboHost.Bottom)
        AddHandler f.Shown, Sub() cbo.Focus()

        Try
            Dim owner As Form = Form.ActiveForm
            If owner Is Nothing OrElse owner Is f Then
                f.StartPosition = FormStartPosition.CenterScreen
                f.ShowDialog()
            Else
                f.ShowDialog(owner)
            End If
        Finally
            f.Dispose()
        End Try

        Return chosen
    End Function

    Private Shared Sub RemoveCategory(r As CategoryRecord)
        If Not Permissions.Require(Permissions.ManageSettings, "remove categories") Then Return
        ' Re-check against the DB rather than trusting the cached row count —
        ' a product could have been assigned since this list was drawn.
        Dim inUse As Integer = 0
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM products WHERE category_id = @id", conn)
                    cmd.Parameters.AddWithValue("@id", r.CategoryId)
                    inUse = Convert.ToInt32(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not check whether the category is in use: " & ErrorLog.ForUser(ex),
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End Try

        If inUse > 0 Then
            AppModal.Show("""" & r.Name & """ is used by " & inUse.ToString("N0") &
                          If(inUse = 1, " product", " products") & " and cannot be removed." &
                          vbCrLf & vbCrLf &
                          "Reassign those products to another category in Inventory ▸ Item List " &
                          "first, then remove this one.",
                          "Category In Use", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        If AppModal.Show("Remove the category """ & r.Name & """?" & vbCrLf & vbCrLf &
                         If(Archive.HasArchiveTable(),
                            "It goes to the Recycle Bin (Settings), where it can be restored.",
                            "This cannot be undone."), "Confirm",
                         MessageBoxButtons.YesNo, MessageBoxIcon.Warning) <> DialogResult.Yes Then
            Return
        End If

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using tx = conn.BeginTransaction()
                    Archive.Capture(conn, tx, "categories", "category_id", r.CategoryId, r.Name)
                    Using cmd As New MySqlCommand(
                        "DELETE FROM categories WHERE category_id = @id", conn, tx)
                        cmd.Parameters.AddWithValue("@id", r.CategoryId)
                        cmd.ExecuteNonQuery()
                    End Using
                    tx.Commit()
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not remove the category: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End Try

        ActivityLog.Record("CATEGORY_DELETE", "category", r.CategoryId, r.Name)
        LoadCategories(_container)
    End Sub

    ' =========================================================================
    '  SHARED HELPERS  (same implementations as the other panels)
    ' =========================================================================
    Private Shared Function MakeActionButton(text As String, backClr As Color, foreClr As Color) As Button
        Return PageKit.ActionButton(text, backClr)
    End Function
    Private Shared Sub RoundLabel(lbl As Label, radius As Integer)
        Dim apply As Action =
            Sub()
                If lbl.Width <= radius OrElse lbl.Height <= radius Then Return
                Dim path As New GraphicsPath()
                Dim r As Integer = radius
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
