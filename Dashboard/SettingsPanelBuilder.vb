Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.IO
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  SettingsPanelBuilder - the Settings page, shared by all five dashboards.
'
'  Replaces the old "My Account" sidebar button. Which tabs appear depends on
'  who is signed in:
'
'    Everyone      My Account    name, username, role, email + Change Password
'                  My Activity   this user's own history - never anyone else's
'    Cashier       Payment Methods - view, and REQUEST an add/removal
'    Accountant    Report Signatories - Checked by / Approved by on reports
'    Inventory     Database Backup - back up, and restore with an Admin's
'                  password, because it replaces every sale, user and stock
'                  record
'    Admin         Store & Payments, Payment Requests (approve / reject),
'                  Report Signatories, Database Backup, Recycle Bin
'
'  Nothing here shows another account's data: every query is filtered by
'  Session.CurrentUserId, and the admin-only tabs are not built for anyone
'  else even if this panel were opened from another dashboard.
' =============================================================================
Public Class SettingsPanelBuilder

    ' ── PALETTE (matches the admin panels) ───────────────────────────────────
    Private Shared ReadOnly MintDark As Color = Theme.Dark
    Private Shared ReadOnly MintPrimary As Color = Theme.Primary
    Private Shared ReadOnly MintBg As Color = Theme.PageBg
    Private Shared ReadOnly CardBg As Color = Theme.White
    Private Shared ReadOnly SubText As Color = Theme.SubText
    Private Shared ReadOnly FaintText As Color = Theme.FaintText
    Private Shared ReadOnly RowDivider As Color = Theme.RowDivider

    Private Const SIDE_PAD As Integer = 24

    Private Enum SettingsTab
        Account
        Activity
        Payments
        Store
        PayRequests
        Backup
        RecycleBin
        Signatories
    End Enum

    Private Shared _container As Panel
    Private Shared _host As Panel
    Private Shared _tab As SettingsTab = SettingsTab.Account
    Private Shared _activityRange As Integer = 1   ' index into ActivityRanges
    Private Shared _backupFolder As String = ""

    Private Shared ReadOnly ActivityRanges As String() = {"Today", "Last 7 days", "Last 30 days", "All time"}

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadSettings(container As Panel)
        _container = container
        _tab = SettingsTab.Account
        If _backupFolder = "" Then _backupFolder = Backup.DefaultFolder
        Render()
    End Sub

    Private Shared ReadOnly Property IsAdmin As Boolean
        Get
            Return String.Equals(Session.CurrentRole, "Admin", StringComparison.OrdinalIgnoreCase)
        End Get
    End Property

    Private Shared ReadOnly Property IsCashier As Boolean
        Get
            Return String.Equals(Session.CurrentRole, "Cashier", StringComparison.OrdinalIgnoreCase)
        End Get
    End Property

    Private Shared ReadOnly Property IsAccountant As Boolean
        Get
            Return String.Equals(Session.CurrentRole, "Accountant", StringComparison.OrdinalIgnoreCase)
        End Get
    End Property

    Private Shared ReadOnly Property IsInventory As Boolean
        Get
            Return String.Equals(Session.CurrentRole, "Inventory", StringComparison.OrdinalIgnoreCase)
        End Get
    End Property

    ' Who may make a backup. Restoring as anyone but the Admin also needs an
    ' Admin's password (DoRestore).
    Private Shared ReadOnly Property CanBackUp As Boolean
        Get
            Return IsAdmin OrElse IsInventory
        End Get
    End Property

    Private Shared Function TabsForRole() As List(Of (tab As SettingsTab, caption As String))
        Dim tabs As New List(Of (SettingsTab, String)) From {
            (SettingsTab.Account, "My Account"),
            (SettingsTab.Activity, "My Activity")
        }
        If IsCashier Then tabs.Add((SettingsTab.Payments, "Payment Methods"))
        If IsAccountant Then tabs.Add((SettingsTab.Signatories, "Report Signatories"))
        If IsInventory Then tabs.Add((SettingsTab.Backup, "Database Backup"))
        If IsAdmin Then
            tabs.Add((SettingsTab.Store, "Store & Payments"))
            If PaymentRequests.HasTable() Then
                Dim n As Integer = PaymentRequests.PendingCount()
                tabs.Add((SettingsTab.PayRequests, "Payment Requests" & If(n > 0, "  (" & n.ToString() & ")", "")))
            End If
            tabs.Add((SettingsTab.Signatories, "Report Signatories"))
            tabs.Add((SettingsTab.Backup, "Database Backup"))
            tabs.Add((SettingsTab.RecycleBin, "Recycle Bin"))
        End If
        Return tabs
    End Function

    ' =========================================================================
    '  FRAME: header (avatar, who is signed in), tab strip, content host
    ' =========================================================================
    Private Shared _strip As Control
    Private Shared _tabs As New List(Of (tab As SettingsTab, caption As String, glyph As String, count As Integer))
    Private Shared _tabRects As New List(Of Rectangle)
    Private Shared _tabHover As Integer = -1
    Private Shared _tabIcons As Boolean = True
    Private Shared _tabFont As Font = Theme.Semibold(10)
    ' Underline indicator: drawn at (x, w), slid between tabs.
    Private Shared _indX, _indW As Single

    Private Shared Function GlyphOf(t As SettingsTab) As String
        Select Case t
            Case SettingsTab.Account : Return Icons.Contact
            Case SettingsTab.Activity : Return Icons.History
            Case SettingsTab.Payments : Return Icons.Card
            Case SettingsTab.Store : Return Icons.Settings
            Case SettingsTab.PayRequests : Return Icons.Checklist
            Case SettingsTab.Backup : Return Icons.Sync
            Case SettingsTab.RecycleBin : Return Icons.Delete
            Case SettingsTab.Signatories : Return Icons.Edit
            Case Else : Return ""
        End Select
    End Function

    Private Shared Sub Render()
        _container.SuspendLayout()
        _container.Controls.Clear()
        _container.BackColor = MintBg

        _host = New Panel With {.Dock = DockStyle.Fill, .BackColor = MintBg}

        ' ── Header: title, then avatar + name + @username + role chip ───────
        Dim titleBar As New Panel With {.Dock = DockStyle.Top, .Height = 112, .BackColor = MintBg}
        titleBar.Controls.Add(New Label With {
            .Text = "Settings", .Font = Theme.Bold(28), .ForeColor = MintDark,
            .AutoSize = True, .Location = New Point(SIDE_PAD, 12), .BackColor = Theme.Clear
        })
        Dim av As Control = RoleStyle.Avatar(Session.CurrentFullName, Session.CurrentUsername, Session.CurrentRole, 30)
        av.Location = New Point(SIDE_PAD + 2, 70)
        Dim lblWho As New Label With {
            .Text = "Signed in as " & Session.CurrentFullName, .Font = Theme.Semibold(10), .ForeColor = MintDark,
            .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim lblUser As New Label With {
            .Text = "@" & Session.CurrentUsername, .Font = Theme.Regular(9.5F), .ForeColor = FaintText,
            .AutoSize = True, .BackColor = Theme.Clear
        }
        Dim roleChip As Global.PaintStore_POS.StatusBadge = RoleStyle.Chip(Session.CurrentRole)
        titleBar.Controls.AddRange({av, lblWho, lblUser, roleChip})
        lblWho.Location = New Point(av.Right + 10, av.Top + (av.Height - lblWho.PreferredHeight) \ 2)
        lblUser.Location = New Point(lblWho.Left + lblWho.PreferredWidth + 6, lblWho.Top + 1)
        roleChip.Location = New Point(lblUser.Left + lblUser.PreferredWidth + 10, av.Top + (av.Height - roleChip.Height) \ 2)

        ' ── Tab strip: icon + caption, sliding underline, count bubble ──────
        _tabs.Clear()
        For Each t In TabsForRole()
            Dim cap As String = t.caption
            Dim n As Integer = 0
            ' "Payment Requests  (2)" -> caption + a count bubble.
            Dim open As Integer = cap.IndexOf("  (")
            If open > 0 Then
                Integer.TryParse(cap.Substring(open + 3).TrimEnd(")"c), n)
                cap = cap.Substring(0, open)
            End If
            _tabs.Add((t.tab, cap, GlyphOf(t.tab), n))
        Next
        Dim strip As New BufferedPanel With {.Dock = DockStyle.Top, .Height = 48, .BackColor = MintBg, .Cursor = Cursors.Hand}
        _strip = strip
        AddHandler strip.Paint, AddressOf PaintTabStrip
        AddHandler strip.Resize, Sub() LayoutTabs(snap:=True)
        AddHandler strip.MouseMove,
            Sub(s, e)
                Dim i As Integer = _tabRects.FindIndex(Function(r) r.Contains(e.Location))
                If i <> _tabHover Then
                    _tabHover = i
                    strip.Invalidate()
                End If
            End Sub
        AddHandler strip.MouseLeave,
            Sub()
                _tabHover = -1
                strip.Invalidate()
            End Sub
        AddHandler strip.MouseClick,
            Sub(s, e)
                Dim i As Integer = _tabRects.FindIndex(Function(r) r.Contains(e.Location))
                If i >= 0 AndAlso _tabs(i).tab <> _tab Then ShowTab(_tabs(i).tab)
            End Sub

        _container.Controls.Add(_host)
        _container.Controls.Add(strip)
        _container.Controls.Add(titleBar)
        _container.ResumeLayout()
        LayoutTabs(snap:=True)
        ShowTab(_tab)
    End Sub

    ' Measures the tabs; on a narrow screen the padding, then the icons, then
    ' the type size step down until the Admin's seven tabs fit.
    Private Shared Sub LayoutTabs(snap As Boolean)
        If _strip Is Nothing Then Return
        Dim avail As Integer = _strip.ClientSize.Width - SIDE_PAD * 2
        If avail <= 0 Then Return
        For Each spec In {(28, True, 10.0F), (20, True, 10.0F), (16, False, 10.0F), (12, False, 9.0F)}
            Dim f As Font = Theme.Semibold(spec.Item3)
            Dim total As Integer = 0
            For Each t In _tabs
                total += TabWidth(t.caption, t.count, f, spec.Item2, spec.Item1)
            Next
            If total <= avail OrElse spec.Item1 = 12 Then
                _tabFont = f : _tabIcons = spec.Item2
                _tabRects.Clear()
                Dim x As Integer = SIDE_PAD
                For Each t In _tabs
                    Dim w As Integer = TabWidth(t.caption, t.count, f, spec.Item2, spec.Item1)
                    _tabRects.Add(New Rectangle(x, 4, w, _strip.Height - 8))
                    x += w
                Next
                Exit For
            End If
        Next
        If snap Then
            Dim i As Integer = _tabs.FindIndex(Function(t) t.tab = _tab)
            If i >= 0 AndAlso i < _tabRects.Count Then
                _indX = _tabRects(i).X + 8 : _indW = _tabRects(i).Width - 16
            End If
        End If
        _strip.Invalidate()
    End Sub

    Private Shared Function TabWidth(caption As String, count As Integer, f As Font, icons As Boolean, pad As Integer) As Integer
        Return TextRenderer.MeasureText(caption, f, Size.Empty, TextFormatFlags.NoPrefix).Width + pad + If(icons, 22, 0) + If(count > 0, 26, 0)
    End Function

    Private Shared Sub PaintTabStrip(sender As Object, e As PaintEventArgs)
        Dim g = e.Graphics
        g.SmoothingMode = SmoothingMode.AntiAlias
        Dim strip = CType(sender, Control)
        Using pen As New Pen(RowDivider, 1)
            g.DrawLine(pen, SIDE_PAD, strip.Height - 2, strip.Width - SIDE_PAD, strip.Height - 2)
        End Using
        For i As Integer = 0 To Math.Min(_tabs.Count, _tabRects.Count) - 1
            Dim t = _tabs(i)
            Dim rc As Rectangle = _tabRects(i)
            Dim active As Boolean = (t.tab = _tab)
            If i = _tabHover AndAlso Not active Then
                Using br As New SolidBrush(Theme.Brand50)
                    g.FillRoundedRectangle(br, New Rectangle(rc.X + 2, rc.Y, rc.Width - 4, rc.Height - 6), Theme.RadiusMd)
                End Using
            End If
            Dim fg As Color = If(active, MintPrimary, If(i = _tabHover, MintDark, SubText))
            Dim x As Integer = rc.X + (rc.Width - (TextRenderer.MeasureText(t.caption, _tabFont, Size.Empty, TextFormatFlags.NoPrefix).Width +
                                                  If(_tabIcons, 22, 0) + If(t.count > 0, 26, 0))) \ 2
            Dim cy As Integer = rc.Y + (rc.Height - 6) \ 2
            If _tabIcons AndAlso t.glyph <> "" Then
                TextRenderer.DrawText(g, t.glyph, Icons.IconFont(14), New Rectangle(x, cy - 10, 18, 20), fg,
                                      TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
                x += 22
            End If
            Dim tw As Integer = TextRenderer.MeasureText(t.caption, _tabFont, Size.Empty, TextFormatFlags.NoPrefix).Width
            TextRenderer.DrawText(g, t.caption, If(active, _tabFont, Theme.GetFont(_tabFont.FontFamily.Name, _tabFont.Size, FontStyle.Regular)),
                                  New Rectangle(x, cy - 11, tw + 4, 22), fg,
                                  TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPadding Or
                                  TextFormatFlags.NoPrefix)
            x += tw + 6
            If t.count > 0 Then
                Dim bub As New Rectangle(x, cy - 9, 20, 18)
                Using br As New SolidBrush(Theme.Warning)
                    g.FillEllipse(br, bub)
                End Using
                TextRenderer.DrawText(g, t.count.ToString(), Theme.Bold(8), bub, Theme.White,
                                      TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End If
        Next
        ' Sliding underline under the selected tab.
        If _indW > 0 Then
            Using br As New SolidBrush(MintPrimary)
                g.FillRoundedRectangle(br, New Rectangle(CInt(_indX), strip.Height - 5, CInt(_indW), 3), 1)
            End Using
        End If
    End Sub

    ' Moves the underline to the selected tab over Motion.Base.
    Private Shared Sub SlideIndicator()
        Dim i As Integer = _tabs.FindIndex(Function(t) t.tab = _tab)
        If _strip Is Nothing OrElse i < 0 OrElse i >= _tabRects.Count Then Return
        Dim fromX As Single = _indX, fromW As Single = _indW
        Dim toX As Single = _tabRects(i).X + 8, toW As Single = _tabRects(i).Width - 16
        If fromW <= 0 Then fromX = toX : fromW = toW
        Dim strip As Control = _strip
        Motion.Run(Motion.Slow,
            Sub(p)
                _indX = CSng(fromX + (toX - fromX) * p)
                _indW = CSng(fromW + (toW - fromW) * p)
                If Not strip.IsDisposed Then strip.Invalidate()
            End Sub, owner:=strip, key:="tabind")
    End Sub

    Private Shared Sub ShowTab(t As SettingsTab)
        _tab = t
        SlideIndicator()

        _host.SuspendLayout()
        For Each c As Control In _host.Controls.Cast(Of Control).ToList()
            c.Dispose()
        Next
        _host.Controls.Clear()
        Select Case t
            Case SettingsTab.Account : BuildAccountTab()
            Case SettingsTab.Activity : BuildActivityTab()
            Case SettingsTab.Payments : BuildPaymentsTab()
            Case SettingsTab.Store
                If IsAdmin Then
                    ' The existing Store Settings screen, unchanged, inside the tab.
                    Dim inner As New Panel With {.Dock = DockStyle.Fill, .BackColor = MintBg}
                    _host.Controls.Add(inner)
                    AdminStoreSettingsPanelBuilder.LoadStoreSettings(inner, showTitle:=False)
                End If
            Case SettingsTab.PayRequests : If IsAdmin Then BuildPayRequestsTab()
            Case SettingsTab.Backup : If CanBackUp Then BuildBackupTab()
            Case SettingsTab.RecycleBin : If IsAdmin Then BuildRecycleTab()
            Case SettingsTab.Signatories : If IsAdmin OrElse IsAccountant Then BuildSignatoriesTab()
        End Select
        _host.ResumeLayout()
        If _host.IsHandleCreated AndAlso t <> SettingsTab.Store Then Motion.Reveal(_host, Motion.Fast)
    End Sub

    ' =========================================================================
    '  MY ACCOUNT  —  profile card, detail tiles, security card
    ' =========================================================================
    Private Shared Sub BuildAccountTab()
        Dim fullName As String = Session.CurrentFullName
        Dim username As String = Session.CurrentUsername
        Dim created As String = "-"
        Dim email As String = ""
        Dim hasEmail As Boolean = AccountRequests.HasEmailColumn()
        Dim lastSignIn As DateTime = DateTime.MinValue
        Dim pwChanged As DateTime = DateTime.MinValue
        Dim actions30 As Integer = 0
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT full_name, username, created_at" & If(hasEmail, ", email", "") &
                    " FROM users WHERE user_id = @id", conn)
                    cmd.Parameters.AddWithValue("@id", Session.CurrentUserId)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            fullName = rdr("full_name").ToString()
                            username = rdr("username").ToString()
                            If Not IsDBNull(rdr("created_at")) Then
                                created = Convert.ToDateTime(rdr("created_at")).ToString("MMMM d, yyyy")
                            End If
                            If hasEmail AndAlso Not IsDBNull(rdr("email")) Then email = rdr("email").ToString()
                        End If
                    End Using
                End Using
                ' The sign-in BEFORE this one, last own password change, and how
                ' busy the account has been - all from this user's own trail.
                Using cmd As New MySqlCommand(
                    "SELECT " &
                    "(SELECT created_at FROM activity_logs WHERE user_id = @id AND action = 'LOGIN' " &
                    "  ORDER BY log_id DESC LIMIT 1 OFFSET 1) AS prev_login, " &
                    "(SELECT MAX(created_at) FROM activity_logs WHERE user_id = @id " &
                    "  AND action IN ('PASSWORD_CHANGE','USER_RESET_PW','USER_PASSWORD_RESET')) AS pw, " &
                    "(SELECT COUNT(*) FROM activity_logs WHERE user_id = @id " &
                    "  AND created_at >= CURDATE() - INTERVAL 30 DAY) AS n30", conn)
                    cmd.Parameters.AddWithValue("@id", Session.CurrentUserId)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            If Not IsDBNull(rdr("prev_login")) Then lastSignIn = Convert.ToDateTime(rdr("prev_login"))
                            If Not IsDBNull(rdr("pw")) Then pwChanged = Convert.ToDateTime(rdr("pw"))
                            actions30 = Convert.ToInt32(rdr("n30"))
                        End If
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ' The session already has name/username; show those rather than nothing.
            ErrorLog.Write("Settings BuildAccountTab", ex)
        End Try

        Dim scroll As Panel = NewScrollHost()

        ' ── Security card (added first: Dock=Top stacks in reverse) ─────────
        Dim sec As Panel = NewCard("Password and security", BodyTop + 104, Icons.Lock,
                                   "Only you can change your password.")
        Dim lockChip As Control = IconChip(Icons.Lock, Tone.Info, 40)
        lockChip.Location = New Point(24, BodyTop)
        Dim secText As String = If(hasEmail AndAlso PasswordOtp.HasOtpTable(),
            "Two steps: your current password and email, then a 6-digit code sent to that email.",
            "Enter your current password, then choose a new one.")
        Dim lblSec As New Label With {
            .Text = secText, .Font = Theme.Regular(10), .ForeColor = SubText,
            .AutoSize = True, .Location = New Point(78, BodyTop + 2), .BackColor = Theme.Clear
        }
        Dim lblPwWhen As New Label With {
            .Text = If(pwChanged = DateTime.MinValue, "No password change recorded yet",
                       "Password last changed " & pwChanged.ToString("MMM d, yyyy")),
            .Font = Theme.Regular(9), .ForeColor = FaintText,
            .AutoSize = True, .Location = New Point(78, BodyTop + 24), .BackColor = Theme.Clear
        }
        Dim btnPw As AppButton = AppButton.Create("Change password", ButtonVariant.Primary, Icons.Lock,
            Sub() ChangePasswordModal.PromptVoluntary(Session.CurrentUserId, Session.CurrentFullName))
        btnPw.Location = New Point(78, BodyTop + 54)
        sec.Controls.AddRange({lockChip, lblSec, lblPwWhen, btnPw})

        ' ── Details card: one tile per fact, each with its icon ─────────────
        Dim details As Panel = NewCard("Account details", 200, Icons.Contact, "Who you are in the system.")
        Dim facts As New List(Of (glyph As String, label As String, value As String, warn As Boolean)) From {
            (Icons.Contact, "Full name", fullName, False),
            (Icons.People, "Username", username, False),
            (Icons.Lock, "Role", Session.CurrentRole, False),
            (Icons.Calendar, "Member since", created, False)}
        If hasEmail Then
            ' A missing email is a full-width warning at the end; a set one sits in the grid.
            facts.Insert(If(email = "", facts.Count, 2), (Icons.Mail, "Email",
                             If(email = "", "Not set - ask an Admin to add it (needed for password codes)", email),
                             email = ""))
        End If
        Dim tiles As New List(Of Control)
        For Each f In facts
            tiles.Add(FactTile(f.glyph, f.label, f.value, f.warn))
        Next
        details.Controls.AddRange(tiles.ToArray())
        AddHandler details.Resize,
            Sub()
                ' Two columns; the email tile spans both when it carries a warning.
                Dim w As Integer = details.Width - 48
                Dim colW As Integer = (w - 16) \ 2
                Dim x As Integer = 24, y As Integer = BodyTop, col As Integer = 0
                For i As Integer = 0 To tiles.Count - 1
                    Dim wide As Boolean = facts(i).warn
                    If wide AndAlso col = 1 Then
                        col = 0 : y += 64
                    End If
                    tiles(i).SetBounds(24 + col * (colW + 16), y, If(wide, w, colW), 54)
                    If wide Then
                        col = 0 : y += 64
                    Else
                        col += 1
                        If col = 2 Then col = 0 : y += 64
                    End If
                Next
                Dim needH As Integer = If(col = 0, y, y + 64) + 10
                If details.Height <> needH Then details.Height = needH
            End Sub

        ' ── Profile card: big avatar, name, @username, role, quick facts ────
        Dim prof As New BufferedPanel With {.Dock = DockStyle.Top, .Height = 136, .BackColor = MintBg}
        AddHandler prof.Paint,
            Sub(s, e)
                PanelRenderer.Draw(CType(s, Panel), e, True)
                ' A thin brand accent down the left edge, inside the border.
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Using br As New SolidBrush(MintPrimary)
                    e.Graphics.FillRoundedRectangle(br, New Rectangle(8, 24, 4, prof.Height - 48), 2)
                End Using
            End Sub
        Dim bigAv As Control = RoleStyle.Avatar(fullName, username, Session.CurrentRole, 72)
        bigAv.Location = New Point(24, 32)
        Dim lblName As New Label With {
            .Text = fullName, .Font = Theme.Bold(18), .ForeColor = MintDark,
            .AutoSize = True, .Location = New Point(112, 36), .BackColor = Theme.Clear
        }
        Dim lblHandle As New Label With {
            .Text = "@" & username, .Font = Theme.Regular(10), .ForeColor = FaintText,
            .AutoSize = True, .Location = New Point(114, 72), .BackColor = Theme.Clear
        }
        Dim chip As Global.PaintStore_POS.StatusBadge = RoleStyle.Chip(Session.CurrentRole)
        prof.Controls.AddRange({bigAv, lblName, lblHandle, chip})
        Dim stats As New List(Of Control) From {
            StatTile("Previous sign-in", If(lastSignIn = DateTime.MinValue, "First time", Ago(lastSignIn))),
            StatTile("Actions, last 30 days", actions30.ToString("N0")),
            StatTile("Password changed", If(pwChanged = DateTime.MinValue, "Never", Ago(pwChanged)))}
        prof.Controls.AddRange(stats.ToArray())
        AddHandler prof.Resize,
            Sub()
                chip.Location = New Point(lblHandle.Left + lblHandle.PreferredWidth + 10, lblHandle.Top - 1)
                Dim x As Integer = prof.Width - 24
                For i As Integer = stats.Count - 1 To 0 Step -1
                    x -= stats(i).Width
                    stats(i).Location = New Point(x, 46)
                    x -= 12
                    ' Hide the stats that would collide with the name on a narrow screen.
                    stats(i).Visible = x > lblName.Right + 24
                Next
            End Sub

        Dim sigCard As Panel = MySignatureCard()

        scroll.Controls.Add(Spacer())
        scroll.Controls.Add(sec)
        scroll.Controls.Add(Spacer())
        scroll.Controls.Add(sigCard)
        scroll.Controls.Add(Spacer())
        scroll.Controls.Add(details)
        scroll.Controls.Add(Spacer())
        scroll.Controls.Add(prof)
        _host.Controls.Add(scroll)
    End Sub

    ' "My signature": the user's own signature, printed on the Prepared by line
    ' of the reports they make (ReportSignatories.UserSigKey).
    Private Shared Function MySignatureCard() As Panel
        Dim canSign As Boolean = SharedImages.HasTable()
        Dim isAcct As Boolean = ReportSignatories.IsAccountantReport()
        Dim card As Panel = NewCard("My signature", 300, Icons.Edit, "Printed on the Prepared by line of reports you make.")

        Dim lblHint As New Label With {
            .Text = If(isAcct,
                       "Your reports name you in the Generated ... by line instead of a Prepared by line, so this signature is kept but not printed on them.",
                       "Sign once with the mouse or a pen; it is kept for next time and printed above your name."),
            .Font = Theme.Regular(10), .ForeColor = SubText, .AutoSize = False, .BackColor = Theme.Clear}
        Dim pad As New SignaturePad With {.Height = 120, .Enabled = canSign}
        If Not canSign Then pad.Hint = "Signatures need database section 31"
        pad.LoadPng(ReportSignatories.LoadSignature(ReportSignatories.UserSigKey(Session.CurrentUserId)))

        Dim btnUndo = AppButton.Create("Undo", ButtonVariant.Ghost, Icons.Back, Nothing, AppButtonSize.Sm)
        Dim btnClear = AppButton.Create("Clear", ButtonVariant.Ghost, Icons.Delete, Nothing, AppButtonSize.Sm)
        btnUndo.SurfaceColor = CardBg : btnClear.SurfaceColor = CardBg
        Dim btnSave As AppButton = AppButton.Create("Save signature", ButtonVariant.Primary, Icons.Save)
        btnSave.Enabled = False
        Dim lblState As New Label With {
            .Font = Theme.FontSmall, .AutoSize = True, .BackColor = Theme.Clear,
            .ForeColor = If(canSign, Theme.N500, Theme.WarningText),
            .Text = If(Not canSign, "Run migrations.sql section 31 in phpMyAdmin to turn signatures on.",
                    If(pad.HasInk, "Saved signature shown - sign over it or clear it to change it.", "No signature yet"))}

        Dim sync As Action =
            Sub()
                btnUndo.Enabled = canSign AndAlso pad.CanUndo
                btnClear.Enabled = canSign AndAlso pad.HasInk
            End Sub
        sync()
        AddHandler btnUndo.Click, Sub() pad.Undo()
        AddHandler btnClear.Click, Sub() pad.Clear()
        AddHandler pad.Changed,
            Sub()
                sync()
                If Not canSign Then Return
                btnSave.Enabled = True
                lblState.ForeColor = Theme.N500
                lblState.Text = If(pad.HasInk, "Unsaved changes", "Cleared - save to remove your signature")
            End Sub
        AddHandler btnSave.Click,
            Sub()
                Dim err As String = ReportSignatories.SaveMySignature(pad.ToPng())
                If err <> "" Then
                    AppModal.Show(err, "My Signature", MessageBoxButtons.OK, MessageBoxIcon.Error)
                    Return
                End If
                btnSave.Enabled = False
                lblState.Text = If(pad.HasInk, "Saved", "Signature removed")
                Toast.ShowToast(card, If(pad.HasInk, "Signature saved. Your reports will carry it.",
                                                     "Signature removed."), Tone.Success)
            End Sub

        card.Controls.AddRange({lblHint, btnUndo, btnClear, pad, btnSave, lblState})
        AddHandler card.Resize,
            Sub()
                Dim w As Integer = card.Width - 48
                If w < 100 Then Return
                Dim padW As Integer = Math.Min(480, w)
                lblHint.SetBounds(24, BodyTop - 4, w, TextRenderer.MeasureText(lblHint.Text, lblHint.Font, New Size(w, 0),
                                  TextFormatFlags.WordBreak).Height + 2)
                Dim y As Integer = lblHint.Bottom + 8
                btnClear.Location = New Point(24 + padW - btnClear.Width, y)
                btnUndo.Location = New Point(btnClear.Left - 4 - btnUndo.Width, y)
                y = btnClear.Bottom + 4
                pad.SetBounds(24, y, padW, pad.Height)
                y = pad.Bottom + 14
                btnSave.Location = New Point(24, y)
                lblState.Location = New Point(btnSave.Right + 14, y + (btnSave.Height - lblState.Height) \ 2)
                Dim needH As Integer = btnSave.Bottom + 22
                If card.Height <> needH Then card.Height = needH
            End Sub
        Return card
    End Function

    ' A rounded square with one icon in a tone's colours.
    Private Shared Function IconChip(glyph As String, tone As Tone, size As Integer) As Control
        Dim c = Global.PaintStore_POS.StatusBadge.Colors(tone)
        Dim p As New BufferedPanel With {.Size = New Size(size, size), .BackColor = Theme.Clear}
        AddHandler p.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Using br As New SolidBrush(c.bg)
                    e.Graphics.FillRoundedRectangle(br, New Rectangle(0, 0, size - 1, size - 1), Theme.RadiusMd)
                End Using
                TextRenderer.DrawText(e.Graphics, glyph, Icons.IconFont(CInt(size * 0.42)), New Rectangle(0, 0, size, size), c.text,
                                      TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End Sub
        Return p
    End Function

    ' One fact: icon chip, small caption, value. Warning tiles are amber.
    Private Shared Function FactTile(glyph As String, label As String, value As String, warn As Boolean) As Control
        Dim tile As New BufferedPanel With {.BackColor = Theme.Clear}
        AddHandler tile.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Using br As New SolidBrush(If(warn, Theme.WarningBg, Theme.N50))
                    e.Graphics.FillRoundedRectangle(br, New Rectangle(0, 0, tile.Width - 1, tile.Height - 1), Theme.RadiusMd)
                End Using
            End Sub
        Dim ic As Control = IconChip(If(warn, Icons.Warning, glyph), If(warn, Tone.Warning, Tone.Brand), 34)
        ic.Location = New Point(10, 10)
        Dim cap As New Label With {
            .Text = label.ToUpperInvariant(), .Font = Theme.Semibold(8), .ForeColor = FaintText,
            .AutoSize = True, .Location = New Point(54, 9), .BackColor = Theme.Clear
        }
        Dim val As New Label With {
            .Text = value, .Font = Theme.Semibold(10.5F), .ForeColor = If(warn, Theme.WarningText, MintDark),
            .AutoSize = False, .AutoEllipsis = True, .Height = 20, .Location = New Point(54, 26), .BackColor = Theme.Clear
        }
        tile.Controls.AddRange({ic, cap, val})
        AddHandler tile.Resize, Sub() val.Width = Math.Max(40, tile.Width - 64)
        Return tile
    End Function

    ' A small figure for the profile card.
    Private Shared Function StatTile(label As String, value As String) As Control
        Dim w As Integer = Math.Max(TextRenderer.MeasureText(value, Theme.Bold(13)).Width,
                                    TextRenderer.MeasureText(label, Theme.Regular(8.5F)).Width) + 24
        Dim tile As New BufferedPanel With {.Size = New Size(w, 56), .BackColor = Theme.Clear}
        AddHandler tile.Paint,
            Sub(s, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Using pen As New Pen(Theme.N150, 1)
                    e.Graphics.DrawRoundedRectangle(pen, New Rectangle(0, 0, tile.Width - 1, tile.Height - 1), Theme.RadiusMd)
                End Using
                TextRenderer.DrawText(e.Graphics, value, Theme.Bold(13), New Point(11, 7), MintDark)
                TextRenderer.DrawText(e.Graphics, label, Theme.Regular(8.5F), New Point(12, 33), FaintText)
            End Sub
        Return tile
    End Function

    Private Shared Function Ago(t As DateTime) As String
        Dim span As TimeSpan = DateTime.Now - t
        If span.TotalMinutes < 1 Then Return "Just now"
        If span.TotalMinutes < 60 Then Return Math.Floor(span.TotalMinutes).ToString("0") & " min ago"
        If span.TotalHours < 24 Then Return Math.Floor(span.TotalHours).ToString("0") & " hr ago"
        If span.TotalDays < 2 Then Return "Yesterday"
        If span.TotalDays < 7 Then Return Math.Floor(span.TotalDays).ToString("0") & " days ago"
        Return t.ToString("MMM d, yyyy")
    End Function

    ' =========================================================================
    '  MY ACTIVITY - this user's own trail only
    ' =========================================================================
    Private Shared Sub BuildActivityTab()
        Dim rows As New List(Of (at As DateTime, action As String, details As String))
        Dim loadErr As String = ""
        Try
            Dim fromDate As DateTime? = Nothing
            Select Case _activityRange
                Case 0 : fromDate = DateTime.Today
                Case 1 : fromDate = DateTime.Today.AddDays(-6)
                Case 2 : fromDate = DateTime.Today.AddDays(-29)
            End Select
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT created_at, action, details FROM activity_logs " &
                    "WHERE user_id = @uid" & If(fromDate.HasValue, " AND created_at >= @from", "") &
                    " ORDER BY created_at DESC, log_id DESC LIMIT 500", conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    If fromDate.HasValue Then cmd.Parameters.AddWithValue("@from", fromDate.Value)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            rows.Add((Convert.ToDateTime(rdr("created_at")),
                                      rdr("action").ToString(),
                                      If(IsDBNull(rdr("details")), "", rdr("details").ToString())))
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            loadErr = "Could not load your activity: " & ErrorLog.ForUser(ex)
        End Try

        ' A card filling the tab: header (with the range chips on the right),
        ' then a scrolling timeline grouped by day.
        Dim wrap As New Panel With {.Dock = DockStyle.Fill, .BackColor = MintBg,
                                    .Padding = New Padding(SIDE_PAD, 4, SIDE_PAD, SIDE_PAD)}
        Dim card As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = MintBg,
                                            .Padding = New Padding(PanelRenderer.ContentInset)}
        AddHandler card.Paint, Sub(sn, e) PanelRenderer.Draw(CType(sn, Panel), e, True)
        wrap.Controls.Add(card)

        Dim chips As New FilterTabs(ActivityRanges, _activityRange)
        chips.Width = chips.NeededWidth
        AddHandler chips.SelectedChanged,
            Sub(sender As Object, i As Integer)
                _activityRange = i
                ShowTab(SettingsTab.Activity)
            End Sub
        Dim period As String = ActivityRanges(_activityRange).ToLowerInvariant()
        Dim summary As String =
            If(loadErr <> "", "Could not load",
               rows.Count.ToString("N0") & If(rows.Count = 1, " entry", " entries") &
               If(rows.Count >= 500, " (latest 500)", "") &
               If(_activityRange = 0, " today", If(_activityRange = 3, " in all", " in the " & period)))
        Dim header As Panel = CardHeader.Create("My activity", Icons.History, summary,
                                                reserveRight:=chips.Width + Theme.S4)
        header.Controls.Add(chips)
        AddHandler header.Resize,
            Sub()
                chips.Location = New Point(header.Width - chips.Width - Theme.S4, (header.Height - chips.Height) \ 2)
            End Sub

        Dim list As FlowLayoutPanel = NewRowList(card)
        list.Padding = New Padding(Theme.S2, Theme.S2, 0, Theme.S3)
        card.Controls.Add(header)
        header.SendToBack()
        If loadErr <> "" Then
            list.Controls.Add(EmptyRow(loadErr))
        ElseIf rows.Count = 0 Then
            Dim empty As Panel = PageKit.EmptyHost("Nothing recorded yet. Sign-ins, sales and changes you make show up here.",
                                                   Icons.History)
            empty.Dock = DockStyle.None
            empty.Height = 220
            list.Controls.Add(empty)
        Else
            ' Group by day, so each row knows if it is the first / last of its day
            ' (the timeline rail stops at the ends of a day).
            Dim days = rows.GroupBy(Function(r) r.at.Date).ToList()
            For Each d In days
                Dim items = d.ToList()
                list.Controls.Add(DayHeader(d.Key, items.Count))
                For k As Integer = 0 To items.Count - 1
                    list.Controls.Add(ActivityRow(items(k).at, items(k).action, items(k).details,
                                                  k = 0, k = items.Count - 1))
                Next
            Next
        End If
        _host.Controls.Add(wrap)
    End Sub

    ' "Today · Thu, Dec 17" on the left, the day's count on the right.
    Private Shared Function DayHeader(d As Date, count As Integer) As Control
        Dim caption As String =
            If(d = DateTime.Today, "Today",
               If(d = DateTime.Today.AddDays(-1), "Yesterday", d.ToString("dddd")))
        Dim dateText As String = d.ToString("MMM d, yyyy")
        Dim p As New BufferedPanel With {.Height = 40, .Margin = New Padding(0), .BackColor = Theme.Clear}
        AddHandler p.Paint,
            Sub(sn, e)
                Dim g = e.Graphics
                Dim f As Font = Theme.FontBodyStrong
                Dim w1 As Integer = TextRenderer.MeasureText(caption, f, Size.Empty, TextFormatFlags.NoPadding).Width
                Dim r As New Rectangle(14, 14, p.Width - 28, 22)
                TextRenderer.DrawText(g, caption, f, r, Theme.N900, TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPadding)
                TextRenderer.DrawText(g, "  " & ChrW(183) & "  " & dateText, Theme.FontBody,
                                      New Rectangle(r.X + w1, r.Y, r.Width - w1, r.Height), Theme.N500,
                                      TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPadding)
                TextRenderer.DrawText(g, count & If(count = 1, " entry", " entries"), Theme.FontBody, r, Theme.N400,
                                      TextFormatFlags.Right Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPadding)
            End Sub
        AddHandler p.Resize, Sub() p.Invalidate()
        Return p
    End Function

    ' One entry on the day's timeline: time, a dot on the rail coloured by
    ' kind (routine / change / needs attention, the Activity Log's own
    ' grouping), the action in plain words and its details under it.
    Private Shared Function ActivityRow(at As DateTime, rawAction As String, details As String,
                                        firstOfDay As Boolean, lastOfDay As Boolean) As Control
        Dim kind = AdminActivityLogPanelBuilder.KindOf(rawAction)
        Dim dot As Color = If(kind = AdminActivityLogPanelBuilder.ActionKind.Alert, Theme.Danger,
                              If(kind = AdminActivityLogPanelBuilder.ActionKind.Change, Theme.Info, Theme.Primary))
        Dim actionText As String = AdminActivityLogPanelBuilder.FriendlyAction(rawAction)
        Dim det As String = If(details, "").Trim()
        Dim p As New BufferedPanel With {.Height = If(det = "", 44, 56), .Margin = New Padding(0), .BackColor = Theme.Clear}
        Dim hover As Boolean = False
        Const railX As Integer = 104
        AddHandler p.Paint,
            Sub(sn, e)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                If hover Then
                    Using br As New SolidBrush(Theme.RowHover)
                        g.FillRoundedRectangle(br, New Rectangle(railX + 14, 2, p.Width - railX - 22, p.Height - 4), Theme.RadiusMd)
                    End Using
                End If
                Dim cy As Integer = If(det = "", p.Height \ 2, 20)
                ' Rail: through the row, stopping at the day's first / last dot.
                Using pen As New Pen(Theme.N150, 2.0F)
                    g.DrawLine(pen, railX, If(firstOfDay, cy, 0), railX, If(lastOfDay, cy, p.Height))
                End Using
                Using ring As New SolidBrush(CardBg)
                    g.FillEllipse(ring, railX - 7, cy - 7, 14, 14)
                End Using
                Using br As New SolidBrush(dot)
                    g.FillEllipse(br, railX - 4.5F, cy - 4.5F, 9.0F, 9.0F)
                End Using
                TextRenderer.DrawText(g, at.ToString("h:mm tt"), Theme.FontSmall,
                                      New Rectangle(0, cy - 10, railX - 16, 20), Theme.N500,
                                      TextFormatFlags.Right Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPadding)
                Dim tx As Integer = railX + 24
                TextRenderer.DrawText(g, actionText, Theme.FontBodyStrong,
                                      New Rectangle(tx, cy - 10, p.Width - tx - 16, 20),
                                      If(kind = AdminActivityLogPanelBuilder.ActionKind.Alert, Theme.DangerText, Theme.N900),
                                      TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or TextFormatFlags.EndEllipsis Or
                                      TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine)
                If det <> "" Then
                    TextRenderer.DrawText(g, det, Theme.FontSmall, New Rectangle(tx, cy + 10, p.Width - tx - 16, 18), Theme.N500,
                                          TextFormatFlags.Left Or TextFormatFlags.Top Or TextFormatFlags.EndEllipsis Or
                                          TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine)
                End If
            End Sub
        AddHandler p.MouseEnter,
            Sub()
                hover = True
                p.Invalidate()
            End Sub
        AddHandler p.MouseLeave,
            Sub()
                hover = False
                p.Invalidate()
            End Sub
        AddHandler p.Resize, Sub() p.Invalidate()
        If det <> "" Then
            Dim tips As New ToolTip()
            tips.SetToolTip(p, det)
            AddHandler p.Disposed, Sub() tips.Dispose()
        End If
        Return p
    End Function

    ' =========================================================================
    '  PAYMENT METHODS (cashier) - view, and request an add or a removal.
    '  The admin approves or rejects in Settings > Payment Requests.
    ' =========================================================================
    Private Shared Sub BuildPaymentsTab()
        Dim canRequest As Boolean = PaymentRequests.HasTable()
        Dim scroll As Panel = NewScrollHost()

        ' ── My Requests (added first: Dock=Top stacks in reverse) ──
        Dim mine As List(Of PaymentRequests.Request) = If(canRequest,
            PaymentRequests.ListMine(Session.CurrentUserId), New List(Of PaymentRequests.Request))
        Dim reqRows As New List(Of Control)
        If mine.Count = 0 Then
            reqRows.Add(EmptyRow("You have not made any requests."))
        End If
        For Each r In mine
            Dim status As String = r.Status.ToUpperInvariant()
            Dim third As String
            Select Case r.Status
                Case "Approved" : third = "Approved by " & r.ReviewedBy & ":  " & r.Outcome
                Case "Rejected" : third = "Rejected by " & r.ReviewedBy & ":  " & r.RejectReason
                Case Else : third = "Waiting for the administrator."
            End Select
            reqRows.Add(ThreeLineRow(r.Headline,
                "Your reason: " & r.Reason & "   -   " & r.RequestedAt.ToString("MMM d, yyyy  h:mm tt"),
                third, StatusBadge(r.Status), Nothing))
        Next
        Dim reqCard As Panel = ListCard("My requests",
            "What you asked for, and the administrator's answer.", reqRows, Nothing, Icons.Checklist)

        ' ── Methods ──
        Dim pendingRemoval As HashSet(Of Integer) = PaymentRequests.PendingRemovalIds()
        Dim methodRows As New List(Of Control)
        Dim methods = PaymentMethods.LoadAll(activeOnly:=True)
        If methods.Count = 0 Then methodRows.Add(EmptyRow("No payment methods are set up."))
        For Each m In methods
            Dim meth As PaymentMethods.Method = m
            Dim sub_ As String = PaymentMethods.TypeDescription(m.Type)
            If m.Note.Trim() <> "" Then sub_ &= "   -   " & m.Note.Trim()
            Dim btns As Button() = Nothing
            If canRequest Then
                If pendingRemoval.Contains(m.MethodId) Then
                    Dim waiting As AppButton = MakeButton("Removal requested", False, 150)
                    waiting.ButtonSize = AppButtonSize.Sm
                    waiting.Enabled = False
                    btns = {waiting}
                Else
                    Dim b As AppButton = MakeButton("Request removal", False, 130, danger:=True)
                    b.ButtonSize = AppButtonSize.Sm
                    AddHandler b.Click, Sub() RequestRemoval(meth)
                    btns = {b}
                End If
            End If
            methodRows.Add(TwoLineRow(m.Name, sub_, btns))
        Next
        Dim btnNew As Button = Nothing
        If canRequest Then
            Dim nb As AppButton = AppButton.Create("Request new method", ButtonVariant.Primary, Icons.Add, Nothing, AppButtonSize.Sm)
            btnNew = nb
            AddHandler btnNew.Click, Sub() RequestNewMethod()
        End If
        Dim methodCard As Panel = ListCard("Payment methods",
            If(canRequest, "What the till accepts. To add or remove one, send a request to the administrator.",
                           "What the till accepts. Only the administrator can add or change these."),
            methodRows, btnNew, Icons.Card)

        scroll.Controls.Add(Spacer())
        If canRequest Then
            scroll.Controls.Add(reqCard)
            scroll.Controls.Add(Spacer())
        End If
        scroll.Controls.Add(methodCard)
        _host.Controls.Add(scroll)
    End Sub

    Private Shared Sub RequestNewMethod()
        Dim r As PaymentMethodModal.Result = PaymentMethodModal.Prompt(
            isEdit:=False, showTypeActive:=PaymentMethods.HasBehaviourColumns(), seed:=Nothing, forRequest:=True)
        If r Is Nothing Then Return
        Dim err As String = PaymentRequests.SubmitAdd(r.Name, r.Type, r.Note, r.Reason)
        If err <> "" Then
            AppModal.Show(err, "Request New Method", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Else
            AppModal.Show("Your request for """ & r.Name & """ was sent to the administrator." & vbCrLf &
                          "You will see the answer under My Requests.", "Request Sent",
                          MessageBoxButtons.OK, MessageBoxIcon.Information)
        End If
        ShowTab(SettingsTab.Payments)
    End Sub

    Private Shared Sub RequestRemoval(m As PaymentMethods.Method)
        Dim reason As String = AppModal.Prompt(
            "Why should """ & m.Name & """ be removed from the till?" & vbCrLf &
            "The administrator reads this before deciding.", "Request Removal", "")
        If reason Is Nothing Then Return
        If reason.Trim() = "" Then
            AppModal.Show("A reason is required.", "Request Removal", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        Dim err As String = PaymentRequests.SubmitRemove(m.MethodId, m.Name, reason)
        If err <> "" Then
            AppModal.Show(err, "Request Removal", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Else
            AppModal.Show("Your request to remove """ & m.Name & """ was sent to the administrator.",
                          "Request Sent", MessageBoxButtons.OK, MessageBoxIcon.Information)
        End If
        ShowTab(SettingsTab.Payments)
    End Sub

    ' =========================================================================
    '  PAYMENT REQUESTS (admin) - approve, or reject with a reason
    ' =========================================================================
    Private Shared Sub BuildPayRequestsTab()
        Dim scroll As Panel = NewScrollHost()
        Dim pending As List(Of PaymentRequests.Request)
        Dim decided As List(Of PaymentRequests.Request)
        Try
            pending = PaymentRequests.ListPending()
            decided = PaymentRequests.ListDecided()
        Catch ex As Exception
            AppModal.Show("Could not load payment requests: " & ErrorLog.ForUser(ex), "Payment Requests",
                          MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End Try

        Dim histRows As New List(Of Control)
        If decided.Count = 0 Then histRows.Add(EmptyRow("No decisions yet."))
        For Each r In decided
            histRows.Add(ThreeLineRow(r.Headline,
                "Asked by " & r.RequestedBy & ":  " & r.Reason,
                r.Status & " by " & r.ReviewedBy & "  " & r.ReviewedAt.ToString("MMM d, h:mm tt") & "  -  " &
                If(r.Status = "Rejected", r.RejectReason, r.Outcome),
                StatusBadge(r.Status), Nothing))
        Next
        Dim histCard As Panel = ListCard("Decided", "The last 50 requests you or another admin answered.", histRows, Nothing,
                                         Icons.History)

        Dim pendRows As New List(Of Control)
        If pending.Count = 0 Then pendRows.Add(EmptyRow("Nothing waiting. Cashiers' requests will appear here."))
        For Each r In pending
            Dim req As PaymentRequests.Request = r
            Dim btnOk As AppButton = MakeButton("Approve", True, 90)
            Dim btnNo As AppButton = MakeButton("Reject", False, 80, danger:=True)
            btnOk.Glyph = Icons.Check : btnNo.Glyph = Icons.Close
            btnOk.Width = btnOk.PreferredWidth() : btnNo.Width = btnNo.PreferredWidth()
            AddHandler btnOk.Click, Sub() ApproveRequest(req)
            AddHandler btnNo.Click, Sub() RejectRequest(req)
            Dim detail As String = "Asked by " & req.RequestedBy & "  -  " & req.RequestedAt.ToString("MMM d, yyyy  h:mm tt")
            If req.Action = "Add" Then
                detail &= "  -  " & PaymentMethods.TypeDescription(req.Type)
                If req.Note <> "" Then detail &= "  -  note: " & req.Note
            End If
            pendRows.Add(ThreeLineRow(req.Headline, detail, "Why: " & req.Reason,
                                      StatusBadge("Pending"), {btnOk, btnNo}))
        Next
        Dim pendCard As Panel = ListCard("Waiting for you",
            "Approve makes the change straight away. Reject needs a reason - the cashier sees it.", pendRows, Nothing,
            Icons.Bell)

        scroll.Controls.Add(Spacer())
        scroll.Controls.Add(histCard)
        scroll.Controls.Add(Spacer())
        scroll.Controls.Add(pendCard)
        _host.Controls.Add(scroll)
    End Sub

    Private Shared Sub ApproveRequest(req As PaymentRequests.Request)
        If AppModal.Show("Approve:  " & req.Headline.Replace("  ", " ") & "?" & vbCrLf & vbCrLf &
                         "Requested by " & req.RequestedBy & vbCrLf & "Why: " & req.Reason,
                         "Approve Request", MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then
            Return
        End If
        Dim outcome As String = ""
        Dim err As String = PaymentRequests.Approve(req, outcome)
        If err <> "" Then
            AppModal.Show(err, "Approve Request", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Else
            AppModal.Show("Approved. " & outcome, "Request Approved", MessageBoxButtons.OK, MessageBoxIcon.Information)
        End If
        Render()
        ShowTab(SettingsTab.PayRequests)
    End Sub

    Private Shared Sub RejectRequest(req As PaymentRequests.Request)
        Dim reason As String = AppModal.Prompt(
            "Why is """ & req.Headline.Replace("  ", " ") & """ rejected?" & vbCrLf &
            req.RequestedBy & " will see this reason.", "Reject Request", "")
        If reason Is Nothing Then Return
        Dim err As String = PaymentRequests.Reject(req, reason)
        If err <> "" Then
            AppModal.Show(err, "Reject Request", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        Render()
        ShowTab(SettingsTab.PayRequests)
    End Sub

    Private Shared Function StatusBadge(status As String) As Label
        Dim fore As Color, back As Color
        Select Case status
            Case "Approved" : fore = Theme.Brand700 : back = Theme.SuccessBg
            Case "Rejected" : fore = Theme.DangerText : back = Theme.DangerBg
            Case Else : fore = Theme.WarningText : back = Theme.WarningBg
        End Select
        Return New Label With {
            .Text = status, .Font = Theme.Bold(8.5F), .ForeColor = fore,
            .BackColor = back, .AutoSize = True, .Padding = New Padding(8, 3, 8, 3)}
    End Function

    ' =========================================================================
    '  DATABASE BACKUP
    '  The backups in the folder show as files, like the Windows file window:
    '  click one, then Restore. Browse opens the real Windows window for a file
    '  kept elsewhere (a USB drive). Inventory needs an Admin's password to
    '  restore (owner's revision, Dec 2026).
    ' =========================================================================
    Private Shared Sub BuildBackupTab()
        Dim card As Panel = NewCard("Database backup", 0, Icons.Sync,
                                    "A full copy of the database you can restore later.")
        Dim bt As Integer = BodyTop - 4
        Dim wrap As Panel = FillCardWrap(card, topBand:=152)

        Dim lblInfo As New Label With {
            .Text = If(Backup.ToolsAvailable(),
                       "A backup is a full copy of the database (.sql file). Keep copies on a USB " &
                       "drive or another computer, not only on this PC.",
                       Backup.ServerOnlyMessage & " Sign in there to back up or restore.") & vbCrLf &
                    "Restoring replaces ALL current data with the backup. A safety copy of the " &
                    "current data is made first." &
                    If(IsAdmin, "", " An Admin must approve it."),
            .Font = Theme.FontBody, .ForeColor = Theme.N600, .AutoSize = False,
            .Location = New Point(24, bt), .Size = New Size(800, 44), .BackColor = Theme.Clear}
        Dim lblFolder As New Label With {
            .Text = "Folder:  " & _backupFolder, .Font = Theme.FontBodyStrong,
            .ForeColor = Theme.N800, .AutoSize = False, .AutoEllipsis = True, .UseMnemonic = False,
            .Location = New Point(24, bt + 60), .Size = New Size(500, 22), .BackColor = Theme.Clear}
        Tips.Set(lblFolder, _backupFolder)

        Dim btnNow As AppButton = MakeButton("Back up now", True, 120)
        btnNow.Glyph = Icons.Save
        btnNow.Width = Math.Max(120, btnNow.PreferredWidth())
        Dim btnRestore As AppButton = MakeButton("Restore", False, 110)
        btnRestore.Glyph = Icons.History
        btnRestore.Width = Math.Max(110, btnRestore.PreferredWidth())
        btnRestore.Enabled = False
        Dim btnBrowse As AppButton = MakeButton("Browse...", False, 100)
        btnBrowse.Glyph = Icons.Search
        btnBrowse.Width = Math.Max(100, btnBrowse.PreferredWidth())
        Tips.Set(btnBrowse, "Find a backup file in another folder or on a USB drive")
        Dim btnFolder As AppButton = MakeButton("Change folder", False, 130)
        btnFolder.Glyph = Icons.Folder
        btnFolder.Width = Math.Max(130, btnFolder.PreferredWidth())
        btnFolder.Visible = IsAdmin

        Dim search As New AppTextBox With {
            .Glyph = Icons.Search, .Placeholder = "Search name or date", .Width = 260, .Location = New Point(21, bt + 102)}
        Dim lblPicked As New Label With {
            .Font = Theme.FontBody, .ForeColor = SubText, .AutoSize = False, .AutoEllipsis = True, .UseMnemonic = False,
            .TextAlign = ContentAlignment.MiddleRight, .Height = Theme.ControlH, .BackColor = Theme.Clear}

        Dim files As New FileTileView With {.Dock = DockStyle.Fill}
        files.SetEmptyText("No backups in this folder yet", "Press Back Up to make one, or Browse to find a file.")

        OnCard({btnNow, btnRestore, btnBrowse, btnFolder})
        ' On a white plate: AppTextBox paints its helper line in the colour of
        ' the panel behind it, which is the page colour under a card.
        Dim searchPlate As New Panel With {.BackColor = CardBg, .Location = search.Location, .Size = search.Size}
        search.Location = Point.Empty
        searchPlate.Controls.Add(search)
        card.Controls.AddRange({lblInfo, lblFolder, btnNow, btnRestore, btnBrowse, btnFolder, searchPlate, lblPicked, files})
        files.BringToFront()

        AddHandler card.Resize,
            Sub()
                lblInfo.Width = Math.Max(200, card.Width - 48)
                Dim x As Integer = card.Width - 24
                For Each b As AppButton In {btnNow, btnRestore, btnBrowse, btnFolder}
                    If b Is btnFolder AndAlso Not IsAdmin Then Continue For
                    x -= b.Width
                    b.Location = New Point(x, bt + 54)
                    x -= 8
                Next
                lblFolder.Width = Math.Max(120, x - 24)
                lblPicked.Location = New Point(searchPlate.Right + 16, searchPlate.Top)
                lblPicked.Width = Math.Max(60, card.Width - 24 - lblPicked.Left)
            End Sub

        Dim showPicked As Action =
            Sub()
                btnRestore.Enabled = files.Selected IsNot Nothing
                Tips.Set(btnRestore, If(files.Selected Is Nothing, "Click a backup file first", "Restore " & files.Selected.Name))
                lblPicked.Text = If(files.Selected IsNot Nothing, "Selected:  " & files.Selected.Name,
                                    files.ShownCount & If(files.ShownCount = 1, " backup", " backups") &
                                    If(files.ShownCount > 0, "  ·  click one to select it", ""))
            End Sub
        AddHandler files.SelectionChanged, Sub() showPicked()
        AddHandler files.FileActivated, Sub(f As FileInfo) DoRestore(f.FullName)
        AddHandler search.Field.TextChanged,
            Sub()
                files.SetFilter(search.Text)
                showPicked()
            End Sub

        AddHandler btnNow.Click,
            Sub()
                Dim err As String = ""
                Dim path As String = WithWait(Function() Backup.Create(_backupFolder, err))
                If err <> "" Then
                    AppModal.Show(err, "Backup", MessageBoxButtons.OK,
                                  If(err = Backup.ServerOnlyMessage, MessageBoxIcon.Information, MessageBoxIcon.Error))
                    Return
                End If
                ' The new file appears selected, so it is easy to spot.
                search.Text = ""
                files.SetFiles(Backup.ListBackups(_backupFolder))
                files.SelectPath(path)
                showPicked()
                Toast.Success(_container, "Backup saved: " & IO.Path.GetFileName(path))
            End Sub
        AddHandler btnFolder.Click,
            Sub()
                Using dlg As New FolderBrowserDialog With {
                        .Description = "Choose where backups are saved", .SelectedPath = _backupFolder}
                    If dlg.ShowDialog() = DialogResult.OK Then
                        _backupFolder = dlg.SelectedPath
                        ShowTab(SettingsTab.Backup)
                    End If
                End Using
            End Sub
        AddHandler btnRestore.Click, Sub() If files.Selected IsNot Nothing Then DoRestore(files.Selected.FullName)
        AddHandler btnBrowse.Click,
            Sub()
                Using dlg As New OpenFileDialog With {
                        .Filter = "SQL backup (*.sql)|*.sql",
                        .InitialDirectory = If(Directory.Exists(_backupFolder), _backupFolder, ""),
                        .Title = "Choose a backup to restore", .RestoreDirectory = True}
                    If dlg.ShowDialog() = DialogResult.OK Then DoRestore(dlg.FileName)
                End Using
            End Sub

        Try
            files.SetFiles(Backup.ListBackups(_backupFolder))
        Catch ex As Exception
            ' E.g. the chosen USB drive was pulled out.
            ErrorLog.Write("Settings backup list", ex)
            files.SetEmptyText("This folder could not be opened", "Check the drive, or Browse to find a file.")
        End Try
        showPicked()
        _host.Controls.Add(wrap)
    End Sub

    Private Shared Sub DoRestore(file As String)
        If Not CanBackUp Then Return
        ' A client laptop has no mysql.exe: say so before any confirm or approval.
        If Not Backup.ToolsAvailable() Then
            AppModal.Show(Backup.RestoreServerOnlyMessage, "Restore Database", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        ' Say a wrong file is wrong before asking anyone to confirm or approve.
        Dim fileErr As String = WithWait(Function() Backup.CheckFile(file))
        If fileErr <> "" Then
            AppModal.Show(fileErr, "Restore Database", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        If Not AppModal.Confirm("Restore the database from:" & vbCrLf & Path.GetFileName(file) & vbCrLf & vbCrLf &
                                "ALL current data (sales, stock, users...) will be replaced by this backup. " &
                                "Anything recorded after it was made will be lost." & vbCrLf & vbCrLf &
                                "A safety copy of the current data is made first. Continue?",
                                "Restore Database", "Restore", True, "Cancel") Then
            Return
        End If

        Dim approval As AdminApprovalModal.Result = Nothing
        If IsAdmin Then
            Dim typed As String = AppModal.Prompt("Type RESTORE to confirm.", "Restore Database", "")
            If typed Is Nothing OrElse typed.Trim().ToUpperInvariant() <> "RESTORE" Then
                AppModal.Show("Restore cancelled. Nothing was changed.", "Restore Database",
                              MessageBoxButtons.OK, MessageBoxIcon.Information)
                Return
            End If
        Else
            approval = AdminApprovalModal.Show("Admin Approval",
                "An Admin must approve restoring " & Path.GetFileName(file) & ". It replaces all current data.", "Restore")
            If approval Is Nothing Then Return
        End If

        Dim safety As String = ""
        Dim err As String = WithWait(Function() Backup.RestoreFrom(file, safety, approval))
        If err <> "" Then
            AppModal.Show(err & If(safety <> "", vbCrLf & vbCrLf & "Safety copy: " & safety, ""),
                          "Restore Failed", MessageBoxButtons.OK, MessageBoxIcon.Error)
        Else
            AppModal.Show("The database was restored." & vbCrLf & vbCrLf &
                          "Safety copy of the data before the restore:" & vbCrLf & safety & vbCrLf & vbCrLf &
                          "Log out and back in on every computer so they reload the data.",
                          "Restore Complete", MessageBoxButtons.OK, MessageBoxIcon.Information)
        End If
        ShowTab(SettingsTab.Backup)
    End Sub

    ' =========================================================================
    '  RECYCLE BIN (admin)
    ' =========================================================================
    Private Shared Sub BuildRecycleTab()
        Dim card As Panel = NewCard("Recycle bin", 0, Icons.Delete,
                                    "Everything deleted in the system lands here first. Restore puts it back.")
        Dim wrap As Panel = FillCardWrap(card)

        Dim list As FlowLayoutPanel = NewRowList(card)
        If Not Archive.HasArchiveTable() Then
            list.Controls.Add(EmptyRow("The Recycle Bin is not set up yet. Run migrations.sql section 18."))
            _host.Controls.Add(wrap)
            Return
        End If

        Dim items As List(Of Archive.Entry)
        Try
            items = Archive.ListArchived()
        Catch ex As Exception
            list.Controls.Add(EmptyRow("Could not load the Recycle Bin: " & ErrorLog.ForUser(ex)))
            _host.Controls.Add(wrap)
            Return
        End Try

        If items.Count = 0 Then
            Dim empty As Panel = PageKit.EmptyHost("The Recycle Bin is empty. Deleted products, suppliers, users and more wait here until you restore or remove them.",
                                                   Icons.Delete)
            empty.Dock = DockStyle.None
            empty.Height = 240
            list.Controls.Add(empty)
        End If
        For Each it In items
            Dim entry As Archive.Entry = it
            Dim btnRestore As AppButton = MakeButton("Restore", False, 90)
            Dim btnPurge As AppButton = MakeButton("Delete forever", False, 120, danger:=True)
            btnRestore.Glyph = Icons.History : btnPurge.Glyph = Icons.Delete
            btnRestore.ButtonSize = AppButtonSize.Sm : btnPurge.ButtonSize = AppButtonSize.Sm
            btnRestore.Width = btnRestore.PreferredWidth() : btnPurge.Width = btnPurge.PreferredWidth()
            AddHandler btnRestore.Click,
                Sub()
                    Dim err As String = Archive.Restore(entry.ArchiveId)
                    If err <> "" Then
                        AppModal.Show(err, "Restore", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                    Else
                        AppModal.Show(Archive.KindName(entry.SourceTable) & " """ & entry.Label &
                                      """ was restored.", "Restored",
                                      MessageBoxButtons.OK, MessageBoxIcon.Information)
                    End If
                    ShowTab(SettingsTab.RecycleBin)
                End Sub
            AddHandler btnPurge.Click,
                Sub()
                    If Not AppModal.Confirm("Delete """ & entry.Label & """ forever?" & vbCrLf & vbCrLf &
                                            "It can no longer be restored after this.",
                                            "Delete Forever", "Delete forever", True, "Cancel") Then Return
                    Dim err As String = Archive.Purge(entry.ArchiveId)
                    If err <> "" Then AppModal.Show(err, "Delete Forever", MessageBoxButtons.OK, MessageBoxIcon.Error)
                    ShowTab(SettingsTab.RecycleBin)
                End Sub
            list.Controls.Add(TwoLineRow(
                Archive.KindName(entry.SourceTable) & ":  " & entry.Label,
                "Deleted by " & entry.DeletedBy & "  -  " & entry.DeletedAt.ToString("MMM d, yyyy  h:mm tt"),
                {btnRestore, btnPurge}))
        Next
        _host.Controls.Add(wrap)
    End Sub

    ' =========================================================================
    '  REPORT SIGNATORIES (accountant, admin) - the names in the signature
    '  block at the foot of every printed and PDF report.
    ' =========================================================================
    Private Shared Sub BuildSignatoriesTab()
        Dim scroll As Panel = NewScrollHost()
        Dim ready As Boolean = ReportSignatories.HasColumns()
        Dim canSign As Boolean = ready AndAlso SharedImages.HasTable()
        Dim s As ReportSignatories.Settings = ReportSignatories.Load()
        Dim isAcct As Boolean = ReportSignatories.IsAccountantReport()
        Dim myPng As Byte() = ReportSignatories.LoadSignature(ReportSignatories.UserSigKey(Session.CurrentUserId))

        ' ── Signers card ────────────────────────────────────────────────────
        Dim card As BufferedPanel = ModernCard()
        card.Controls.Add(CardHeader.Create("Report signatories", Icons.Edit,
                                            "Names and signatures printed at the foot of every report."))
        Dim inset As Integer = PanelRenderer.ContentInset
        Dim pad As Integer = inset + Theme.S5

        Dim lblIntro As New Label With {
            .Text = "Leave a name blank to sign that line by hand on paper. Draw a signature and it prints " &
                    "above the name on every report you print or save as PDF.",
            .Font = Theme.FontBody, .ForeColor = Theme.N600, .AutoSize = False, .BackColor = Theme.Clear}
        Dim prepared As Control = InfoStrip(Icons.Contact,
            If(isAcct, "Prepared by is left off your reports: your name prints in the Generated ... by line at the foot of each page.",
               "Prepared by is whoever makes the report, with the signature from their My Account tab: now " &
               Session.CurrentFullName & " (" & ReportSignatories.PositionTitle(Session.CurrentRole) & ")."))

        Dim secChecked = SignerSection("Verified by", "Not printed on Inventory reports.", s.CheckedName, s.CheckedPosition,
                                       "e.g. Accountant", s.CheckedSignature, ready, canSign)
        Dim secApproved = SignerSection("Approved by", "", s.ApprovedName, s.ApprovedPosition,
                                        "e.g. Owner", s.ApprovedSignature, ready, canSign)

        Dim lblState As New Label With {
            .Font = Theme.FontSmall, .ForeColor = Theme.N500, .AutoSize = True, .BackColor = Theme.Clear,
            .Text = If(Not ready, "Not set up in the database yet - run migrations.sql section 20 in phpMyAdmin.",
                    If(Not canSign, "Drawn signatures need migrations.sql section 31; names can be saved now.", ""))}
        If Not ready OrElse Not canSign Then lblState.ForeColor = Theme.WarningText
        Dim btnSave As AppButton = AppButton.Create("Save signatories", ButtonVariant.Primary, Icons.Save)
        btnSave.Enabled = ready

        card.Controls.AddRange({lblIntro, prepared, secChecked.Panel, secApproved.Panel, lblState, btnSave})

        ' ── Live preview card ───────────────────────────────────────────────
        Dim prevCard As BufferedPanel = ModernCard()
        prevCard.Controls.Add(CardHeader.Create("How it prints", Icons.Print,
            If(isAcct, "Your reports carry Verified by and Approved by.",
                       "Inventory reports leave out Verified by; Accountant reports leave out Prepared by.")))
        Dim paper As New BufferedPanel With {.BackColor = CardBg}
        AddHandler paper.Paint,
            Sub(sn, e)
                Dim signers As New List(Of ReportSignatories.Signer)
                If Not isAcct Then
                    signers.Add(New ReportSignatories.Signer With {.Caption = "Prepared by",
                        .Name = If(Session.CurrentFullName, ""), .Position = ReportSignatories.PositionTitle(Session.CurrentRole),
                        .Signature = ReportSignatories.ToImage(myPng)})
                End If
                signers.Add(secChecked.Current("Verified by"))
                signers.Add(secApproved.Current("Approved by"))
                PaintSignaturePreview(e.Graphics, paper.ClientRectangle, signers)
                For Each sg In signers
                    If sg.Signature IsNot Nothing Then sg.Signature.Dispose()
                Next
            End Sub
        prevCard.Controls.Add(paper)

        Dim dirty As Boolean = False
        Dim markDirty As Action =
            Sub()
                paper.Invalidate()
                If dirty OrElse Not ready Then Return
                dirty = True
                lblState.ForeColor = Theme.N500
                lblState.Text = "Unsaved changes"
            End Sub
        secChecked.OnChange = markDirty
        secApproved.OnChange = markDirty

        Dim hdrH As Integer = CardHeader.Height
        Dim doLayout As Action =
            Sub()
                Dim w As Integer = card.Width
                If w < 200 Then Return
                Dim full As Integer = w - pad * 2
                Dim y As Integer = inset + hdrH + Theme.S4
                lblIntro.SetBounds(pad, y, full, TextRenderer.MeasureText(lblIntro.Text, lblIntro.Font,
                                   New Size(full, 0), TextFormatFlags.WordBreak).Height + 2)
                y = lblIntro.Bottom + Theme.S3
                prepared.SetBounds(pad, y, full, 40)
                y = prepared.Bottom + Theme.S4
                Dim gap As Integer = Theme.S4
                Dim colW As Integer = (full - gap) \ 2
                secChecked.Panel.SetBounds(pad, y, colW, secChecked.Panel.Height)
                secApproved.Panel.SetBounds(pad + colW + gap, y, full - colW - gap, secApproved.Panel.Height)
                y = Math.Max(secChecked.Panel.Bottom, secApproved.Panel.Bottom) + Theme.S4
                btnSave.Location = New Point(w - pad - btnSave.Width, y)
                lblState.Location = New Point(pad, y + (btnSave.Height - lblState.Height) \ 2)
                card.Height = btnSave.Bottom + Theme.S5 + inset

                paper.SetBounds(pad, inset + hdrH + Theme.S4, prevCard.Width - pad * 2, 150)
                prevCard.Height = paper.Bottom + Theme.S5 + inset
            End Sub
        AddHandler card.Resize, Sub() doLayout()
        AddHandler prevCard.Resize, Sub() doLayout()

        AddHandler btnSave.Click,
            Sub()
                Dim err As String = ReportSignatories.Save(New ReportSignatories.Settings With {
                    .CheckedName = secChecked.NameBox.Text,
                    .CheckedPosition = secChecked.PosBox.Text,
                    .ApprovedName = secApproved.NameBox.Text,
                    .ApprovedPosition = secApproved.PosBox.Text,
                    .CheckedSignature = If(canSign, secChecked.Pad.ToPng(), Nothing),
                    .ApprovedSignature = If(canSign, secApproved.Pad.ToPng(), Nothing)})
                If err <> "" Then
                    AppModal.Show(err, "Report Signatories", MessageBoxButtons.OK, MessageBoxIcon.Error)
                Else
                    Toast.ShowToast(card, "Saved. New reports will show these signatories.", Tone.Success)
                    dirty = False
                    lblState.Text = "Saved"
                End If
            End Sub

        ' Dock=Top stacks in reverse: the preview goes under the signers card.
        scroll.Controls.Add(prevCard)
        scroll.Controls.Add(Spacer())
        scroll.Controls.Add(card)
        _host.Controls.Add(scroll)
        doLayout()
    End Sub

    ' One signer: name, position and a signature pad, in a bordered section.
    Private Class SignerUI
        Public Panel As Panel
        Public NameBox As AppTextBox
        Public PosBox As AppTextBox
        Public Pad As SignaturePad
        Public OnChange As Action

        ' What the preview shows right now (the caller disposes Signature).
        Public Function Current(caption As String) As ReportSignatories.Signer
            Return New ReportSignatories.Signer With {
                .Caption = caption, .Name = NameBox.Text.Trim(), .Position = PosBox.Text.Trim(),
                .Signature = Pad.ToImage()}
        End Function
    End Class

    Private Shared Function SignerSection(title As String, note As String, name As String, position As String,
                                          posHint As String, signature As Byte(),
                                          ready As Boolean, canSign As Boolean) As SignerUI
        Dim ui As New SignerUI()
        Dim p As New BufferedPanel With {.BackColor = CardBg}
        AddHandler p.Paint,
            Sub(sn, e)
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Dim rc = p.ClientRectangle : rc.Inflate(-1, -1)
                Using pen As New Pen(Theme.N150, 1.0F)
                    e.Graphics.DrawRoundedRectangle(pen, rc, Theme.RadiusLg)
                End Using
            End Sub
        Dim lblTitle As New Label With {.Text = title, .Font = Theme.Semibold(11), .ForeColor = Theme.N900,
                                        .AutoSize = True, .BackColor = Theme.Clear}
        Dim lblNote As New Label With {.Text = note, .Font = Theme.FontSmall, .ForeColor = Theme.N500,
                                       .AutoSize = True, .BackColor = Theme.Clear}
        ui.NameBox = New AppTextBox With {.Label = "Name", .Placeholder = "Blank = sign by hand", .Text = name, .Enabled = ready}
        ui.NameBox.Field.MaxLength = 100
        ui.PosBox = New AppTextBox With {.Label = "Position", .Placeholder = posHint, .Text = position, .Enabled = ready}
        ui.PosBox.Field.MaxLength = 100
        Dim lblSig As New Label With {.Text = "Signature", .Font = Theme.FontBodyStrong, .ForeColor = Theme.N700,
                                      .AutoSize = True, .BackColor = Theme.Clear}
        ui.Pad = New SignaturePad With {.Height = 120, .Enabled = canSign}
        If Not canSign Then ui.Pad.Hint = "Signatures need database section 31"
        ui.Pad.LoadPng(signature)
        Dim btnUndo = AppButton.Create("Undo", ButtonVariant.Ghost, Icons.Back, Nothing, AppButtonSize.Sm)
        Dim btnClear = AppButton.Create("Clear", ButtonVariant.Ghost, Icons.Delete, Nothing, AppButtonSize.Sm)
        btnUndo.SurfaceColor = CardBg : btnClear.SurfaceColor = CardBg
        Dim syncButtons As Action =
            Sub()
                btnUndo.Enabled = canSign AndAlso ui.Pad.CanUndo
                btnClear.Enabled = canSign AndAlso ui.Pad.HasInk
            End Sub
        syncButtons()
        AddHandler btnUndo.Click, Sub() ui.Pad.Undo()
        AddHandler btnClear.Click, Sub() ui.Pad.Clear()
        AddHandler ui.Pad.Changed,
            Sub()
                syncButtons()
                If ui.OnChange IsNot Nothing Then ui.OnChange()
            End Sub
        AddHandler ui.NameBox.TextChanged, Sub() If ui.OnChange IsNot Nothing Then ui.OnChange()
        AddHandler ui.PosBox.TextChanged, Sub() If ui.OnChange IsNot Nothing Then ui.OnChange()

        p.Controls.AddRange({lblTitle, lblNote, ui.NameBox, ui.PosBox, lblSig, btnUndo, btnClear, ui.Pad})
        Const ip As Integer = 16
        Dim tbH As Integer = ui.NameBox.Height
        p.Height = ip + 24 + Theme.S3 + tbH + Theme.S3 + tbH + Theme.S4 + 28 + ui.Pad.Height + ip
        AddHandler p.Resize,
            Sub()
                Dim w As Integer = p.Width - ip * 2
                lblTitle.Location = New Point(ip, ip)
                lblNote.Location = New Point(lblTitle.Right + 8, ip + (lblTitle.Height - lblNote.Height) \ 2 + 1)
                Dim y As Integer = ip + 24 + Theme.S3
                ui.NameBox.SetBounds(ip, y, w, tbH)
                y += tbH + Theme.S3
                ui.PosBox.SetBounds(ip, y, w, tbH)
                y += tbH + Theme.S4
                btnClear.Location = New Point(p.Width - ip - btnClear.Width, y)
                btnUndo.Location = New Point(btnClear.Left - 4 - btnUndo.Width, y)
                lblSig.Location = New Point(ip, y + (btnClear.Height - lblSig.Height) \ 2)
                y += 28
                ui.Pad.SetBounds(ip, y, w, ui.Pad.Height)
            End Sub
        ui.Panel = p
        Return ui
    End Function

    ' The report's signature block, as ReportPrinter draws it, on a white strip.
    Private Shared Sub PaintSignaturePreview(g As Graphics, area As Rectangle, signers As List(Of ReportSignatories.Signer))
        g.SmoothingMode = SmoothingMode.AntiAlias
        g.Clear(CardBg)
        Dim rc = area : rc.Inflate(-1, -1)
        Using pen As New Pen(Theme.N150, 1.0F) With {.DashStyle = DashStyle.Dash}
            g.DrawRoundedRectangle(pen, rc, Theme.RadiusMd)
        End Using
        If signers.Count = 0 Then Return
        Dim left As Integer = area.X + 24, w As Integer = area.Width - 48
        Dim y As Integer = area.Y + 18
        Dim colW As Single = w / CSng(signers.Count)
        Dim fCap As Font = Theme.GetFont("Segoe UI", 9.0F, FontStyle.Italic)
        Dim fName As Font = Theme.GetFont("Segoe UI", 9.5F, FontStyle.Bold)
        Dim fPos As Font = Theme.GetFont("Segoe UI", 8.5F)
        Using ink As New SolidBrush(Theme.N900), muted As New SolidBrush(Theme.N500), rule As New Pen(Theme.N700, 1.0F)
            Dim center As New StringFormat With {.Alignment = StringAlignment.Center, .Trimming = StringTrimming.EllipsisCharacter,
                                                 .FormatFlags = StringFormatFlags.NoWrap}
            For i As Integer = 0 To signers.Count - 1
                Dim sg = signers(i)
                Dim x As Single = left + i * colW
                Dim lineL As Single = x + 8, lineR As Single = x + colW - 16
                Dim ruleY As Single = y + 74
                g.DrawString(sg.Caption & ":", fCap, muted, x, y)
                If sg.Signature IsNot Nothing Then
                    Dim box As New RectangleF(lineL + 6, y + 18, lineR - lineL - 12, 62)
                    Dim k As Single = Math.Min(1.0F, Math.Min(box.Width / sg.Signature.Width, box.Height / sg.Signature.Height))
                    Dim dw As Single = sg.Signature.Width * k, dh As Single = sg.Signature.Height * k
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic
                    g.DrawImage(sg.Signature, box.X + (box.Width - dw) / 2, box.Bottom - dh, dw, dh)
                End If
                g.DrawLine(rule, lineL, ruleY, lineR, ruleY)
                Dim nameBox As New RectangleF(lineL, ruleY + 4, lineR - lineL, 20)
                If sg.Name <> "" Then
                    g.DrawString(sg.Name, fName, ink, nameBox, center)
                ElseIf sg.Signature Is Nothing Then
                    g.DrawString("(sign by hand)", fPos, muted, nameBox, center)
                End If
                If sg.Position <> "" Then g.DrawString(sg.Position, fPos, muted, New RectangleF(lineL, ruleY + 24, lineR - lineL, 18), center)
            Next
        End Using
    End Sub

    ' A light grey strip with an icon and one line of text.
    Private Shared Function InfoStrip(glyph As String, text As String) As Control
        Dim p As New BufferedPanel With {.BackColor = CardBg, .Height = 40}
        AddHandler p.Paint,
            Sub(sn, e)
                Dim g = e.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim rc = p.ClientRectangle : rc.Inflate(-1, -1)
                Using br As New SolidBrush(Theme.N50)
                    g.FillRoundedRectangle(br, rc, Theme.RadiusMd)
                End Using
                Icons.Draw(g, glyph, New Rectangle(12, 0, 18, p.Height), Theme.N500, 14)
                TextRenderer.DrawText(g, text, Theme.FontBody, New Rectangle(38, 0, p.Width - 48, p.Height), Theme.N700,
                    TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or TextFormatFlags.EndEllipsis Or
                    TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine)
            End Sub
        AddHandler p.Resize, Sub() p.Invalidate()
        Return p
    End Function

    ' A modern card for the page: white rounded surface, contents 2px in so
    ' the border stays whole; a CardHeader docks at its top.
    Private Shared Function ModernCard() As BufferedPanel
        Dim card As New BufferedPanel With {.Dock = DockStyle.Top, .Height = 200, .BackColor = MintBg,
                                            .Padding = New Padding(PanelRenderer.ContentInset)}
        AddHandler card.Paint, Sub(sn, e) PanelRenderer.Draw(CType(sn, Panel), e, True)
        Return card
    End Function

    ' =========================================================================
    '  BUILDING BLOCKS
    ' =========================================================================
    Private Shared Function NewScrollHost() As Panel
        Return New Panel With {
            .Dock = DockStyle.Fill, .BackColor = MintBg, .AutoScroll = True,
            .Padding = New Padding(SIDE_PAD, 4, SIDE_PAD, SIDE_PAD)}
    End Function

    Private Shared Function Spacer() As Panel
        Return New Panel With {.Dock = DockStyle.Top, .Height = 16, .BackColor = MintBg}
    End Function

    ' A card with the standard CardHeader (icon chip, title, subtitle). Its
    ' body starts at BodyTop. height = 0 means the caller docks it to fill.
    ' The header is placed, not docked, so a fill card's Padding can reserve
    ' room under it for a list (FillCardWrap).
    Private Shared Function NewCard(title As String, height As Integer,
                                    Optional glyph As String = "", Optional subtitle As String = "",
                                    Optional reserveRight As Integer = 0) As Panel
        Dim card As New BufferedPanel With {.BackColor = MintBg}
        If height > 0 Then
            card.Dock = DockStyle.Top
            card.Height = height
        End If
        AddHandler card.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)
        Dim header As Panel = CardHeader.Create(title, If(glyph = "", Icons.Info, glyph), subtitle,
                                                reserveRight:=reserveRight)
        header.Dock = DockStyle.None
        header.Name = "cardHeader"
        Dim inset As Integer = PanelRenderer.ContentInset
        AddHandler card.Resize,
            Sub() header.SetBounds(inset, inset, Math.Max(10, card.Width - inset * 2), CardHeader.Height)
        card.Controls.Add(header)
        Return card
    End Function

    ' Top of a NewCard's body, below its header.
    Private Shared ReadOnly Property BodyTop As Integer
        Get
            Return PanelRenderer.ContentInset + CardHeader.Height + Theme.S4
        End Get
    End Property

    ' Puts a control (a button) at the right end of a NewCard's header.
    ' AppButtons in rows and headers sit on the white card surface, not on
    ' the page colour of the panel behind it.
    Private Shared Sub OnCard(buttons As IEnumerable(Of Button))
        For Each b In buttons
            Dim ab = TryCast(b, AppButton)
            If ab IsNot Nothing Then ab.SurfaceColor = CardBg
        Next
    End Sub

    Private Shared Sub AddHeaderAction(card As Panel, c As Control)
        If TypeOf c Is AppButton Then CType(c, AppButton).SurfaceColor = CardBg
        Dim header As Control = card.Controls("cardHeader")
        header.Controls.Add(c)
        AddHandler header.Resize,
            Sub() c.Location = New Point(header.Width - c.Width - Theme.S4, (header.Height - c.Height) \ 2)
    End Sub

    ' Places a fill-height card inside the page padding. topBand is how much
    ' room the card keeps between its header and its row list.
    Private Shared Function FillCardWrap(card As Panel, Optional topBand As Integer = 0) As Panel
        Dim wrap As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = MintBg,
            .Padding = New Padding(SIDE_PAD, 4, SIDE_PAD, SIDE_PAD)}
        Dim inset As Integer = PanelRenderer.ContentInset
        card.Dock = DockStyle.Fill
        card.Padding = New Padding(inset + Theme.S2, inset + CardHeader.Height + Theme.S2 + topBand,
                                   inset + Theme.S2, inset + Theme.S2)
        wrap.Controls.Add(card)
        Return wrap
    End Function

    ' A scrolling top-down list filling the card below its header band. Rows
    ' are kept at the list's width as it resizes.
    Private Shared Function NewRowList(card As Panel) As FlowLayoutPanel
        Dim list As New FlowLayoutPanel With {
            .Dock = DockStyle.Fill, .FlowDirection = FlowDirection.TopDown, .WrapContents = False,
            .AutoScroll = True, .BackColor = Theme.Clear, .Margin = New Padding(0)}
        AddHandler list.ControlAdded, Sub(s, e) e.Control.Width = RowWidth(list)
        AddHandler list.Resize,
            Sub()
                Dim w As Integer = RowWidth(list)
                For Each c As Control In list.Controls
                    c.Width = w
                Next
            End Sub
        card.Controls.Add(list)
        list.BringToFront()
        Return list
    End Function

    Private Shared Function RowWidth(list As FlowLayoutPanel) As Integer
        Return Math.Max(200, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2)
    End Function

    Private Shared Function EmptyRow(message As String) As Control
        Return New Label With {
            .Text = message, .Font = Theme.FontBody, .ForeColor = Theme.N500,
            .AutoSize = False, .Height = 56, .TextAlign = ContentAlignment.MiddleLeft,
            .Padding = New Padding(14, 0, 0, 0), .BackColor = Theme.Clear, .UseMnemonic = False}
    End Function

    ' A Dock=Top card sized to its rows (no inner scrolling - the page scrolls).
    ' The hint is the header's subtitle; headerButton sits at its right end.
    Private Shared Function ListCard(title As String, hint As String, rows As List(Of Control),
                                     headerButton As Button, Optional glyph As String = "") As Panel
        Dim rowsH As Integer = rows.Sum(Function(r) r.Height)
        Dim top As Integer = PanelRenderer.ContentInset + CardHeader.Height + Theme.S2
        Dim card As Panel = NewCard(title, top + rowsH + Theme.S4, glyph, hint,
                                    If(headerButton Is Nothing, 0, headerButton.Width + Theme.S4))
        If headerButton IsNot Nothing Then AddHeaderAction(card, headerButton)
        Dim y As Integer = top
        For Each r In rows
            r.Location = New Point(12, y)
            card.Controls.Add(r)
            y += r.Height
        Next
        AddHandler card.Resize,
            Sub()
                For Each r In rows
                    r.Width = card.Width - 24
                Next
            End Sub
        Return card
    End Function

    ' Title (+ badge), grey detail line, a third line for the reason/answer,
    ' optional buttons on the right.
    Private Shared Function ThreeLineRow(title As String, line2 As String, line3 As String,
                                         badge As Label, buttons As Button()) As Control
        Dim p As New BufferedPanel With {.Height = 80, .Margin = New Padding(0), .BackColor = Theme.Clear}
        AddHandler p.Paint,
            Sub(s, e)
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 12, p.Height - 1, p.Width - 12, p.Height - 1)
                End Using
            End Sub
        Dim lblTitle As New Label With {
            .Text = title, .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900,
            .AutoSize = True, .Location = New Point(14, 10), .BackColor = Theme.Clear, .UseMnemonic = False}
        Dim l2 As New Label With {
            .Text = line2, .Font = Theme.FontSmall, .ForeColor = Theme.N500,
            .AutoSize = False, .AutoEllipsis = True, .Height = 20, .Location = New Point(14, 33),
            .BackColor = Theme.Clear, .UseMnemonic = False}
        Dim l3 As New Label With {
            .Text = line3, .Font = Theme.FontSmall, .ForeColor = Theme.N700,
            .AutoSize = False, .AutoEllipsis = True, .Height = 20, .Location = New Point(14, 54),
            .BackColor = Theme.Clear, .UseMnemonic = False}
        p.Controls.AddRange({lblTitle, l2, l3})
        If badge IsNot Nothing Then p.Controls.Add(badge)
        If buttons IsNot Nothing Then
            p.Controls.AddRange(buttons)
            OnCard(buttons)
        End If
        Dim tips As New ToolTip()
        tips.SetToolTip(l2, line2)
        tips.SetToolTip(l3, line3)
        AddHandler p.Resize,
            Sub()
                Dim x As Integer = p.Width - 14
                If buttons IsNot Nothing Then
                    For i As Integer = buttons.Length - 1 To 0 Step -1
                        x -= buttons(i).Width
                        buttons(i).Location = New Point(x, (p.Height - buttons(i).Height) \ 2)
                        x -= 8
                    Next
                End If
                If badge IsNot Nothing Then badge.Location = New Point(lblTitle.Right + 10, 10)
                l2.Width = Math.Max(60, x - 22)
                l3.Width = l2.Width
            End Sub
        Return p
    End Function

    ' Bold title, grey sub-line, optional buttons on the right.
    Private Shared Function TwoLineRow(title As String, subLine As String, buttons As Button()) As Control
        Dim p As New BufferedPanel With {.Height = 60, .Margin = New Padding(0), .BackColor = Theme.Clear}
        AddHandler p.Paint,
            Sub(s, e)
                Using pen As New Pen(RowDivider, 1)
                    e.Graphics.DrawLine(pen, 12, p.Height - 1, p.Width - 12, p.Height - 1)
                End Using
            End Sub
        Dim lblTitle As New Label With {
            .Text = title, .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900,
            .AutoSize = False, .AutoEllipsis = True, .Height = 22, .Location = New Point(14, 10),
            .BackColor = Theme.Clear, .UseMnemonic = False}
        Dim lblSub As New Label With {
            .Text = subLine, .Font = Theme.FontSmall, .ForeColor = Theme.N500,
            .AutoSize = False, .AutoEllipsis = True, .Height = 20, .Location = New Point(14, 32),
            .BackColor = Theme.Clear, .UseMnemonic = False}
        p.Controls.AddRange({lblTitle, lblSub})
        If buttons IsNot Nothing Then
            p.Controls.AddRange(buttons)
            OnCard(buttons)
        End If
        AddHandler p.Resize,
            Sub()
                Dim x As Integer = p.Width - 14
                If buttons IsNot Nothing Then
                    For i As Integer = buttons.Length - 1 To 0 Step -1
                        x -= buttons(i).Width
                        buttons(i).Location = New Point(x, (p.Height - buttons(i).Height) \ 2)
                        x -= 8
                    Next
                End If
                lblTitle.Width = Math.Max(60, x - 22)
                lblSub.Width = lblTitle.Width
            End Sub
        Return p
    End Function

    ' Design-system buttons: Primary, Secondary, or DangerGhost for actions that
    ' destroy or replace data (Restore, Delete Forever, Reject, Request Removal).
    Private Shared Function MakeButton(text As String, primary As Boolean, width As Integer,
                                       Optional danger As Boolean = False) As AppButton
        Dim kind As ButtonVariant = If(danger, ButtonVariant.DangerGhost,
                                       If(primary, ButtonVariant.Primary, ButtonVariant.Secondary))
        Dim b As AppButton = AppButton.Create(text, kind)
        b.Width = Math.Max(width, b.PreferredWidth())
        Return b
    End Function

    Private Shared Sub PaintPill(s As Object, e As PaintEventArgs)
        Dim b = CType(s, Button)
        Dim g = e.Graphics
        g.SmoothingMode = SmoothingMode.AntiAlias
        Using bg As New SolidBrush(If(b.Parent IsNot Nothing AndAlso TypeOf b.Parent Is FlowLayoutPanel,
                                      MintBg, CardBg))
            g.FillBackground(bg, b.ClientRectangle)
        End Using
        Dim rect = b.ClientRectangle : rect.Inflate(-1, -1)
        Using br As New SolidBrush(b.BackColor)
            g.FillRoundedRectangle(br, rect, Theme.RadiusMd)
        End Using
        ' NoPrefix: "Store & Payments" must not turn the & into an underline.
        TextRenderer.DrawText(g, b.Text, b.Font, b.ClientRectangle, b.ForeColor,
            TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPrefix)
    End Sub

    ' Runs slow work (backup/restore) under a wait cursor.
    Private Shared Function WithWait(Of T)(work As Func(Of T)) As T
        Dim f As Form = If(_container IsNot Nothing, _container.FindForm(), Nothing)
        If f IsNot Nothing Then f.UseWaitCursor = True
        Cursor.Current = Cursors.WaitCursor
        Application.DoEvents()
        Try
            Return work()
        Finally
            If f IsNot Nothing Then f.UseWaitCursor = False
            Cursor.Current = Cursors.Default
        End Try
    End Function

End Class
