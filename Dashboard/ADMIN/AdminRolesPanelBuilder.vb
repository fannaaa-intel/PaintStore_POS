Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  AdminRolesPanelBuilder  —  Admin ▸ Roles  (READ-ONLY reference view)
'
'  Roles are fixed by the system and are not editable from this screen.
'
'  LAYOUT (Dec 2026): a title with one line of explanation, then one CARD per
'  role in a responsive grid (3 / 2 / 1 columns by width). Each card shows the
'  role's icon in its colour (UI/RoleStyle.vb), what the role can open as
'  chips, and its people: active count, a stacked avatar row, and "View
'  users" - the whole card is clickable and opens User Management filtered
'  to that role. Cards lift on hover; the grid fades in on load.
'
'  SQL (single round trip — counts come from a LEFT JOIN, not 5 extra queries):
'    SELECT r.role_id, r.role_name, r.description,
'           SUM(CASE WHEN u.is_active = 1 THEN 1 ELSE 0 END) AS active_cnt,
'           COUNT(u.user_id) AS total_cnt
'    FROM roles r LEFT JOIN users u ON u.role_id = r.role_id
'    GROUP BY r.role_id, r.role_name, r.description
'    ORDER BY r.role_id
' =============================================================================
Public Class AdminRolesPanelBuilder

    ' ── PALETTE  (matches AdminUserPanelBuilder / the Accountant panels) ──────
    Private Shared ReadOnly MintDark As Color = Theme.Dark
    Private Shared ReadOnly MintPrimary As Color = Theme.Primary
    Private Shared ReadOnly MintBg As Color = Theme.PageBg
    Private Shared ReadOnly CardBg As Color = Theme.White
    Private Shared ReadOnly SubText As Color = Theme.SubText
    Private Shared ReadOnly FaintText As Color = Theme.FaintText
    Private Shared ReadOnly RowDivider As Color = Theme.RowDivider
    Private Shared ReadOnly RowHover As Color = Theme.RowHover

    ' Per-role badge tints, keyed by role_id (1 Admin … 5 Procurement).
    Private Shared ReadOnly TintMint As (fore As Color, back As Color) =
        (Theme.Brand700, Theme.SuccessBg)
    Private Shared ReadOnly TintBlue As (fore As Color, back As Color) =
        (Theme.InfoText, Theme.InfoBg)
    Private Shared ReadOnly TintAmber As (fore As Color, back As Color) =
        (Theme.WarningText, Theme.WarningBg)
    Private Shared ReadOnly TintPlum As (fore As Color, back As Color) =
        (Theme.VioletText, Theme.VioletBg)
    Private Shared ReadOnly TintGrey As (fore As Color, back As Color) =
        (Theme.N500, Theme.N100)

    ' ── DATA MODEL ────────────────────────────────────────────────────────────
    ' Set by ADMIN_STAFF so a role row can hand the admin straight to the
    ' matching filter in User Management.
    Public Shared NavigateToUsers As Action(Of Integer)

    ' The roles the login screen can actually route. RouteByRole in LogIn.vb is
    ' a Select Case over these exact names, so a role NOT in this set exists in
    ' the database but can never sign in - the login lands on "Unknown role".
    ' Listing them here lets the panel say so instead of showing the row as if
    ' it were usable.
    Private Shared ReadOnly RoutableRoles As String() =
        {"Admin", "Cashier", "Inventory", "Accountant", "Procurement"}

    ' What each role reaches, derived from the dashboard each one is routed to.
    ' Kept beside RoutableRoles so the two are read - and updated - together.
    Private Shared Function ModulesFor(roleName As String) As String
        Select Case roleName
            Case "Admin"
                Return "Users, Roles, Store Settings, Categories, Suppliers, " &
                       "Color Formulas, all Oversight reports, Activity Log"
            Case "Cashier"
                Return "POS terminal, Returns, Cash drawer, Shift reports"
            Case "Inventory"
                Return "Item list, Stock levels, Adjustments, Put-away, Low stock"
            Case "Accountant"
                Return "Income, Ledger, Payables, Sales history, Financial reports"
            Case "Procurement"
                Return "Suppliers, Purchase orders, Price quotations, Receiving, Deliveries, Stock level, Reports"
            Case Else
                Return ""
        End Select
    End Function

    Private Shared Function IsRoutable(roleName As String) As Boolean
        For Each n In RoutableRoles
            If String.Equals(n, roleName, StringComparison.OrdinalIgnoreCase) Then Return True
        Next
        Return False
    End Function

    Private Class RoleRecord
        Public RoleId As Integer
        Public RoleName As String
        Public Description As String
        Public ActiveCount As Integer
        Public TotalCount As Integer
    End Class

    ' ── STATE ─────────────────────────────────────────────────────────────────
    Private Const SIDE_PAD As Integer = 24
    Private Const ROW_H As Integer = 64
    Private Const HDR_H As Integer = 44
    Private Const PAD_TOP As Integer = 4
    Private Const PAD_BOTTOM As Integer = 12

    Private Shared _container As Panel
    Private Shared _scrollHost As Panel
    Private Shared _rows As New List(Of RoleRecord)
    Private Shared _reflowAttached As Boolean = False
    Private Shared _live As Timer
    Private Shared _tempPw As Integer            ' active accounts on a temporary password

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadRoles(container As Panel)
        _container = container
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
                    "SELECT r.role_id, r.role_name, r.description, " &
                    "COALESCE(SUM(CASE WHEN u.is_active = 1 THEN 1 ELSE 0 END), 0) AS active_cnt, " &
                    "COUNT(u.user_id) AS total_cnt " &
                    "FROM roles r LEFT JOIN users u ON u.role_id = r.role_id " &
                    "GROUP BY r.role_id, r.role_name, r.description " &
                    "ORDER BY r.role_id"

                Using cmd As New MySqlCommand(sql, conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            _rows.Add(New RoleRecord With {
                                .RoleId = SafeInt(rdr("role_id")),
                                .RoleName = SafeStr(rdr("role_name")),
                                .Description = SafeStr(rdr("description")),
                                .ActiveCount = SafeInt(rdr("active_cnt")),
                                .TotalCount = SafeInt(rdr("total_cnt"))
                            })
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not load roles: " & ErrorLog.ForUser(ex), "Database Error",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' One ToolTip for the whole panel; a per-row instance would leak.
    Private Shared ReadOnly _tips As New ToolTip()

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
    Private Const CARD_MIN_W As Integer = 330
    Private Const CARD_H As Integer = 250
    Private Const GAP As Integer = 16

    ' People per role, for the avatar row (name + username), loaded with the cards.
    Private Shared _people As New Dictionary(Of Integer, List(Of (name As String, user As String)))

    Private Shared Sub Render()
        LoadPeople()
        LoadTempPw()
        LiveKit.Unwatch(_live)
        _container.SuspendLayout()
        ScreenHost.Clear(_container)
        _container.BackColor = MintBg

        Dim host As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = MintBg, .AutoScroll = True,
            .Padding = New Padding(SIDE_PAD - Card.Inset, 0, SIDE_PAD - Card.Inset, SIDE_PAD)
        }
        _scrollHost = host

        Dim cards As New List(Of Card)
        If _rows.Count = 0 Then
            host.Controls.Add(PageKit.EmptyHost("No roles found.", Icons.Lock))
        Else
            For Each r In _rows
                Dim c = BuildRoleCard(r)
                cards.Add(c)
                host.Controls.Add(c)
            Next
        End If

        ' Responsive grid: as many columns as fit at CARD_MIN_W, cards share
        ' the width equally.
        Dim layoutGrid As Action =
            Sub()
                If cards.Count = 0 Then Return
                Dim avail As Integer = host.ClientSize.Width - host.Padding.Horizontal
                Dim cols As Integer = Math.Max(1, Math.Min(3, (avail + GAP) \ (CARD_MIN_W + GAP)))
                Dim cw As Integer = (avail - GAP * (cols - 1)) \ cols
                For i As Integer = 0 To cards.Count - 1
                    Dim col As Integer = i Mod cols, row As Integer = i \ cols
                    cards(i).SetBounds(host.Padding.Left + col * (cw + GAP) + host.AutoScrollPosition.X,
                                       8 + row * (CARD_H + GAP) + host.AutoScrollPosition.Y, cw, CARD_H)
                Next
                Dim rowsN As Integer = (cards.Count + cols - 1) \ cols
                host.AutoScrollMinSize = New Size(0, 8 + rowsN * (CARD_H + GAP) + host.Padding.Bottom)
            End Sub
        AddHandler host.Resize, Sub() layoutGrid()

        _container.Controls.Add(host)
        _container.Controls.Add(BuildWaitingStrip())
        _container.Controls.Add(BuildTopRegion())
        _container.ResumeLayout()
        layoutGrid()
        ' Live: redraw when accounts or their roles change.
        _live = LiveKit.Watch(_container, host, AddressOf LiveSignature,
                              Sub()
                                  LoadData()
                                  Render()
                              End Sub)
        AddHandler host.HandleCreated, Sub() host.BeginInvoke(New MethodInvoker(Sub() Motion.Reveal(host)))
    End Sub

    ' =========================================================================
    '  WAITING ON YOU  +  LIVE
    ' =========================================================================
    Private Shared Sub LoadTempPw()
        _tempPw = 0
        If Not AccountRequests.HasApprovalColumns() Then Return
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM users WHERE is_active = 1 AND must_change_password = 1 " &
                    "AND COALESCE(status,'Approved') = 'Approved'", conn)
                    _tempPw = SafeInt(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("AdminRoles LoadTempPw", ex)
        End Try
    End Sub

    Private Shared Function BuildWaitingStrip() As Panel
        ' 1. Roles nobody can do: no active account holds them.
        Dim empty = _rows.Where(Function(r) r.ActiveCount = 0).ToList()
        Dim t1 As Card
        If empty.Count = 0 Then
            t1 = LiveKit.WaitTile(Icons.People, Tone.Danger, "Every role is staffed",
                "Each role has at least one active account", False, Sub() GoUsers(0))
        Else
            Dim firstId As Integer = empty(0).RoleId
            t1 = LiveKit.WaitTile(Icons.People, Tone.Danger,
                If(empty.Count = 1, empty(0).RoleName & " has nobody", empty.Count & " roles have nobody"),
                "No active account - that work can't be done", True, Sub() GoUsers(firstId))
        End If

        ' 2. A single Admin is a single point of failure (locked out = stuck).
        Dim admin = _rows.FirstOrDefault(Function(r) String.Equals(r.RoleName, "Admin", StringComparison.OrdinalIgnoreCase))
        Dim admins As Integer = If(admin Is Nothing, 0, admin.ActiveCount)
        Dim adminId As Integer = If(admin Is Nothing, 0, admin.RoleId)
        Dim t2 As Card
        If admins >= 2 Then
            t2 = LiveKit.WaitTile(Icons.Lock, Tone.Warning, admins & " Admin accounts",
                "A backup can step in if one is locked out", False, Sub() GoUsers(adminId))
        Else
            t2 = LiveKit.WaitTile(Icons.Lock, Tone.Warning, "Only one Admin account",
                "Add a second Admin as a backup", True, Sub() GoUsers(adminId))
        End If

        ' 3. Accounts still on the password an admin handed out.
        Dim t3 As Card
        If _tempPw = 0 Then
            t3 = LiveKit.WaitTile(Icons.Contact, Tone.Info, "Every password is personal",
                "No one is still on a temporary password", False, Sub() GoView("temppw"))
        Else
            t3 = LiveKit.WaitTile(Icons.Contact, Tone.Info,
                _tempPw & If(_tempPw = 1, " account", " accounts") & " on a temporary password",
                "Not changed at first log-in yet - click to list", True, Sub() GoView("temppw"))
        End If
        Return LiveKit.StripHost(SIDE_PAD, {t1, t2, t3}, MintBg)
    End Function

    Private Shared Sub GoUsers(roleId As Integer)
        LiveKit.Unwatch(_live)
        If roleId > 0 AndAlso NavigateToUsers IsNot Nothing Then
            NavigateToUsers(roleId)
        Else
            GoView("")
        End If
    End Sub

    Private Shared Sub GoView(view As String)
        LiveKit.Unwatch(_live)
        Dim frm = TryCast(_container?.FindForm(), ADMIN_STAFF)
        If frm IsNot Nothing Then frm.OpenUsers(view)
    End Sub

    Private Shared Function LiveSignature() As String
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT CONCAT_WS('|', COUNT(*), COALESCE(MAX(user_id),0), COALESCE(SUM(is_active),0), " &
                    "COALESCE(SUM(role_id * (is_active + 1)),0), COALESCE(SUM(LENGTH(full_name)),0)" &
                    If(AccountRequests.HasApprovalColumns(), ", COALESCE(SUM(must_change_password),0)", "") &
                    ", (SELECT COUNT(*) FROM roles)) FROM users", conn)
                    Return LiveKit.SigText(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("AdminRoles LiveSignature", ex)
            Return ""
        End Try
    End Function

    Private Shared Sub LoadPeople()
        _people.Clear()
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT role_id, full_name, username FROM users WHERE is_active = 1 ORDER BY full_name", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim rid As Integer = SafeInt(rdr("role_id"))
                            If Not _people.ContainsKey(rid) Then _people(rid) = New List(Of (name As String, user As String))
                            _people(rid).Add((SafeStr(rdr("full_name")), SafeStr(rdr("username"))))
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("AdminRoles LoadPeople", ex)
        End Try
    End Sub

    ' =========================================================================
    '  TOP REGION  —  title, one line of explanation, Read-only pill
    ' =========================================================================
    Private Shared Function BuildTopRegion() As Panel
        Dim region As New Panel With {.Dock = DockStyle.Top, .Height = 104, .BackColor = MintBg}
        region.Controls.Add(New Label With {
            .Text = "Roles", .Font = Theme.Bold(28), .ForeColor = MintDark,
            .AutoSize = True, .Location = New Point(SIDE_PAD, 16), .BackColor = Theme.Clear
        })
        region.Controls.Add(New Label With {
            .Text = "Every account has one role. A role decides which dashboard the person signs in to " &
                    "and what they can open. Click a role to see its people.",
            .Font = Theme.Regular(10), .ForeColor = SubText,
            .AutoSize = True, .Location = New Point(SIDE_PAD + 2, 68), .BackColor = Theme.Clear
        })
        Dim pill As New StatusBadge With {.Text = "Fixed by the system", .BadgeTone = Tone.Neutral, .ShowDot = False}
        _tips.SetToolTip(pill, "Roles cannot be added or edited. Change a person's role in User Management > Edit.")
        region.Controls.Add(pill)
        AddHandler region.Resize,
            Sub()
                pill.Left = region.Width - pill.Width - SIDE_PAD
                pill.Top = 30
            End Sub
        Return region
    End Function

    ' =========================================================================
    '  ROLE CARD
    ' =========================================================================
    Private Shared Function GlyphFor(roleName As String) As String
        Select Case roleName
            Case "Admin" : Return Icons.Lock
            Case "Cashier" : Return Icons.Cart
            Case "Inventory" : Return Icons.Box
            Case "Accountant" : Return Icons.Bank
            Case "Procurement" : Return Icons.Truck
            Case Else : Return Icons.People
        End Select
    End Function

    Private Shared Function BuildRoleCard(r As RoleRecord) As Card
        Dim routable As Boolean = IsRoutable(r.RoleName)
        Dim colors = StatusBadge.Colors(RoleStyle.ToneOf(r.RoleName))
        Dim card As New Card With {.Clickable = True, .BackColor = MintBg}

        ' Icon chip in the role's colour.
        Dim glyph As String = GlyphFor(r.RoleName)
        Dim chip As New BufferedPanel With {.Size = New Size(44, 44), .BackColor = Theme.Clear}
        AddHandler chip.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Using br As New SolidBrush(colors.bg)
                    e.Graphics.FillRoundedRectangle(br, New Rectangle(0, 0, 43, 43), Theme.RadiusLg)
                End Using
                TextRenderer.DrawText(e.Graphics, glyph, Icons.IconFont(20), New Rectangle(0, 0, 44, 44), colors.text,
                                      TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End Sub

        Dim lblName As New Label With {
            .Text = r.RoleName, .Font = Theme.Bold(14), .ForeColor = MintDark,
            .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblSub As New Label With {
            .Text = If(routable, "Signs in to the " & r.RoleName & " dashboard", "Cannot sign in (no dashboard)"),
            .Font = Theme.Regular(9), .ForeColor = If(routable, FaintText, Theme.Danger),
            .AutoSize = True, .BackColor = Theme.Clear
        }

        ' What it can open, as chips that wrap.
        Dim lblCan As New Label With {
            .Text = "CAN OPEN", .Font = Theme.Semibold(8), .ForeColor = FaintText,
            .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim reach As String = ModulesFor(r.RoleName)
        If reach = "" Then reach = If(r.Description = "", "—", r.Description)
        Dim flow As New FlowLayoutPanel With {
            .BackColor = Theme.Clear, .WrapContents = True, .AutoSize = False,
            .Padding = New Padding(0), .Margin = New Padding(0)
        }
        For Each part In reach.Split(","c)
            Dim t As String = part.Trim()
            If t = "" Then Continue For
            flow.Controls.Add(New StatusBadge With {
                .Text = t, .BadgeTone = Tone.Neutral, .ShowDot = False,
                .Margin = New Padding(0, 0, 6, 6)})
        Next

        ' People: stacked avatars + "2 active · View users ›".
        Dim people = If(_people.ContainsKey(r.RoleId), _people(r.RoleId), New List(Of (name As String, user As String)))
        ' Exactly as wide as the faces it draws, so it never covers the count.
        Dim faces As Integer = Math.Min(4, people.Count)
        Dim avatars As New BufferedPanel With {
            .Size = New Size(Math.Max(1, faces * 20 + 10 + If(people.Count > 4, 28, 0)), 30), .BackColor = Theme.Clear}
        AddHandler avatars.Paint,
            Sub(s, e)
                Dim shown As Integer = Math.Min(4, people.Count)
                For i As Integer = shown - 1 To 0 Step -1
                    Dim rc As New Rectangle(i * 20, 0, 28, 28)
                    Using ring As New SolidBrush(Theme.White)
                        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                        e.Graphics.FillEllipse(ring, New Rectangle(rc.X - 2, rc.Y - 1, 32, 31))
                    End Using
                    RoleStyle.DrawAvatar(e.Graphics, rc, RoleStyle.Initials(people(i).name, people(i).user), r.RoleName)
                Next
                If people.Count > 4 Then
                    TextRenderer.DrawText(e.Graphics, "+" & (people.Count - 4), Theme.Semibold(9),
                                          New Point(4 * 20 + 4, 7), SubText)
                End If
            End Sub
        If people.Count > 0 Then
            _tips.SetToolTip(avatars, String.Join(", ", people.Select(Function(pp) pp.name)))
        End If
        Dim disabledN As Integer = r.TotalCount - r.ActiveCount
        Dim lblCount As New Label With {
            .Text = If(r.ActiveCount = 0, "No one yet",
                       r.ActiveCount & If(r.ActiveCount = 1, " active user", " active users")) &
                    If(disabledN > 0, " · " & disabledN & " disabled", ""),
            .Font = Theme.Semibold(9.5F), .ForeColor = If(r.ActiveCount = 0, FaintText, MintDark),
            .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblView As New Label With {
            .Text = "View users  " & ChrW(8250), .Font = Theme.Semibold(9.5F), .ForeColor = MintPrimary,
            .AutoSize = True, .BackColor = Theme.Clear
        }

        card.Controls.AddRange({chip, lblName, lblSub, lblCan, flow, avatars, lblCount, lblView})

        AddHandler card.Resize,
            Sub()
                Dim pad = card.Padding
                Dim x0 As Integer = pad.Left, w As Integer = card.Width - pad.Horizontal
                chip.Location = New Point(x0, pad.Top)
                lblName.Location = New Point(chip.Right + 12, pad.Top + 1)
                lblSub.Location = New Point(chip.Right + 13, lblName.Bottom + 1)
                lblCan.Location = New Point(x0, chip.Bottom + 14)
                Dim footTop As Integer = card.Height - pad.Bottom - 30
                flow.Location = New Point(x0, lblCan.Bottom + 6)
                flow.Size = New Size(w, Math.Max(20, footTop - flow.Top - 8))
                Dim av As Integer = If(people.Count > 0, avatars.Width, 0)
                avatars.Visible = people.Count > 0
                avatars.Location = New Point(x0, footTop + 1)
                lblCount.Location = New Point(x0 + If(av > 0, av + 6, 0), footTop + 6)
                lblView.Location = New Point(card.Width - pad.Right - lblView.Width, footTop + 6)
                card.Invalidate()
            End Sub

        ' Hairline above the footer.
        AddHandler card.Paint,
            Sub(s, e)
                Dim pad = card.Padding
                Dim yLine As Integer = card.Height - pad.Bottom - 40
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, pad.Left, yLine, card.Width - pad.Right, yLine)
                End Using
            End Sub

        Dim rid As Integer = r.RoleId
        AddHandler card.Click, Sub() If NavigateToUsers IsNot Nothing Then NavigateToUsers(rid)
        _tips.SetToolTip(card, "Open User Management filtered to " & r.RoleName)
        Return card
    End Function

End Class
