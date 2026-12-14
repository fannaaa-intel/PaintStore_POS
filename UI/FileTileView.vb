Imports System.ComponentModel
Imports System.Drawing
Imports System.IO
Imports System.Linq
Imports System.Windows.Forms

' =============================================================================
'  FileTileView  —  files as a grid of icons, like the Windows file window
'  (Settings > Database Backup). One file can be selected.
'
'      Dim v As New FileTileView With {.Dock = DockStyle.Fill}
'      v.SetFiles(Backup.ListBackups(folder))
'      AddHandler v.SelectionChanged, Sub() btnRestore.Enabled = v.Selected IsNot Nothing
'
'  Mouse: click selects, double-click raises FileActivated, wheel scrolls.
'  Keys: arrows / Home / End move, Enter raises FileActivated.
' =============================================================================
<DesignerCategory("Code")>
Public Class FileTileView
    Inherits ScrollableControl

    Public Event SelectionChanged()
    Public Event FileActivated(file As FileInfo)

    Private ReadOnly _all As New List(Of FileInfo)
    Private _shown As New List(Of FileInfo)
    Private _filter As String = ""
    Private _selected As FileInfo
    Private _hover As Integer = -1
    Private _emptyTitle As String = "No files"
    Private _emptyHint As String = ""

    Private Const TileMinW As Integer = 168
    Private Const TileH As Integer = 156
    Private Const Gap As Integer = 8

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw Or
                 ControlStyles.Selectable, True)
        AutoScroll = True
        TabStop = True
        BackColor = Theme.N0
        AccessibleRole = AccessibleRole.List
        AccessibleName = "Backup files"
    End Sub

    Public ReadOnly Property Selected As FileInfo
        Get
            Return _selected
        End Get
    End Property

    Public ReadOnly Property ShownCount As Integer
        Get
            Return _shown.Count
        End Get
    End Property

    Public Sub SetEmptyText(title As String, hint As String)
        _emptyTitle = title
        _emptyHint = hint
        Invalidate()
    End Sub

    Public Sub SetFiles(files As IEnumerable(Of FileInfo))
        _all.Clear()
        _all.AddRange(files)
        ApplyFilter()
    End Sub

    ''' <summary>Shows only files whose name or date contains the text.</summary>
    Public Sub SetFilter(text As String)
        _filter = If(text, "").Trim()
        ApplyFilter()
    End Sub

    ''' <summary>Selects a file by its full path (nothing happens if it is not shown).</summary>
    Public Sub SelectPath(fullPath As String)
        Dim i As Integer = _shown.FindIndex(Function(f) String.Equals(f.FullName, fullPath, StringComparison.OrdinalIgnoreCase))
        If i >= 0 Then SelectAt(i)
    End Sub

    Private Sub ApplyFilter()
        _shown = _all.Where(
            Function(f) _filter = "" OrElse
                        f.Name.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0 OrElse
                        DateText(f).IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList()
        _hover = -1
        ' A file that is no longer on screen must not stay selected: Restore
        ' would then act on something the person cannot see.
        If _selected IsNot Nothing AndAlso Not _shown.Contains(_selected) Then
            _selected = Nothing
            RaiseEvent SelectionChanged()
        End If
        AutoScrollPosition = New Point(0, 0)
        UpdateScroll()
        Invalidate()
    End Sub

    Private Shared Function DateText(f As FileInfo) As String
        Return f.LastWriteTime.ToString("MMM d, yyyy  h:mm tt")
    End Function

    Public Shared Function SizeText(bytes As Long) As String
        If bytes >= 1048576 Then Return (bytes / 1048576.0).ToString("0.0") & " MB"
        Return Math.Max(1, bytes \ 1024).ToString("N0") & " KB"
    End Function

    ' ── Layout ───────────────────────────────────────────────────────────────
    Private ReadOnly Property Columns As Integer
        Get
            Return Math.Max(1, (ClientSize.Width - Gap) \ (TileMinW + Gap))
        End Get
    End Property

    ' Position in the scrolled content (add AutoScrollPosition for the screen).
    Private Function TileRect(i As Integer) As Rectangle
        Dim cols As Integer = Columns
        ' Few files: keep their natural width instead of stretching.
        Dim w As Integer = If(_shown.Count >= cols, (ClientSize.Width - Gap * (cols + 1)) \ cols, TileMinW + 12)
        Return New Rectangle(Gap + (i Mod cols) * (w + Gap), Gap + (i \ cols) * (TileH + Gap), w, TileH)
    End Function

    Private Function HitTest(p As Point) As Integer
        Dim c As New Point(p.X, p.Y - AutoScrollPosition.Y)
        For i As Integer = 0 To _shown.Count - 1
            If TileRect(i).Contains(c) Then Return i
        Next
        Return -1
    End Function

    Private Sub UpdateScroll()
        Dim rows As Integer = CInt(Math.Ceiling(_shown.Count / CDbl(Columns)))
        AutoScrollMinSize = New Size(0, If(_shown.Count = 0, 0, rows * (TileH + Gap) + Gap))
    End Sub

    Protected Overrides Sub OnResize(e As EventArgs)
        MyBase.OnResize(e)
        UpdateScroll()
    End Sub

    Protected Overrides Sub OnScroll(se As ScrollEventArgs)
        MyBase.OnScroll(se)
        Invalidate()
    End Sub

    ' ── Selection ────────────────────────────────────────────────────────────
    Private Sub SelectAt(i As Integer)
        If i < 0 OrElse i >= _shown.Count Then Return
        If _selected IsNot _shown(i) Then
            _selected = _shown(i)
            AccessibleDescription = _selected.Name & " selected"
            RaiseEvent SelectionChanged()
        End If
        ' Keep it in view.
        Dim r = TileRect(i)
        Dim top As Integer = -AutoScrollPosition.Y
        If r.Top - Gap < top Then
            AutoScrollPosition = New Point(0, r.Top - Gap)
        ElseIf r.Bottom + Gap > top + ClientSize.Height Then
            AutoScrollPosition = New Point(0, r.Bottom + Gap - ClientSize.Height)
        End If
        Invalidate()
    End Sub

    Protected Overrides Sub OnMouseDown(e As MouseEventArgs)
        MyBase.OnMouseDown(e)
        Focus()
        If e.Button = MouseButtons.Left Then SelectAt(HitTest(e.Location))
    End Sub

    Protected Overrides Sub OnMouseDoubleClick(e As MouseEventArgs)
        MyBase.OnMouseDoubleClick(e)
        Dim i As Integer = HitTest(e.Location)
        If i >= 0 AndAlso e.Button = MouseButtons.Left Then RaiseEvent FileActivated(_shown(i))
    End Sub

    Protected Overrides Sub OnMouseMove(e As MouseEventArgs)
        MyBase.OnMouseMove(e)
        Dim i As Integer = HitTest(e.Location)
        If i = _hover Then Return
        _hover = i
        Cursor = If(i >= 0, Cursors.Hand, Cursors.Default)
        Tips.Set(Me, If(i >= 0, _shown(i).Name, ""))
        Invalidate()
    End Sub

    Protected Overrides Sub OnMouseLeave(e As EventArgs)
        MyBase.OnMouseLeave(e)
        _hover = -1
        Invalidate()
    End Sub

    Protected Overrides Sub OnGotFocus(e As EventArgs)
        MyBase.OnGotFocus(e)
        Invalidate()
    End Sub

    Protected Overrides Sub OnLostFocus(e As EventArgs)
        MyBase.OnLostFocus(e)
        Invalidate()
    End Sub

    Protected Overrides Function IsInputKey(keyData As Keys) As Boolean
        Select Case keyData
            Case Keys.Left, Keys.Right, Keys.Up, Keys.Down, Keys.Home, Keys.End, Keys.Enter : Return True
        End Select
        Return MyBase.IsInputKey(keyData)
    End Function

    Protected Overrides Sub OnKeyDown(e As KeyEventArgs)
        MyBase.OnKeyDown(e)
        If _shown.Count = 0 Then Return
        Dim cur As Integer = If(_selected Is Nothing, -1, _shown.IndexOf(_selected))
        Dim target As Integer
        Select Case e.KeyCode
            Case Keys.Left : target = cur - 1
            Case Keys.Right : target = cur + 1
            Case Keys.Up : target = cur - Columns
            Case Keys.Down : target = If(cur < 0, 0, cur + Columns)
            Case Keys.Home : target = 0
            Case Keys.End : target = _shown.Count - 1
            Case Keys.Enter
                If cur >= 0 Then RaiseEvent FileActivated(_shown(cur))
                e.Handled = True
                Return
            Case Else : Return
        End Select
        e.Handled = True
        If target >= 0 AndAlso target < _shown.Count Then SelectAt(target)
    End Sub

    ' ── Paint ────────────────────────────────────────────────────────────────
    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.Clear(BackColor)
        If _shown.Count = 0 Then
            If _all.Count = 0 Then
                EmptyState.DrawEmpty(g, ClientRectangle, Icons.Folder, _emptyTitle, _emptyHint)
            Else
                EmptyState.DrawEmpty(g, ClientRectangle, Icons.Search, "No backup matches", "Try another name or date.")
            End If
            Return
        End If

        Surface.HighQuality(g)
        Const centred As TextFormatFlags = TextFormatFlags.HorizontalCenter Or TextFormatFlags.NoPrefix
        For i As Integer = 0 To _shown.Count - 1
            Dim r = TileRect(i)
            r.Offset(0, AutoScrollPosition.Y)
            If r.Bottom < 0 OrElse r.Top > ClientSize.Height Then Continue For
            Dim f = _shown(i)
            Dim isSel As Boolean = f Is _selected

            If isSel Then
                Surface.Fill(g, r, Theme.RadiusMd, Theme.Brand50)
                Surface.Stroke(g, r, Theme.RadiusMd, Theme.Brand600, If(Focused, 2.0F, 1.5F))
            Else
                Surface.Fill(g, r, Theme.RadiusMd, If(i = _hover, Theme.N50, Theme.N0))
                Surface.Stroke(g, r, Theme.RadiusMd, Theme.N200)
            End If

            ' A page with its type, so it reads as a file at a glance.
            DrawFileIcon(g, New Rectangle(r.Left + (r.Width - 40) \ 2, r.Top + 12, 40, 50), isSel)
            TextRenderer.DrawText(g, TwoLines(f.Name, r.Width - 22), Theme.FontBodyStrong,
                New Rectangle(r.Left + 8, r.Top + 68, r.Width - 16, 38), Theme.N900,
                centred Or TextFormatFlags.WordBreak Or TextFormatFlags.TextBoxControl Or TextFormatFlags.EndEllipsis)
            TextRenderer.DrawText(g, DateText(f), Theme.FontSmall,
                New Rectangle(r.Left + 4, r.Top + 110, r.Width - 8, 18), Theme.N600, centred Or TextFormatFlags.EndEllipsis)
            TextRenderer.DrawText(g, SizeText(f.Length), Theme.FontSmall,
                New Rectangle(r.Left + 4, r.Top + 128, r.Width - 8, 18), Theme.N500, centred)
        Next
    End Sub

    ' A long name breaks after an underscore, so the date and time in a backup's
    ' name are not cut in the middle of a number.
    Private Shared Function TwoLines(name As String, width As Integer) As String
        If TextRenderer.MeasureText(name, Theme.FontBodyStrong).Width <= width Then Return name
        Dim i As Integer = name.LastIndexOf("_"c)
        While i > 0
            If TextRenderer.MeasureText(name.Substring(0, i + 1), Theme.FontBodyStrong).Width <= width Then
                Return name.Substring(0, i + 1) & vbCrLf & name.Substring(i + 1)
            End If
            i = name.LastIndexOf("_"c, i - 1)
        End While
        Return name
    End Function

    Private Shared Sub DrawFileIcon(g As Graphics, r As Rectangle, active As Boolean)
        Const Fold As Integer = 12
        Dim outline As Point() = {
            New Point(r.Left, r.Top), New Point(r.Right - Fold, r.Top), New Point(r.Right, r.Top + Fold),
            New Point(r.Right, r.Bottom), New Point(r.Left, r.Bottom)}
        Using br As New SolidBrush(If(active, Theme.N0, Theme.N50)), pen As New Pen(Theme.N400, 1.2F)
            g.FillPolygon(br, outline)
            g.DrawPolygon(pen, outline)
            g.DrawLines(pen, New Point() {New Point(r.Right - Fold, r.Top), New Point(r.Right - Fold, r.Top + Fold),
                                          New Point(r.Right, r.Top + Fold)})
        End Using
        Dim tag As New Rectangle(r.Left - 4, r.Bottom - 22, 34, 16)
        Surface.Fill(g, tag, Theme.RadiusXs, Theme.Brand600)
        TextRenderer.DrawText(g, "SQL", Theme.Semibold(7.5F), tag, Theme.N0,
                              TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPrefix Or TextFormatFlags.NoPadding)
    End Sub
End Class
