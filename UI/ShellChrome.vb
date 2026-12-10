Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

' =============================================================================
'  ShellChrome — the shared frame of every role dashboard.
'
'  - Sidebar: dark, grouped sections, a sliding active pill, hover fades,
'    count badges, Settings + Logout pinned at the bottom, and an animated
'    collapse to a 64 px icon rail (tooltips name each icon there).
'  - Top bar: "Area › Screen" breadcrumb, live clock, low-stock bell, avatar
'    with name and role, and a log-out icon.
'  - Ctrl+1..9 opens the first nine menu items.
'  - On a BorderlessWindow (no Windows frame) the top bar also carries the
'    window buttons ─ ☐ ✕ at its right end, and the top bar and the sidebar's
'    brand row act as the title bar: drag to move, double-click to maximize.
'
'  The designer's nav Buttons are KEPT (their Click handlers do the work and
'  the designer still opens). They are hidden; the sidebar presses them with
'  ScreenHost.Press, exactly like the old nav did. The shell calls
'  SetActive(btn) wherever it used to highlight a button.
' =============================================================================
Public NotInheritable Class NavEntry
    Public Button As Button
    Public Caption As String
    Public Glyph As String
    Public Group As String
    Public Badge As Integer

    Public Sub New(btn As Button, caption As String, glyph As String, Optional group As String = Nothing)
        Me.Button = btn
        Me.Caption = caption
        Me.Glyph = glyph
        Me.Group = group
    End Sub
End Class

Public NotInheritable Class ShellChrome

    Public ReadOnly Property Sidebar As SidebarNav
    Public ReadOnly Property TopBar As ShellTopBar
    Private ReadOnly _form As Form
    Private ReadOnly _bellTarget As Button

    ''' <summary>
    ''' Builds the chrome around an existing shell. items are the menu (in
    ''' order, grouped by NavEntry.Group); settings and logout are pinned at
    ''' the bottom. bellTarget is the button the low-stock bell opens
    ''' (Nothing = no bell for this role).
    ''' </summary>
    Public Shared Function Install(form As Form, nav As Panel, main As Control, area As String,
                                   items As IList(Of NavEntry), settings As NavEntry, logout As NavEntry,
                                   Optional bellTarget As Button = Nothing) As ShellChrome
        Return New ShellChrome(form, nav, main, area, items, settings, logout, bellTarget)
    End Function

    Private Sub New(form As Form, nav As Panel, main As Control, area As String,
                    items As IList(Of NavEntry), settings As NavEntry, logout As NavEntry,
                    bellTarget As Button)
        _form = form
        _bellTarget = bellTarget

        nav.SuspendLayout()
        For Each c As Control In nav.Controls
            c.Visible = False
        Next
        For Each it In items
            ScreenHost.MakeNavButton(it.Button)
        Next
        If settings IsNot Nothing Then ScreenHost.MakeNavButton(settings.Button)
        If logout IsNot Nothing Then ScreenHost.MakeNavButton(logout.Button)

        nav.Dock = DockStyle.Left
        nav.Width = Theme.SidebarW
        nav.BackColor = Theme.Sidebar
        nav.Padding = New Padding(0)
        _Sidebar = New SidebarNav(area, items, settings, logout, main) With {.Dock = DockStyle.Fill}
        nav.Controls.Add(_Sidebar)
        _Sidebar.BringToFront()
        nav.ResumeLayout()

        _TopBar = New ShellTopBar(area, If(logout IsNot Nothing, logout.Button, Nothing), bellTarget) With {.Dock = DockStyle.Top}
        form.Controls.Add(_TopBar)
        form.Controls.SetChildIndex(main, 0)
        form.Controls.SetChildIndex(_TopBar, 1)
        form.Controls.SetChildIndex(nav, 2)

        form.KeyPreview = True
        AddHandler form.KeyDown, AddressOf OnFormKeyDown

        ' Borderless dashboard: ask before exiting, keep the screens usable
        ' when restored, and switch ☐ / ❐ however the state changed (button,
        ' double-click, snap, Win+Up, taskbar).
        Dim bw = TryCast(form, BorderlessWindow)
        If bw IsNot Nothing Then
            bw.ConfirmExit = True
            If bw.MinimumSize.IsEmpty Then bw.MinimumSize = New Size(1024, 640)
            AddHandler bw.WindowStateChanged, Sub() _TopBar.Invalidate()
        End If
    End Sub

    ''' <summary>Highlights the menu item for btn and shows its caption in the top bar.</summary>
    Public Sub SetActive(btn As Button)
        Dim it = _Sidebar.SetActive(btn)
        If it IsNot Nothing Then _TopBar.Title = it.Caption
    End Sub

    ''' <summary>Top-bar title for a screen that has no menu item of its own.</summary>
    Public Sub SetTitle(title As String)
        _TopBar.Title = title
    End Sub

    ''' <summary>Count badge on a menu item (0 or less hides it). The bell follows its target.</summary>
    Public Sub SetBadge(btn As Button, count As Integer)
        _Sidebar.SetBadge(btn, count)
        If btn IsNot Nothing AndAlso btn Is _bellTarget Then _TopBar.BellCount = count
    End Sub

    Private Sub OnFormKeyDown(sender As Object, e As KeyEventArgs)
        If Not e.Control OrElse e.Alt OrElse e.Shift Then Return
        Dim n As Integer = -1
        If e.KeyCode >= Keys.D1 AndAlso e.KeyCode <= Keys.D9 Then n = e.KeyCode - Keys.D1
        If e.KeyCode >= Keys.NumPad1 AndAlso e.KeyCode <= Keys.NumPad9 Then n = e.KeyCode - Keys.NumPad1
        If n < 0 Then Return
        If _Sidebar.PressIndex(n) Then
            e.Handled = True
            e.SuppressKeyPress = True
        End If
    End Sub

End Class

' =============================================================================
'  SidebarNav — owner-drawn so the pill can slide and the rail can animate.
' =============================================================================
Public Class SidebarNav
    Inherits Control

    Private ReadOnly _area As String
    Private ReadOnly _items As New List(Of NavEntry)
    Private ReadOnly _footer As New List(Of NavEntry)
    Private ReadOnly _logout As NavEntry
    Private ReadOnly _main As Control
    Private ReadOnly _tip As New ToolTip With {.InitialDelay = 250, .ShowAlways = True}

    Private _active As NavEntry
    Private _hover As NavEntry
    Private _hoverToggle As Boolean
    Private ReadOnly _hoverLevel As New Dictionary(Of NavEntry, Double)
    Private _pillY As Double = -1          ' content-space top of the pill
    Private _scroll As Integer
    Private _collapsed As Boolean
    Private _tipFor As Object


    Public Event CollapsedChanged As EventHandler

    Public Sub New(area As String, items As IList(Of NavEntry), settings As NavEntry, logout As NavEntry, main As Control)
        _area = area
        _items.AddRange(items)
        If settings IsNot Nothing Then _footer.Add(settings)
        If logout IsNot Nothing Then _footer.Add(logout)
        _logout = logout
        _main = main
        SetStyle(ControlStyles.AllPaintingInWmPaint Or ControlStyles.OptimizedDoubleBuffer Or
                 ControlStyles.ResizeRedraw Or ControlStyles.UserPaint, True)
        SetStyle(ControlStyles.Selectable, False)
        TabStop = False
        BackColor = Theme.Sidebar
        Font = Theme.Semibold(10)
    End Sub

    ' ── Geometry ─────────────────────────────────────────────────────────────
    Private Shared ReadOnly ItemH As Integer = Theme.NavItemH
    Private Const ItemGap As Integer = 2
    Private Const SideInset As Integer = 12
    Private Shared ReadOnly GroupH As Integer = Theme.Dense(30, 24)
    Private Shared ReadOnly BrandH As Integer = Theme.TopBarH

    ''' <summary>0 = rail, 1 = full width (follows the real width while it animates).</summary>
    Private ReadOnly Property OpenAmount As Double
        Get
            Dim span As Double = Theme.SidebarW - Theme.SidebarRailW
            If span <= 0 Then Return 1
            Return Math.Max(0, Math.Min(1, (Width - Theme.SidebarRailW) / span))
        End Get
    End Property

    Private ReadOnly Property FooterTop As Integer
        Get
            Return Height - 12 - _footer.Count * (ItemH + ItemGap)
        End Get
    End Property

    Private ReadOnly Property ListTop As Integer
        Get
            Return BrandH + 8
        End Get
    End Property

    ''' <summary>Content-space top of each menu item (group labels included).</summary>
    Private Function ItemTops() As Dictionary(Of NavEntry, Integer)
        Dim tops As New Dictionary(Of NavEntry, Integer)
        Dim y As Integer = 0
        Dim lastGroup As String = Nothing
        For Each it In _items
            If Not String.IsNullOrEmpty(it.Group) AndAlso it.Group <> lastGroup Then
                y += GroupH
                lastGroup = it.Group
            End If
            tops(it) = y
            y += ItemH + ItemGap
        Next
        Return tops
    End Function

    Private Function ContentHeight() As Integer
        Dim tops = ItemTops()
        If _items.Count = 0 Then Return 0
        Return tops(_items(_items.Count - 1)) + ItemH
    End Function

    Private ReadOnly Property ListViewHeight As Integer
        Get
            Return Math.Max(0, FooterTop - 10 - ListTop)
        End Get
    End Property

    Private Function ItemRect(it As NavEntry) As Rectangle
        Dim w As Integer = Math.Max(ItemH, Width - SideInset * 2)
        Dim fi As Integer = _footer.IndexOf(it)
        If fi >= 0 Then
            Return New Rectangle(SideInset, FooterTop + fi * (ItemH + ItemGap), w, ItemH)
        End If
        Dim tops = ItemTops()
        Dim top As Integer = 0
        If Not tops.TryGetValue(it, top) Then Return Rectangle.Empty
        Return New Rectangle(SideInset, ListTop + top - _scroll, w, ItemH)
    End Function

    Private ReadOnly Property ToggleRect As Rectangle
        Get
            Dim s As Integer = 32
            If OpenAmount < 0.5 Then Return New Rectangle((Width - s) \ 2, (BrandH - s) \ 2, s, s)
            Return New Rectangle(Width - s - 10, (BrandH - s) \ 2, s, s)
        End Get
    End Property

    ' ── Public API ───────────────────────────────────────────────────────────
    Public Property Collapsed As Boolean
        Get
            Return _collapsed
        End Get
        Set(value As Boolean)
            If value = _collapsed Then Return
            _collapsed = value
            AnimateWidth(If(value, Theme.SidebarRailW, Theme.SidebarW))
            RaiseEvent CollapsedChanged(Me, EventArgs.Empty)
        End Set
    End Property

    Public Function SetActive(btn As Button) As NavEntry
        Dim it = Find(btn)
        If it Is Nothing OrElse it Is _logout Then Return it
        Dim old = _active
        _active = it
        If _footer.Contains(it) Then
            _pillY = -1
            Invalidate()
            Return it
        End If
        Dim target As Double = ItemTops()(it)
        EnsureVisible(it)
        If old Is Nothing OrElse _pillY < 0 OrElse Not IsHandleCreated Then
            _pillY = target
            Invalidate()
        Else
            Dim from As Double = _pillY
            Motion.Run(Motion.Base,
                Sub(t)
                    _pillY = Motion.Lerp(from, target, t)
                    Invalidate()
                End Sub, owner:=Me, key:="pill")
        End If
        Return it
    End Function

    Public Sub SetBadge(btn As Button, count As Integer)
        Dim it = Find(btn)
        If it Is Nothing Then Return
        it.Badge = Math.Max(0, count)
        Invalidate()
    End Sub

    Public Function PressIndex(n As Integer) As Boolean
        If n < 0 OrElse n >= _items.Count Then Return False
        ScreenHost.Press(_items(n).Button)
        Return True
    End Function

    Private Function Find(btn As Button) As NavEntry
        If btn Is Nothing Then Return Nothing
        For Each it In _items
            If it.Button Is btn Then Return it
        Next
        For Each it In _footer
            If it.Button Is btn Then Return it
        Next
        Return Nothing
    End Function

    Private Sub EnsureVisible(it As NavEntry)
        Dim tops = ItemTops()
        Dim top = tops(it)
        Dim view = ListViewHeight
        If top < _scroll Then
            _scroll = top
        ElseIf top + ItemH > _scroll + view Then
            _scroll = top + ItemH - view
        End If
        ClampScroll()
    End Sub

    Private Sub ClampScroll()
        _scroll = Math.Max(0, Math.Min(_scroll, Math.Max(0, ContentHeight() - ListViewHeight)))
    End Sub

    ' ── Collapse animation ───────────────────────────────────────────────────
    Private Sub AnimateWidth(target As Integer)
        Dim nav = Parent
        If nav Is Nothing Then Return
        Dim from As Integer = nav.Width
        ' The screen re-lays itself once at the end, not on every frame.
        If _main IsNot Nothing Then _main.SuspendLayout()
        _tip.Hide(Me)
        Motion.Run(Motion.Slow,
            Sub(t) nav.Width = Motion.LerpInt(from, target, t),
            Sub()
                If _main IsNot Nothing Then
                    _main.ResumeLayout(True)
                    _main.Invalidate(True)
                End If
                Invalidate()
            End Sub,
            AddressOf Motion.EaseInOut, Me, "width")
    End Sub

    Protected Overrides Sub OnResize(e As EventArgs)
        MyBase.OnResize(e)
        ClampScroll()
    End Sub

    ' ── Mouse ────────────────────────────────────────────────────────────────
    Private Function HitTest(p As Point) As NavEntry
        For Each it In _footer
            If ItemRect(it).Contains(p) Then Return it
        Next
        If p.Y < ListTop OrElse p.Y > FooterTop - 10 Then Return Nothing
        For Each it In _items
            If ItemRect(it).Contains(p) Then Return it
        Next
        Return Nothing
    End Function

    Protected Overrides Sub OnMouseMove(e As MouseEventArgs)
        MyBase.OnMouseMove(e)
        Dim it = HitTest(e.Location)
        Dim onToggle = ToggleRect.Contains(e.Location)
        If onToggle <> _hoverToggle Then
            _hoverToggle = onToggle
            Invalidate()
        End If
        If it IsNot _hover Then
            Dim was = _hover
            _hover = it
            If was IsNot Nothing Then FadeHover(was, 0)
            If it IsNot Nothing Then FadeHover(it, 1)
        End If
        Cursor = If(it IsNot Nothing OrElse onToggle, Cursors.Hand, Cursors.Default)
        UpdateTip(it, onToggle)
    End Sub

    Private Sub UpdateTip(it As NavEntry, onToggle As Boolean)
        Dim want As Object = If(onToggle, CObj("toggle"), CObj(it))
        If want Is _tipFor Then Return
        _tipFor = want
        _tip.Hide(Me)
        If onToggle Then
            Dim r = ToggleRect
            _tip.Show(If(_collapsed, "Expand menu", "Collapse menu"), Me, r.Right + 6, r.Top + 4, 2500)
        ElseIf it IsNot Nothing AndAlso _collapsed Then
            Dim r = ItemRect(it)
            Dim text = it.Caption & If(it.Badge > 0, " (" & it.Badge & ")", "")
            _tip.Show(text, Me, r.Right + 8, r.Top + (r.Height - 20) \ 2, 4000)
        End If
    End Sub

    Protected Overrides Sub OnMouseLeave(e As EventArgs)
        MyBase.OnMouseLeave(e)
        If _hover IsNot Nothing Then FadeHover(_hover, 0)
        _hover = Nothing
        _hoverToggle = False
        _tipFor = Nothing
        _tip.Hide(Me)
        Invalidate()
    End Sub

    Private Sub FadeHover(it As NavEntry, target As Double)
        Dim from As Double = 0
        _hoverLevel.TryGetValue(it, from)
        Motion.Run(Motion.Fast,
            Sub(t)
                _hoverLevel(it) = Motion.Lerp(from, target, t)
                Invalidate()
            End Sub, owner:=Me, key:="hover:" & it.Caption)
    End Sub

    ' The brand row (logo + store name) is part of the title bar on a
    ' borderless window: drag moves it, double-click maximizes.
    Protected Overrides Sub OnMouseDown(e As MouseEventArgs)
        MyBase.OnMouseDown(e)
        If e.Button <> MouseButtons.Left OrElse e.Y >= BrandH OrElse ToggleRect.Contains(e.Location) Then Return
        Dim bw = TryCast(FindForm(), BorderlessWindow)
        If bw Is Nothing Then Return
        If e.Clicks >= 2 Then bw.ToggleMaximize() Else bw.BeginDrag()
    End Sub

    Protected Overrides Sub OnMouseClick(e As MouseEventArgs)
        MyBase.OnMouseClick(e)
        If e.Button <> MouseButtons.Left Then Return
        If ToggleRect.Contains(e.Location) Then
            Collapsed = Not _collapsed
            Return
        End If
        Dim it = HitTest(e.Location)
        If it IsNot Nothing Then ScreenHost.Press(it.Button)
    End Sub

    Protected Overrides Sub OnMouseWheel(e As MouseEventArgs)
        MyBase.OnMouseWheel(e)
        If ContentHeight() <= ListViewHeight Then Return
        _scroll -= Math.Sign(e.Delta) * (ItemH + ItemGap)
        ClampScroll()
        Invalidate()
    End Sub

    ' ── Paint ────────────────────────────────────────────────────────────────
    Private Shared Function WithAlpha(c As Color, a As Double) As Color
        Return Color.FromArgb(CInt(Math.Max(0, Math.Min(255, a * 255))), c)
    End Function

    Private Shared Function Mix(a As Color, b As Color, t As Double) As Color
        Return Color.FromArgb(Motion.LerpInt(a.R, b.R, t), Motion.LerpInt(a.G, b.G, t), Motion.LerpInt(a.B, b.B, t))
    End Function

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.Clear(Theme.Sidebar)
        Surface.HighQuality(g)
        Dim open As Double = OpenAmount

        ' Brand row: logo + store name + area. The toggle sits at the right;
        ' on the rail it replaces the logo in the middle.
        If open >= 0.5 Then
            Dim logoRect As New Rectangle(16, (BrandH - 32) \ 2, 32, 32)
            DrawLogo(g, logoRect)
            Dim textX As Integer = logoRect.Right + 10
            Dim textW As Integer = ToggleRect.Left - textX - 4
            If textW > 20 Then
                ' The store name (Store Settings; default "Paint Center") on
                ' one line, centred on the logo; the role is already in the
                ' top bar's breadcrumb and under the avatar.
                Dim a As Double = (open - 0.5) * 2
                Dim brandName As String = StoreSettings.DEF_NAME
                Try
                    brandName = StoreSettings.StoreName
                Catch
                End Try
                Surface.TextAlpha(g, brandName, Theme.SemiboldBold(10),
                    New RectangleF(textX, logoRect.Top + (logoRect.Height - 19) / 2.0F, textW, 19), WithAlpha(Theme.White, a))
            End If
        End If
        Dim tr = ToggleRect
        If _hoverToggle Then Surface.Fill(g, tr, Theme.RadiusMd, Theme.SidebarHover)
        Icons.Draw(g, If(open < 0.5, Icons.Menu, Icons.ChevronLeft), tr,
                   If(_hoverToggle, Theme.White, Theme.SidebarText), If(open < 0.5, 16, 12))
        Using pen As New Pen(Theme.SidebarLine)
            g.DrawLine(pen, 0, BrandH, Width, BrandH)
        End Using

        ' Menu list, clipped between the brand row and the footer.
        Dim listClip As New Rectangle(0, ListTop - 4, Width, Math.Max(0, FooterTop - 10 - ListTop + 8))
        Dim state = g.Save()
        g.SetClip(listClip)
        Dim tops = ItemTops()
        Dim lastGroup As String = Nothing
        For Each it In _items
            If Not String.IsNullOrEmpty(it.Group) AndAlso it.Group <> lastGroup Then
                lastGroup = it.Group
                Dim gy As Integer = ListTop + tops(it) - GroupH - _scroll
                If open > 0.05 Then
                    Surface.TextAlpha(g, it.Group.ToUpperInvariant(), Theme.Bold(7.5F),
                        New RectangleF(SideInset + 12, gy + GroupH - 20, Width - SideInset * 2 - 12, 18),
                        WithAlpha(Theme.SidebarMuted, open))
                End If
                If open < 0.95 AndAlso tops(it) > 0 Then
                    Using pen As New Pen(WithAlpha(Theme.SidebarLine, 1 - open), 1)
                        Dim ly As Integer = gy + GroupH \ 2
                        g.DrawLine(pen, 20, ly, Width - 20, ly)
                    End Using
                End If
            End If
        Next

        ' The sliding pill sits under the items.
        If _active IsNot Nothing AndAlso _pillY >= 0 AndAlso Not _footer.Contains(_active) Then
            Dim pr As New Rectangle(SideInset, ListTop + CInt(_pillY) - _scroll, Math.Max(ItemH, Width - SideInset * 2), ItemH)
            Surface.Fill(g, pr, Theme.RadiusMd, Theme.SidebarActive)
            Using br As New SolidBrush(Theme.Brand300)
                g.FillRectangle(br, pr.X, pr.Y + 9, 3, pr.Height - 18)
            End Using
        End If
        For Each it In _items
            DrawItem(g, it, open)
        Next
        g.Restore(state)

        ' Scroll hints when the menu is taller than the space.
        If _scroll > 0 Then DrawFade(g, ListTop - 4, True)
        If _scroll < ContentHeight() - ListViewHeight Then DrawFade(g, FooterTop - 22, False)

        ' Footer: Settings, Logout.
        Using pen As New Pen(Theme.SidebarLine)
            g.DrawLine(pen, SideInset, FooterTop - 7, Width - SideInset, FooterTop - 7)
        End Using
        If _active IsNot Nothing AndAlso _footer.Contains(_active) Then
            Dim pr = ItemRect(_active)
            Surface.Fill(g, pr, Theme.RadiusMd, Theme.SidebarActive)
            Using br As New SolidBrush(Theme.Brand300)
                g.FillRectangle(br, pr.X, pr.Y + 9, 3, pr.Height - 18)
            End Using
        End If
        For Each it In _footer
            DrawItem(g, it, open)
        Next
    End Sub

    Private Sub DrawFade(g As Graphics, y As Integer, top As Boolean)
        Dim r As New Rectangle(0, y, Width, 18)
        Using br As New LinearGradientBrush(r, If(top, Theme.Sidebar, WithAlpha(Theme.Sidebar, 0)),
                                            If(top, WithAlpha(Theme.Sidebar, 0), Theme.Sidebar), 90.0F)
            g.FillRectangle(br, r)
        End Using
    End Sub

    ' The Paint Center logo (BrandLogo); "PC" on a chip if it cannot load.
    Private Sub DrawLogo(g As Graphics, r As Rectangle)
        If BrandLogo.Draw(g, r) Then Return
        Surface.Fill(g, r, Theme.RadiusMd, Theme.Brand100)
        TextRenderer.DrawText(g, "PC", Theme.Bold(9), r, Theme.Brand800, Surface.TextCenter)
    End Sub

    Private Sub DrawItem(g As Graphics, it As NavEntry, open As Double)
        Dim r = ItemRect(it)
        If r.IsEmpty Then Return
        Dim isActive = it Is _active
        Dim isLogout = it Is _logout
        Dim hov As Double = 0
        _hoverLevel.TryGetValue(it, hov)

        If hov > 0.01 AndAlso Not isActive Then
            Dim wash As Color = If(isLogout, Mix(Theme.Sidebar, Theme.Danger, 0.35), Theme.SidebarHover)
            Surface.Fill(g, r, Theme.RadiusMd, Mix(Theme.Sidebar, wash, hov))
        End If

        Dim ink As Color
        If isActive Then
            ink = Theme.White
        ElseIf isLogout Then
            ink = Mix(Hex(&HF2A49D), Theme.White, hov)
        Else
            ink = Mix(Theme.SidebarText, Theme.White, hov)
        End If
        Dim iconInk As Color = If(isActive, Theme.Brand300, ink)

        ' The icon keeps its x while the rail collapses (centre 32 px).
        Dim iconRect As New Rectangle(SideInset + 10, r.Y, 20, r.Height)
        Icons.Draw(g, it.Glyph, iconRect, iconInk, 16)

        Dim textX As Integer = iconRect.Right + 12
        Dim badgeW As Integer = 0
        If it.Badge > 0 Then
            Dim txt As String = If(it.Badge > 99, "99+", it.Badge.ToString())
            Dim f = Theme.Bold(If(open < 0.5, 7, 8))
            Dim tw = Surface.TextWidth(txt, f)
            If open >= 0.5 Then
                Dim bh As Integer = 20
                badgeW = Math.Max(bh, tw + 12)
                Dim br As New Rectangle(r.Right - badgeW - 10, r.Y + (r.Height - bh) \ 2, badgeW, bh)
                Surface.Fill(g, br, bh \ 2, Theme.Danger)
                TextRenderer.DrawText(g, txt, f, br, Theme.White, Surface.TextCenter)
            Else
                Dim bh As Integer = 15
                Dim bw As Integer = Math.Max(bh, tw + 8)
                Dim br As New Rectangle(iconRect.Right - 6, r.Y + 4, bw, bh)
                Surface.Fill(g, br, bh \ 2, Theme.Danger)
                TextRenderer.DrawText(g, txt, f, br, Theme.White, Surface.TextCenter)
            End If
        End If

        Dim textW As Integer = r.Right - textX - If(badgeW > 0, badgeW + 16, 8)
        If open > 0.05 AndAlso textW > 8 Then
            Dim f = If(isActive, Theme.SemiboldBold(10), Theme.Semibold(10))
            ' A long caption ("Procurement Overview") steps down half a point
            ' before it would be cut off.
            If open >= 0.999 AndAlso Surface.TextWidth(it.Caption, f) > textW Then
                f = If(isActive, Theme.SemiboldBold(9), Theme.Semibold(9))
            End If
            If open >= 0.999 Then
                TextRenderer.DrawText(g, it.Caption, f, New Rectangle(textX, r.Y, textW, r.Height), ink, Surface.TextLeft)
            Else
                Surface.TextAlpha(g, it.Caption, f, New RectangleF(textX, r.Y, textW, r.Height), WithAlpha(ink, open))
            End If
        End If
    End Sub

    Private Shared Function Hex(rgb As Integer) As Color
        Return Color.FromArgb(255, (rgb >> 16) And &HFF, (rgb >> 8) And &HFF, rgb And &HFF)
    End Function

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then _tip.Dispose()
        MyBase.Dispose(disposing)
    End Sub

End Class

' =============================================================================
'  ShellTopBar — breadcrumb, clock, bell, avatar, log out, and (on a
'  BorderlessWindow) the window buttons ─ ☐ ✕.
' =============================================================================
Public Class ShellTopBar
    Inherits Control

    Private ReadOnly _area As String
    Private ReadOnly _logout As Button
    Private ReadOnly _bellTarget As Button
    Private ReadOnly _clock As New Timer With {.Interval = 1000}
    Private ReadOnly _tip As New ToolTip With {.InitialDelay = 300, .ShowAlways = True}
    Private _title As String = ""
    Private _bellCount As Integer = 0
    Private _bellShown As Double = 0       ' animated figure
    Private _shake As Double = 0           ' 0..1 progress of the one shake
    Private _hoverKey As String
    Private _pressedKey As String
    Private _lastClock As String = ""

    Public Sub New(area As String, logout As Button, bellTarget As Button)
        _area = area
        _logout = logout
        _bellTarget = bellTarget
        SetStyle(ControlStyles.AllPaintingInWmPaint Or ControlStyles.OptimizedDoubleBuffer Or
                 ControlStyles.ResizeRedraw Or ControlStyles.UserPaint, True)
        SetStyle(ControlStyles.Selectable, False)
        TabStop = False
        BackColor = Theme.White
        Height = Theme.TopBarH
        ' The clock is information, not decoration: it runs even with motion off.
        AddHandler _clock.Tick,
            Sub()
                Dim s = ClockText()
                If s <> _lastClock Then Invalidate(ClockRect())
            End Sub
        _clock.Start()
    End Sub

    Public Property Title As String
        Get
            Return _title
        End Get
        Set(value As String)
            _title = If(value, "")
            Invalidate()
        End Set
    End Property

    ''' <summary>Low-stock count on the bell. Counts up and shakes once when it rises.</summary>
    Public Property BellCount As Integer
        Get
            Return _bellCount
        End Get
        Set(value As Integer)
            value = Math.Max(0, value)
            If value = _bellCount Then Return
            Dim rose As Boolean = value > _bellCount
            Dim from As Double = _bellShown
            _bellCount = value
            Motion.Run(Motion.CountUpMs,
                Sub(t)
                    _bellShown = Motion.Lerp(from, value, t)
                    Invalidate()
                End Sub, owner:=Me, key:="bellcount")
            If rose Then
                Motion.Run(Motion.Slow,
                    Sub(t)
                        _shake = t
                        Invalidate()
                    End Sub,
                    Sub()
                        _shake = 0
                        Invalidate()
                    End Sub, AddressOf Motion.Linear, Me, "bellshake")
            End If
            _tip.SetToolTip(Me, Nothing)
        End Set
    End Property

    ' ── Layout, right to left ────────────────────────────────────────────────
    Private Const IconBox As Integer = 34
    Private Const WinBtnW As Integer = 44       ' window buttons, as in Chua Hardware
    Private Const WinBtnH As Integer = 40
    Private Const WinRightPad As Integer = 8

    ''' <summary>The form, when it draws its own frame (then the window buttons show).</summary>
    Private ReadOnly Property Window As BorderlessWindow
        Get
            Return TryCast(FindForm(), BorderlessWindow)
        End Get
    End Property

    Private Function WinButtonRect(index As Integer) As Rectangle
        ' 0 = close (far right), 1 = maximize, 2 = minimize.
        If Window Is Nothing Then Return Rectangle.Empty
        Dim slot As Integer = index
        If index = 2 AndAlso Not Window.Resizable Then slot = 1
        If index = 1 AndAlso Not Window.Resizable Then Return Rectangle.Empty
        Return New Rectangle(Width - WinRightPad - WinBtnW * (slot + 1), (Height - WinBtnH) \ 2, WinBtnW, WinBtnH)
    End Function

    Private Function CloseRect() As Rectangle
        Return WinButtonRect(0)
    End Function

    Private Function MaxRect() As Rectangle
        Return WinButtonRect(1)
    End Function

    Private Function MinRect() As Rectangle
        Return WinButtonRect(2)
    End Function

    ' Right edge of the bar's own content: left of the divider before ─ ☐ ✕.
    Private Function ContentRight() As Integer
        If Window Is Nothing Then Return Width - 20
        Return MinRect().Left - 17
    End Function

    Private Function LogoutRect() As Rectangle
        If _logout Is Nothing Then Return Rectangle.Empty
        Return New Rectangle(ContentRight() - IconBox, (Height - IconBox) \ 2, IconBox, IconBox)
    End Function

    Private Function UserRect() As Rectangle
        Dim right As Integer = If(_logout Is Nothing, ContentRight(), LogoutRect().Left - 10)
        Dim w As Integer = 36 + 8 + Math.Max(Surface.TextWidth(UserName(), Theme.Semibold(9.5F)),
                                             Surface.TextWidth(UserRole(), Theme.Regular(8.5F)))
        w = Math.Min(w, 220)
        Return New Rectangle(right - w, 0, w, Height)
    End Function

    Private Function BellRect() As Rectangle
        If _bellTarget Is Nothing Then Return Rectangle.Empty
        Return New Rectangle(UserRect().Left - 16 - IconBox, (Height - IconBox) \ 2, IconBox, IconBox)
    End Function

    Private Function ClockRect() As Rectangle
        Dim right As Integer = If(_bellTarget Is Nothing, UserRect().Left - 16, BellRect().Left - 12)
        Dim w As Integer = Surface.TextWidth("Wed, Sep 30  ·  12:59 PM", Theme.Regular(9.5F)) + 8
        Return New Rectangle(right - w, 0, w, Height)
    End Function

    Private Shared Function UserName() As String
        Return If(String.IsNullOrEmpty(Session.CurrentFullName), Session.CurrentUsername, Session.CurrentFullName)
    End Function

    Private Shared Function UserRole() As String
        Return If(Session.CurrentRole, "")
    End Function

    Private Shared Function ClockText() As String
        Dim n = Date.Now
        Return n.ToString("ddd, MMM d", Globalization.CultureInfo.InvariantCulture) & "  ·  " & Fmt.Time(n)
    End Function

    ' ── Mouse ────────────────────────────────────────────────────────────────
    Private Function HitKey(p As Point) As String
        If CloseRect().Contains(p) Then Return "close"
        If MaxRect().Contains(p) Then Return "max"
        If MinRect().Contains(p) Then Return "min"
        If LogoutRect().Contains(p) Then Return "logout"
        If BellRect().Contains(p) Then Return "bell"
        Return Nothing
    End Function

    Protected Overrides Sub OnMouseMove(e As MouseEventArgs)
        MyBase.OnMouseMove(e)
        Dim k = HitKey(e.Location)
        If k = _hoverKey Then Return
        _hoverKey = k
        Cursor = If(k Is Nothing OrElse k = "min" OrElse k = "max" OrElse k = "close", Cursors.Default, Cursors.Hand)
        Select Case k
            Case "min" : _tip.SetToolTip(Me, "Minimize")
            Case "max" : _tip.SetToolTip(Me, If(Window IsNot Nothing AndAlso Window.WindowState = FormWindowState.Maximized, "Restore Down", "Maximize"))
            Case "close" : _tip.SetToolTip(Me, "Close")
            Case "logout" : _tip.SetToolTip(Me, "Log out")
            Case "bell"
                _tip.SetToolTip(Me, If(_bellCount = 0, "No items need restocking",
                                       If(_bellCount = 1, "1 item needs restocking", _bellCount & " items need restocking")))
            Case Else : _tip.SetToolTip(Me, Nothing)
        End Select
        Invalidate()
    End Sub

    Protected Overrides Sub OnMouseLeave(e As EventArgs)
        MyBase.OnMouseLeave(e)
        _hoverKey = Nothing
        _pressedKey = Nothing
        Invalidate()
    End Sub

    ' Empty space on the bar is the title bar: drag moves the window (with
    ' Aero Snap), double-click maximizes / restores.
    Protected Overrides Sub OnMouseDown(e As MouseEventArgs)
        MyBase.OnMouseDown(e)
        If e.Button <> MouseButtons.Left Then Return
        Dim k = HitKey(e.Location)
        If k IsNot Nothing Then
            _pressedKey = k
            Invalidate()
            Return
        End If
        Dim w = Window
        If w Is Nothing Then Return
        If e.Clicks >= 2 Then w.ToggleMaximize() Else w.BeginDrag()
    End Sub

    Protected Overrides Sub OnMouseUp(e As MouseEventArgs)
        MyBase.OnMouseUp(e)
        If _pressedKey Is Nothing Then Return
        _pressedKey = Nothing
        Invalidate()
    End Sub

    Protected Overrides Sub OnMouseClick(e As MouseEventArgs)
        MyBase.OnMouseClick(e)
        If e.Button <> MouseButtons.Left Then Return
        Select Case HitKey(e.Location)
            Case "logout" : ScreenHost.Press(_logout)
            Case "bell" : ScreenHost.Press(_bellTarget)
            Case "min" : Window?.MinimizeWindow()
            Case "max" : Window?.ToggleMaximize()
            Case "close" : Window?.Close()
        End Select
    End Sub

    ' ── Paint ────────────────────────────────────────────────────────────────
    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.Clear(Theme.White)
        Surface.HighQuality(g)
        Using pen As New Pen(Theme.N200)
            g.DrawLine(pen, 0, Height - 1, Width, Height - 1)
        End Using

        ' Breadcrumb: Area › Title
        Dim x As Integer = 24
        Dim limit As Integer = ClockRect().Left - 16
        Dim fArea = Theme.Regular(9.5F)
        Dim fTitle = Theme.SemiboldBold(12)
        Dim aw = Surface.TextWidth(_area, fArea)
        If x + aw < limit Then
            TextRenderer.DrawText(g, _area, fArea, New Rectangle(x, 0, aw + 2, Height), Theme.N500, Surface.TextLeft)
            x += aw + 6
            Icons.Draw(g, Icons.ChevronRight, New Rectangle(x, 0, 12, Height), Theme.N400, 9)
            x += 18
        End If
        If limit - x > 20 Then
            TextRenderer.DrawText(g, _title, fTitle, New Rectangle(x, 0, limit - x, Height), Theme.N900, Surface.TextLeft)
        End If

        ' Clock
        _lastClock = ClockText()
        Dim cr = ClockRect()
        If cr.Left > x + 40 Then
            TextRenderer.DrawText(g, _lastClock, Theme.Regular(9.5F), cr, Theme.N600, Surface.TextRight)
        End If

        ' Bell
        If _bellTarget IsNot Nothing Then
            Dim br = BellRect()
            If _hoverKey = "bell" Then Surface.Fill(g, br, Theme.RadiusMd, Theme.N100)
            Dim dx As Integer = 0
            If _shake > 0 Then dx = CInt(Math.Round(Math.Sin(_shake * Math.PI * 6) * (1 - _shake) * 3))
            Dim ir = br
            ir.Offset(dx, 0)
            Icons.Draw(g, Icons.Bell, ir, If(_bellCount > 0, Theme.N800, Theme.N500), 16)
            Dim shown As Integer = CInt(Math.Round(_bellShown))
            If shown > 0 Then
                Dim txt As String = If(shown > 99, "99+", shown.ToString())
                Dim f = Theme.Bold(7)
                Dim bw As Integer = Math.Max(16, Surface.TextWidth(txt, f) + 8)
                Dim pill As New Rectangle(br.Right - bw + 2, br.Top + 1, bw, 16)
                Surface.Fill(g, Rectangle.Inflate(pill, 2, 2), 10, Theme.White)
                Surface.Fill(g, pill, 8, Theme.Danger)
                TextRenderer.DrawText(g, txt, f, pill, Theme.White, Surface.TextCenter)
            End If
        End If

        ' Avatar + name + role
        Dim ur = UserRect()
        Dim av As New Rectangle(ur.Left, (Height - 32) \ 2, 32, 32)
        Using path As New GraphicsPath()
            path.AddEllipse(av)
            Using brush As New SolidBrush(Theme.Brand600)
                g.FillPath(brush, path)
            End Using
        End Using
        TextRenderer.DrawText(g, Fmt.Initials(UserName()), Theme.Bold(8.5F), av, Theme.White, Surface.TextCenter)
        Dim tx As Integer = av.Right + 8
        Dim tw As Integer = ur.Right - tx
        TextRenderer.DrawText(g, UserName(), Theme.Semibold(9.5F), New Rectangle(tx, Height \ 2 - 17, tw, 18), Theme.N800, Surface.TextLeft)
        TextRenderer.DrawText(g, UserRole(), Theme.Regular(8.5F), New Rectangle(tx, Height \ 2, tw, 16), Theme.N500, Surface.TextLeft)

        ' Log out
        If _logout IsNot Nothing Then
            Dim lr = LogoutRect()
            If _hoverKey = "logout" Then Surface.Fill(g, lr, Theme.RadiusMd, Theme.DangerBg)
            Icons.Draw(g, Icons.SignOut, lr, If(_hoverKey = "logout", Theme.DangerText, Theme.N600), 16)
        End If

        DrawWindowButtons(g)
    End Sub

    ' ─ ☐ ✕ : gray hover on minimize / maximize, Windows red with a white
    ' glyph on close. The maximize glyph follows the real window state.
    Private Sub DrawWindowButtons(g As Graphics)
        Dim w = Window
        If w Is Nothing Then Return
        Dim mr = MinRect()
        Using pen As New Pen(Theme.N200)
            Dim dx As Integer = mr.Left - 9
            g.DrawLine(pen, dx, (Height - 24) \ 2, dx, (Height + 24) \ 2)
        End Using
        DrawWinButton(g, "min", mr, Icons.WindowMinimize)
        If w.Resizable Then
            DrawWinButton(g, "max", MaxRect(),
                          If(w.WindowState = FormWindowState.Maximized, Icons.WindowRestore, Icons.WindowMaximize))
        End If
        DrawWinButton(g, "close", CloseRect(), Icons.WindowClose)
    End Sub

    Private Sub DrawWinButton(g As Graphics, key As String, r As Rectangle, glyph As String)
        Dim hot As Boolean = _hoverKey = key
        Dim down As Boolean = hot AndAlso _pressedKey = key
        Dim ink As Color = Theme.N700
        If key = "close" AndAlso hot Then
            Surface.Fill(g, r, Theme.RadiusSm, If(down, Theme.WindowClosePressed, Theme.WindowCloseHover))
            ink = Theme.White
        ElseIf hot Then
            Surface.Fill(g, r, Theme.RadiusSm, If(down, Theme.N150, Theme.N100))
            ink = Theme.N900
        End If
        Icons.Draw(g, glyph, r, ink, 10)
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then
            _clock.Stop()
            _clock.Dispose()
            _tip.Dispose()
        End If
        MyBase.Dispose(disposing)
    End Sub

End Class
