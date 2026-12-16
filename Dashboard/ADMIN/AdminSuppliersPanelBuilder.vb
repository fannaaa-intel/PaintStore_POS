Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  AdminSuppliersPanelBuilder  —  Admin ▸ Suppliers  (READ-ONLY oversight)
'
'  Supplier CRUD belongs to ProcurementSuppliersPanelBuilder. This screen is a
'  window onto the same data for oversight only: no add, edit, delete, or
'  activate/deactivate anywhere in this file.
'
'  Unlike the Procurement screen this lists INACTIVE suppliers too — that is
'  the point of an oversight view — with an "Inactive" badge to distinguish
'  them.
'
'  LAYOUT  mirrors AdminRolesPanelBuilder:
'    TopRegion (Dock = Top, 72px):
'      └─ TitleBar : "Suppliers" + search + "Read-only" pill + Refresh
'    TableWrapper (Dock = Fill, 24px side spacers + 16px top/bottom):
'      └─ listArea (BufferedPanel, PanelRenderer card, Dock = Top):
'           ├─ ColHeader   (Dock = Top,    44px)
'           ├─ _scrollHost (Dock = Fill,   AutoScroll)
'           └─ bottomPad   (Dock = Bottom, 12px)
'
'  Counts come from one grouped query, not a per-row lookup:
'    COUNT(DISTINCT p.product_id) / COUNT(DISTINCT po.po_id) over two LEFT
'    JOINs. DISTINCT is required — joining both tables at once multiplies rows.
'
'  The supplier logo is drawn by the shared SupplierLogo module, the same one
'  Procurement uploads through, so both screens show one photo from one cache.
'  suppliers.image_path is optional (see migrations.sql); without it the tile
'  falls back to the supplier's initial.
' =============================================================================
Public Class AdminSuppliersPanelBuilder

    ' ── PALETTE  (matches the other ADMIN panels) ────────────────────────────
    Private Shared ReadOnly MintDark As Color = Theme.Dark
    Private Shared ReadOnly MintPrimary As Color = Theme.Primary
    Private Shared ReadOnly MintBg As Color = Theme.PageBg
    Private Shared ReadOnly CardBg As Color = Theme.White
    Private Shared ReadOnly SubText As Color = Theme.SubText
    Private Shared ReadOnly FaintText As Color = Theme.FaintText
    Private Shared ReadOnly RowDivider As Color = Theme.RowDivider
    Private Shared ReadOnly RowHover As Color = Theme.RowHover

    Private Shared ReadOnly TintMint As (fore As Color, back As Color) =
        (Theme.Brand700, Theme.SuccessBg)
    Private Shared ReadOnly TintBlue As (fore As Color, back As Color) =
        (Theme.InfoText, Theme.InfoBg)
    Private Shared ReadOnly TintGrey As (fore As Color, back As Color) =
        (Theme.N500, Theme.N100)

    ' ── DATA MODEL ────────────────────────────────────────────────────────────
    Private Class SupplierRecord
        Public SupplierId As Integer
        Public Name As String
        Public ContactPerson As String
        Public Phone As String
        Public Email As String
        Public ImagePath As String
        ' The registered business name, which is often not the trading name in
        ' Name. Carried so the search can find a supplier by either.
        Public CompanyName As String
        Public IsActive As Boolean
        Public ProductCount As Integer
        Public PoCount As Integer
    End Class

    ' ── STATE ─────────────────────────────────────────────────────────────────
    Private Const SIDE_PAD As Integer = 24
    Private Shared ReadOnly ROW_H As Integer = Theme.Dense(76, 56)
    Private Const HDR_H As Integer = 44
    Private Const PAD_TOP As Integer = 4
    Private Const PAD_BOTTOM As Integer = 12
    Private Const SEARCH_PLACEHOLDER As String = "Search by name, company or contact…"

    Private Shared _container As Panel
    Private Shared _scrollHost As Panel
    Private Shared _listArea As Panel
    Private Shared _allRows As New List(Of SupplierRecord)
    Private Shared _visibleRows As New List(Of SupplierRecord)
    Private Shared _searchQuery As String = ""
    Private Shared _reflowAttached As Boolean = False

    ' ── Waiting on you / live (Dec 2026) ─────────────────────────────────────
    ' A tile can narrow the list: "nocontact" (active, no phone and no email)
    ' or "inactive". "" = everyone. A second click on the tile clears it.
    Private Shared _focus As String = ""
    Private Shared _overdueN As Integer          ' open POs past their expected date
    Private Shared _overdueSuppliers As Integer
    Private Shared _live As Timer

    Private Shared Function NoContact(r As SupplierRecord) As Boolean
        Return r.IsActive AndAlso String.IsNullOrWhiteSpace(r.Phone) AndAlso String.IsNullOrWhiteSpace(r.Email)
    End Function

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadSuppliers(container As Panel)
        _container = container
        _searchQuery = ""
        _focus = ""
        SupplierLogo.Probe()
        ' A logo replaced in Procurement since this screen last rendered must be
        ' re-read rather than served from the bitmap cached at that size.
        SupplierLogo.ClearCache(container)
        LoadData()
        Render()
    End Sub

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Shared Sub LoadData()
        _allRows.Clear()

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                ' The optional columns join both the projection and the
                ' GROUP BY, and only the ones that actually exist.
                Dim sql As String =
                    "SELECT s.supplier_id, s.name, s.contact_person, s.phone, s.email, s.is_active, " &
                    SupplierLogo.SelectFragment() &
                    "COUNT(DISTINCT p.product_id) AS product_count, " &
                    "COUNT(DISTINCT po.po_id) AS po_count " &
                    "FROM suppliers s " &
                    "LEFT JOIN products p ON p.supplier_id = s.supplier_id " &
                    "LEFT JOIN purchase_orders po ON po.supplier_id = s.supplier_id " &
                    "GROUP BY s.supplier_id, s.name, s.contact_person, s.phone, s.email, s.is_active" &
                    SupplierLogo.GroupByFragment() &
                    " ORDER BY s.name ASC"

                Using cmd As New MySqlCommand(sql, conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _allRows.Add(New SupplierRecord With {
                                .SupplierId = SafeInt(rdr("supplier_id")),
                                .Name = SafeStr(rdr("name")),
                                .ContactPerson = SafeStr(rdr("contact_person")),
                                .Phone = SafeStr(rdr("phone")),
                                .Email = SafeStr(rdr("email")),
                                .ImagePath = SupplierLogo.ReadPath(rdr),
                                .CompanyName = SupplierLogo.ReadColumn(rdr, "company_name"),
                                .IsActive = (Not IsDBNull(rdr("is_active"))) AndAlso
                                            Convert.ToBoolean(rdr("is_active")),
                                .ProductCount = SafeInt(rdr("product_count")),
                                .PoCount = SafeInt(rdr("po_count"))
                            })
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load suppliers: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try

        ApplySearch()
    End Sub

    ' Filtered in memory: the supplier list is small and already loaded, so a
    ' round trip per keystroke would buy nothing.
    Private Shared Sub ApplySearch()
        _visibleRows.Clear()
        Dim q As String = If(_searchQuery, "").Trim().ToLower()
        For Each r In _allRows
            If _focus = "nocontact" AndAlso Not NoContact(r) Then Continue For
            If _focus = "inactive" AndAlso r.IsActive Then Continue For
            If q <> "" AndAlso Not (r.Name.ToLower().Contains(q) OrElse
                                    r.ContactPerson.ToLower().Contains(q) OrElse
                                    (r.CompanyName IsNot Nothing AndAlso r.CompanyName.ToLower().Contains(q))) Then Continue For
            _visibleRows.Add(r)
        Next
    End Sub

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
    Private Shared Sub Render()
        LiveKit.Unwatch(_live)
        LoadOverdue()
        _container.SuspendLayout()
        ScreenHost.Clear(_container)
        _reflowAttached = False
        _container.BackColor = MintBg

        Dim tableWrapper As New Panel With {
            .Dock = DockStyle.Fill,
            .BackColor = MintBg,
            .Padding = New Padding(0)
        }

        _listArea = New BufferedPanel With {
            .Dock = DockStyle.Top,
            .Height = CardHeightFor(_visibleRows.Count),
            .BackColor = MintBg,
            .Padding = New Padding(PanelRenderer.ContentInset)
        }
        AddHandler _listArea.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)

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

        _listArea.Controls.Add(bottomPad)
        _listArea.Controls.Add(colHdr)
        _listArea.Controls.Add(_scrollHost)
        colHdr.BringToFront()
        _scrollHost.BringToFront()
        _scrollHost.AutoScrollMinSize = New Size(0, 1)

        Dim spacerBottom As New Panel With {.Dock = DockStyle.Bottom, .Height = 16, .BackColor = MintBg}
        Dim spacerTop As New Panel With {.Dock = DockStyle.Top, .Height = 16, .BackColor = MintBg}
        Dim spacerLeft As New Panel With {.Dock = DockStyle.Left, .Width = SIDE_PAD, .BackColor = MintBg}
        Dim spacerRight As New Panel With {.Dock = DockStyle.Right, .Width = SIDE_PAD, .BackColor = MintBg}

        tableWrapper.Controls.Add(_listArea)
        tableWrapper.Controls.Add(spacerBottom)
        tableWrapper.Controls.Add(spacerTop)
        tableWrapper.Controls.Add(spacerLeft)
        tableWrapper.Controls.Add(spacerRight)

        Dim topRegion As Panel = BuildTopRegion()
        topRegion.Dock = DockStyle.Top

        Dim tileStrip As Panel = BuildTileStrip()
        tileStrip.Dock = DockStyle.Top

        ' Docked-Top children stack in reverse add order: table, then tiles,
        ' then the title bar nearest the top.
        _container.Controls.Add(tableWrapper)
        _container.Controls.Add(BuildWaitingStrip())
        _container.Controls.Add(tileStrip)
        _container.Controls.Add(topRegion)

        _container.ResumeLayout()

        PopulateRows()
        ' Live: redraw when suppliers or their orders change (not while the
        ' admin is typing in the search box).
        _live = LiveKit.Watch(_container, tableWrapper, AddressOf LiveSignature,
                              Sub()
                                  LoadData()
                                  Render()
                              End Sub)
    End Sub

    ' =========================================================================
    '  WAITING ON YOU  +  LIVE
    ' =========================================================================
    Private Shared Sub LoadOverdue()
        _overdueN = 0 : _overdueSuppliers = 0
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) AS n, COUNT(DISTINCT supplier_id) AS s FROM purchase_orders " &
                    "WHERE status IN ('Ordered','Partially Received') AND expected_date < CURDATE()", conn)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            _overdueN = SafeInt(rdr("n"))
                            _overdueSuppliers = SafeInt(rdr("s"))
                        End If
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("AdminSuppliers LoadOverdue", ex)
        End Try
    End Sub

    Private Shared Function BuildWaitingStrip() As Panel
        Dim missing As Integer = _allRows.Where(Function(r) NoContact(r)).Count()
        Dim inactive As Integer = _allRows.Where(Function(r) Not r.IsActive).Count()

        Dim t1 As Card
        If _focus = "nocontact" Then
            t1 = LiveKit.WaitTile(Icons.Phone, Tone.Warning,
                missing & If(missing = 1, " supplier", " suppliers") & " without contact details",
                "Showing only these - click to show all", missing > 0, Sub() SetFocus("nocontact"))
        ElseIf missing = 0 Then
            t1 = LiveKit.WaitTile(Icons.Phone, Tone.Warning, "Contact details complete",
                "Every active supplier has a phone or email", False, Sub() SetFocus("nocontact"))
        Else
            t1 = LiveKit.WaitTile(Icons.Phone, Tone.Warning,
                missing & If(missing = 1, " supplier", " suppliers") & " without contact details",
                "No phone and no email - click to list", True, Sub() SetFocus("nocontact"))
        End If

        Dim t2 As Card
        If _overdueN = 0 Then
            t2 = LiveKit.WaitTile(Icons.Truck, Tone.Danger, "No late deliveries",
                "Every open order is on time", False, Sub() Go("openpos"))
        Else
            t2 = LiveKit.WaitTile(Icons.Truck, Tone.Danger,
                _overdueN & If(_overdueN = 1, " delivery", " deliveries") & " overdue",
                "From " & _overdueSuppliers & If(_overdueSuppliers = 1, " supplier", " suppliers") & " - click to see the orders",
                True, Sub() Go("openpos"))
        End If

        Dim t3 As Card
        If _focus = "inactive" Then
            t3 = LiveKit.WaitTile(Icons.Close, Tone.Neutral,
                inactive & If(inactive = 1, " inactive supplier", " inactive suppliers"),
                "Showing only these - click to show all", False, Sub() SetFocus("inactive"))
        ElseIf inactive = 0 Then
            t3 = LiveKit.WaitTile(Icons.Close, Tone.Neutral, "No inactive suppliers",
                "Every supplier can be ordered from", False, Sub() SetFocus("inactive"))
        Else
            t3 = LiveKit.WaitTile(Icons.Close, Tone.Neutral,
                inactive & If(inactive = 1, " inactive supplier", " inactive suppliers"),
                "Not offered when ordering - click to list", False, Sub() SetFocus("inactive"))
        End If
        Return LiveKit.StripHost(SIDE_PAD, {t1, t2, t3}, MintBg)
    End Function

    Private Shared Sub SetFocus(f As String)
        _focus = If(_focus = f, "", f)
        ApplySearch()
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
                    "SELECT CONCAT_WS('|', COUNT(*), COALESCE(MAX(supplier_id),0), COALESCE(SUM(is_active),0), " &
                    "COALESCE(SUM(LENGTH(CONCAT_WS('', name, contact_person, phone, email))),0), " &
                    "(SELECT COUNT(*) FROM purchase_orders), " &
                    "(SELECT COUNT(*) FROM purchase_orders WHERE status IN ('Ordered','Partially Received') AND expected_date < CURDATE()), " &
                    "(SELECT COUNT(*) FROM products)) FROM suppliers", conn)
                    Return LiveKit.SigText(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("AdminSuppliers LiveSignature", ex)
            Return ""
        End Try
    End Function

    ' Card follows the row count, capped at the viewport so it can never
    ' overflow the container; _scrollHost picks up anything past the cap.
    Private Shared Function CardHeightFor(rowCount As Integer) As Integer
        Dim contentH As Integer = If(rowCount = 0, 170, rowCount * ROW_H)
        Dim cardH As Integer = HDR_H + PAD_TOP + contentH + PAD_BOTTOM + PanelRenderer.ContentInset * 2
        Dim maxH As Integer = _container.ClientSize.Height - 72 - (SUMMARY_H + 12) - LiveKit.StripH - 32
        If maxH > 160 AndAlso cardH > maxH Then cardH = maxH
        Return cardH
    End Function

    ' =========================================================================
    '  TOP REGION  —  72px title bar
    ' =========================================================================
    ' =========================================================================
    '  SUMMARY TILES  —  the supplier base at a glance
    ' =========================================================================
    Private Shared ReadOnly SUMMARY_H As Integer = Theme.KpiH

    Private Shared Function BuildTileStrip() As Panel
        Dim bar As New Panel With {
            .Height = SUMMARY_H + 12, .BackColor = MintBg,
            .Padding = New Padding(SIDE_PAD, 0, SIDE_PAD, 12)
        }
        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 4, .RowCount = 1,
            .BackColor = Theme.Clear,
            .CellBorderStyle = TableLayoutPanelCellBorderStyle.None
        }
        For i As Integer = 0 To 3
            grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 25.0F))
        Next
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100))

        Dim total As Integer = _allRows.Count
        Dim active As Integer = 0
        Dim totalPos As Integer = 0
        For Each r In _allRows
            If r.IsActive Then active += 1
            totalPos += r.PoCount
        Next
        Dim inactive As Integer = total - active

        Dim defs = {
            ("Suppliers", total.ToString("N0"), "on file", MintPrimary, ""),
            ("Active", active.ToString("N0"), "in use", MintDark, "Live"),
            ("Inactive", inactive.ToString("N0"), "switched off", SubText,
             If(inactive > 0, "Review", "")),
            ("Purchase Orders", totalPos.ToString("N0"), "raised all-time",
             Theme.InfoText, "")
        }
        For i As Integer = 0 To 3
            Dim d = defs(i)
            Dim card = MakeSummaryCard(d.Item1, d.Item4, d.Item2, d.Item3, d.Item5)
            card.Margin = New Padding(0, 0, If(i < 3, 12, 0), 0)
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
    Private Shared Function BuildTopRegion() As Panel
        Dim region As New Panel With {
            .BackColor = MintBg, .AutoSize = False, .Height = 72
        }

        Dim titleBar As New Panel With {
            .Height = 72, .Dock = DockStyle.Top, .BackColor = Theme.Clear
        }

        Dim lblTitle As New Label With {
            .Text = "Suppliers",
            .Font = Theme.Bold(28),
            .ForeColor = MintDark,
            .AutoSize = True,
            .Location = New Point(SIDE_PAD, 16)
        }

        ' Makes it obvious nothing here writes — management is in Procurement.
        Dim pill As New Label With {
            .Text = "Read-only",
            .Font = Theme.Semibold(9.0F),
            .ForeColor = SubText,
            .BackColor = Theme.N150,
            .AutoSize = True,
            .Padding = New Padding(10, 5, 10, 5),
            .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }
        RoundLabel(pill, Theme.RadiusLg)

        ' ── Search box ───────────────────────────────────────────────────────
        Dim searchWrap As New Panel With {
            .Size = New Size(290, 34),
            .BackColor = CardBg,
            .Cursor = Cursors.IBeam,
            .Anchor = AnchorStyles.Top Or AnchorStyles.Right
        }

        Dim searchFocused As Boolean = False
        AddHandler searchWrap.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Dim rc = searchWrap.ClientRectangle : rc.Inflate(-1, -1)
                Using b As New SolidBrush(CardBg)
                    e.Graphics.FillRoundedRectangle(b, rc, Theme.RadiusMd)
                End Using
                Using p As New Pen(If(searchFocused, MintPrimary, RowDivider),
                                   If(searchFocused, 1.8F, 1.0F))
                    e.Graphics.DrawRoundedRectangle(p, rc, Theme.RadiusMd)
                End Using
                Using p As New Pen(Theme.N350, 1.4F)
                    e.Graphics.DrawEllipse(p, 10, 10, 12, 12)
                    e.Graphics.DrawLine(p, 20, 20, 25, 25)
                End Using
            End Sub

        Dim txtSearch As New TextBox With {
            .Font = Theme.Regular(10),
            .BorderStyle = BorderStyle.None,
            .BackColor = CardBg,
            .ForeColor = If(_searchQuery = "", SubText, Theme.N800),
            .Text = If(_searchQuery = "", SEARCH_PLACEHOLDER, _searchQuery),
            .Location = New Point(34, 9),
            .Width = 244
        }
        AddHandler txtSearch.Enter,
            Sub()
                searchFocused = True
                If txtSearch.Text = SEARCH_PLACEHOLDER Then
                    txtSearch.Text = ""
                    txtSearch.ForeColor = Theme.N800
                End If
                searchWrap.Invalidate()
            End Sub
        AddHandler txtSearch.Leave,
            Sub()
                searchFocused = False
                If String.IsNullOrWhiteSpace(txtSearch.Text) Then
                    txtSearch.Text = SEARCH_PLACEHOLDER
                    txtSearch.ForeColor = SubText
                End If
                searchWrap.Invalidate()
            End Sub
        AddHandler txtSearch.TextChanged,
            Sub()
                If txtSearch.Text = SEARCH_PLACEHOLDER Then Return
                _searchQuery = txtSearch.Text.Trim()
                ApplySearch()
                PopulateRows()
            End Sub
        AddHandler searchWrap.Click, Sub() txtSearch.Focus()
        searchWrap.Controls.Add(txtSearch)

        AddHandler titleBar.Resize,
            Sub()
                pill.Left = titleBar.Width - pill.Width - SIDE_PAD
                pill.Top = (titleBar.Height - pill.Height) \ 2
                searchWrap.Left = pill.Left - searchWrap.Width - 10
                searchWrap.Top = (titleBar.Height - searchWrap.Height) \ 2
            End Sub

        titleBar.Controls.Add(lblTitle)
        titleBar.Controls.Add(searchWrap)
        titleBar.Controls.Add(pill)

        region.Controls.Add(titleBar)
        Return region
    End Function

    ' =========================================================================
    '  COLUMN HEADER  —  44px (must match BuildDataRow)
    ' =========================================================================
    Private Shared Function BuildColHeader() As Panel
        Dim hdr As New Panel With {.Height = HDR_H, .BackColor = Theme.Clear}

        Dim labels As Label() = {
            MakeColLabel("SUPPLIER", New Point(24 + 38 + 14, 13)),
            MakeColLabel("CONTACT", New Point(0, 13)),
            MakeColLabel("PRODUCTS", New Point(0, 13)),
            MakeColLabel("PURCHASE ORDERS", New Point(0, 13))
        }
        hdr.Controls.AddRange(labels)

        AddHandler hdr.Resize,
            Sub()
                Dim w = hdr.Width
                ' Aligned with the name text, which now starts past the logo.
                labels(0).Left = 24 + 38 + 14
                labels(1).Left = CInt(w * 0.3)
                labels(2).Left = CInt(w * 0.64)
                labels(3).Left = CInt(w * 0.79)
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

        ' Filtering changes the row count, so the card is resized here rather
        ' than by a full Render() — that would drop focus out of the search box.
        If _listArea IsNot Nothing Then
            _listArea.Height = CardHeightFor(_visibleRows.Count)
        End If

        _scrollHost.SuspendLayout()
        ScreenHost.Clear(_scrollHost)

        If _reflowAttached Then
            RemoveHandler _scrollHost.Resize, AddressOf ReflowScrollHost
            _reflowAttached = False
        End If

        If _visibleRows.Count = 0 Then
            _scrollHost.Controls.Add(BuildEmptyRow(
                If(String.IsNullOrWhiteSpace(_searchQuery),
                   "No suppliers found.",
                   $"No suppliers match ""{_searchQuery}"".")))
        Else
            Dim y As Integer = PAD_TOP
            For Each r As SupplierRecord In _visibleRows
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

    Private Shared Function BuildDataRow(r As SupplierRecord, height As Integer) As Panel
        Dim p As New BufferedPanel With {
            .Height = height, .BackColor = Theme.Clear
        }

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

        ' Logo tile — the same avatar Procurement uploads, so a supplier is
        ' recognisable here at a glance rather than by name alone.
        Dim avSize As Integer = 38
        Dim initial As String = SupplierLogo.InitialOf(r.Name)
        Dim capImage As String = r.ImagePath
        Dim isActive As Boolean = r.IsActive
        Dim avatar As New BufferedPanel With {
            .Size = New Size(avSize, avSize),
            .BackColor = Theme.Clear
        }
        AddHandler avatar.Paint,
            Sub(s2, e2)
                Dim box As New Rectangle(0, 0, avSize - 1, avSize - 1)
                SupplierLogo.Paint(e2.Graphics, box, 11, capImage, initial, 15.0F)
                ' Inactive suppliers read as muted everywhere else on the row;
                ' the logo is greyed to match rather than staying full colour.
                If Not isActive Then
                    e2.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                    Using br As New SolidBrush(Theme.Alpha(Theme.N50, 150))
                        e2.Graphics.FillRoundedRectangle(br, box, Theme.RadiusMd)
                    End Using
                End If
            End Sub

        Dim lblName As New Label With {
            .Text = If(r.Name = "", "—", r.Name),
            .Font = Theme.Bold(11),
            .ForeColor = If(r.IsActive, MintDark, FaintText),
            .AutoSize = True, .BackColor = Theme.Clear
        }

        ' Only inactive suppliers carry a badge — active is the norm and would
        ' just add noise on every row.
        Dim badge As Label = Nothing
        If Not r.IsActive Then
            badge = New Label With {
                .Text = "Inactive",
                .Font = Theme.Bold(8.5F),
                .ForeColor = TintGrey.fore,
                .BackColor = TintGrey.back,
                .AutoSize = True,
                .Padding = New Padding(8, 3, 8, 3)
            }
            RoundLabel(badge, Theme.RadiusMd)
        End If

        Dim lblContact As New Label With {
            .Text = If(r.ContactPerson = "", "—", r.ContactPerson),
            .Font = Theme.Regular(10.5F),
            .ForeColor = If(r.ContactPerson = "", FaintText, SubText),
            .AutoSize = True, .BackColor = Theme.Clear
        }

        ' Phone and email share the second line of the contact column.
        Dim parts As New List(Of String)
        If r.Phone <> "" Then parts.Add(r.Phone)
        If r.Email <> "" Then parts.Add(r.Email)
        Dim lblDetail As New Label With {
            .Text = If(parts.Count = 0, "no contact details", String.Join("  ·  ", parts)),
            .Font = Theme.Regular(9.5F),
            .ForeColor = FaintText,
            .AutoSize = False,
            .AutoEllipsis = True,
            .Height = 18,
            .BackColor = Theme.Clear
        }

        Dim prodTint = If(r.ProductCount > 0, TintMint, TintGrey)
        Dim prodPill As New Label With {
            .Text = r.ProductCount.ToString("N0"),
            .Font = Theme.Semibold(9.5F),
            .ForeColor = prodTint.fore,
            .BackColor = prodTint.back,
            .AutoSize = True,
            .Padding = New Padding(12, 5, 12, 5)
        }
        RoundLabel(prodPill, Theme.RadiusMd)

        Dim poTint = If(r.PoCount > 0, TintBlue, TintGrey)
        Dim poPill As New Label With {
            .Text = r.PoCount.ToString("N0"),
            .Font = Theme.Semibold(9.5F),
            .ForeColor = poTint.fore,
            .BackColor = poTint.back,
            .AutoSize = True,
            .Padding = New Padding(12, 5, 12, 5)
        }
        RoundLabel(poPill, Theme.RadiusMd)

        p.Controls.Add(avatar)
        p.Controls.Add(lblName)
        If badge IsNot Nothing Then p.Controls.Add(badge)
        p.Controls.AddRange({lblContact, lblDetail, prodPill, poPill})

        AddHandler p.Resize,
            Sub()
                Dim w = p.Width
                Dim contactX As Integer = CInt(w * 0.3)
                Dim prodX As Integer = CInt(w * 0.64)
                Dim poX As Integer = CInt(w * 0.79)

                avatar.Left = 24
                avatar.Top = (height - avSize) \ 2

                Dim nameX As Integer = 24 + avSize + 14
                Dim badgeRoom As Integer = If(badge Is Nothing, 0, badge.Width + 8)
                TextFit.Clamp(lblName, Math.Min(lblName.PreferredWidth, contactX - nameX - 12 - badgeRoom))
                lblName.Left = nameX
                lblName.Top = (height - lblName.Height) \ 2
                If badge IsNot Nothing Then
                    badge.Left = nameX + lblName.Width + 8
                    badge.Top = (height - badge.Height) \ 2
                End If

                ' Two-line contact block, centred as a unit
                lblContact.Left = contactX
                lblContact.Top = (height \ 2) - lblContact.Height - 1
                lblDetail.Left = contactX
                lblDetail.Top = (height \ 2) + 2
                lblDetail.Width = Math.Max(60, prodX - contactX - 20)

                prodPill.Left = prodX
                prodPill.Top = (height - prodPill.Height) \ 2
                poPill.Left = poX
                poPill.Top = (height - poPill.Height) \ 2
            End Sub

        PropagateHover(p)
        Return p
    End Function

    Private Shared Function BuildEmptyRow(message As String) As Panel
        Return PageKit.EmptyHost(message, Icons.Contact)
    End Function
    ' =========================================================================
    '  SHARED HELPERS  (same implementations as the other panels)
    ' =========================================================================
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
