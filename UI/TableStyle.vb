Imports System.ComponentModel
Imports System.Drawing
Imports System.Runtime.CompilerServices
Imports System.Windows.Forms

' =============================================================================
'  TableStyle  —  one look for the hand-built tables (there are no grids).
'
'  * header band N100, H3 uppercase N600, Theme.HeaderRowH, docked top
'  * two row heights only: Theme.RowH (standard) / Theme.RowHTall (thumbnail
'    or two lines)
'  * row hover fades in over Motion.Fast and follows the pointer across the
'    row's child labels (a plain MouseLeave fires on every child)
'  * selected: Brand50 fill + 3 px Brand600 leading bar
'  * freshly loaded rows fade in once (Motion.Reveal)
' =============================================================================
Public NotInheritable Class TableStyle

    Private Sub New()
    End Sub

    Public Shared ReadOnly Property HeaderFont As Font
        Get
            Return Theme.FontH3
        End Get
    End Property

    ''' <summary>An uppercase header label.</summary>
    Public Shared Function HeaderLabel(text As String, Optional align As ContentAlignment = ContentAlignment.MiddleLeft) As Label
        Return New Label With {
            .Text = If(text, "").ToUpperInvariant(), .Font = HeaderFont, .ForeColor = Theme.N600,
            .BackColor = Theme.Clear, .TextAlign = align, .AutoSize = False, .UseMnemonic = False}
    End Function

    ''' <summary>Styles a header strip in place.</summary>
    Public Shared Sub StyleHeader(band As Control)
        band.BackColor = Theme.N100
        band.Height = Theme.HeaderRowH
        For Each c As Control In band.Controls
            If TypeOf c Is Label Then
                c.Font = HeaderFont
                c.ForeColor = Theme.N600
                c.Text = c.Text.ToUpperInvariant()
            End If
        Next
    End Sub

    ' ── Row hover ────────────────────────────────────────────────────────────
    Private Class RowState
        Public Normal As Color
        Public Hover As Color
        Public Selected As Boolean
        Public Inside As Boolean
    End Class

    Private Shared ReadOnly _rows As New ConditionalWeakTable(Of Control, RowState)
    Private Shared _watch As Timer
    Private Shared ReadOnly _hot As New List(Of Control)

    ''' <summary>
    ''' Smooth hover on a row panel. Children keep showing the row colour
    ''' (their BackColor is made transparent when it matched the row).
    ''' </summary>
    Public Shared Sub AttachRowHover(row As Control, Optional normal As Color? = Nothing,
                                     Optional hover As Color? = Nothing)
        If row Is Nothing Then Return
        Dim st As RowState = Nothing
        If _rows.TryGetValue(row, st) Then
            st.Normal = If(normal, st.Normal)
            st.Hover = If(hover, st.Hover)
            Return
        End If
        st = New RowState With {.Normal = If(normal, row.BackColor), .Hover = If(hover, Theme.RowHover)}
        _rows.Add(row, st)
        HookTree(row, row)
        AddHandler row.ControlAdded, Sub(s, e) HookTree(row, e.Control)
    End Sub

    Private Shared Sub HookTree(row As Control, c As Control)
        If c IsNot row Then
            Dim st As RowState = Nothing
            If _rows.TryGetValue(row, st) AndAlso c.BackColor.ToArgb() = st.Normal.ToArgb() AndAlso
               Not TypeOf c Is TextBoxBase AndAlso Not TypeOf c Is ButtonBase Then
                Try
                    c.BackColor = Theme.Clear
                Catch
                    ' Control does not support a transparent back colour.
                End Try
            End If
        End If
        AddHandler c.MouseEnter, Sub() Enter(row)
        For Each child As Control In c.Controls
            HookTree(row, child)
        Next
    End Sub

    Private Shared Sub Enter(row As Control)
        Dim st As RowState = Nothing
        If Not _rows.TryGetValue(row, st) OrElse st.Inside Then Return
        st.Inside = True
        If Not st.Selected Then Motion.FadeBack(row, st.Hover)
        If Not _hot.Contains(row) Then _hot.Add(row)
        If _watch Is Nothing Then
            _watch = New Timer With {.Interval = 50}
            AddHandler _watch.Tick, AddressOf CheckLeave
        End If
        _watch.Start()
    End Sub

    ' The pointer left a row when it is no longer inside the row's bounds
    ' (moving onto a child label does not count).
    Private Shared Sub CheckLeave(sender As Object, e As EventArgs)
        Dim pos As Point = Cursor.Position
        For i As Integer = _hot.Count - 1 To 0 Step -1
            Dim row = _hot(i)
            If row.IsDisposed OrElse Not row.Visible OrElse
               Not row.RectangleToScreen(row.ClientRectangle).Contains(pos) Then
                _hot.RemoveAt(i)
                Dim st As RowState = Nothing
                If _rows.TryGetValue(row, st) Then
                    st.Inside = False
                    If Not row.IsDisposed AndAlso Not st.Selected Then Motion.FadeBack(row, st.Normal)
                End If
            End If
        Next
        If _hot.Count = 0 Then _watch.Stop()
    End Sub

    ''' <summary>Selected rows: Brand50 fill + 3 px Brand600 bar (painted).</summary>
    Public Shared Sub SetSelected(row As Control, selected As Boolean)
        Dim st As RowState = Nothing
        If Not _rows.TryGetValue(row, st) Then
            AttachRowHover(row)
            _rows.TryGetValue(row, st)
        End If
        If st.Selected = selected Then Return
        If selected AndAlso st.Selected = False Then AddHandler row.Paint, AddressOf PaintSelectedBar
        st.Selected = selected
        Motion.FadeBack(row, If(selected, Theme.SelectedFill, If(st.Inside, st.Hover, st.Normal)))
        row.Invalidate()
    End Sub

    Private Shared Sub PaintSelectedBar(sender As Object, e As PaintEventArgs)
        Dim row = CType(sender, Control)
        Dim st As RowState = Nothing
        If Not _rows.TryGetValue(row, st) OrElse Not st.Selected Then Return
        Using br As New SolidBrush(Theme.SelectedBar)
            e.Graphics.FillRectangle(br, 0, 0, 3, row.Height)
        End Using
    End Sub

    ''' <summary>Bottom divider line (N150) on a row panel.</summary>
    Public Shared Sub AttachDivider(row As Control)
        AddHandler row.Paint, Sub(s, e)
                                  Using pen As New Pen(Theme.RowDivider)
                                      e.Graphics.DrawLine(pen, 0, row.Height - 1, row.Width, row.Height - 1)
                                  End Using
                              End Sub
    End Sub

    ''' <summary>Fades freshly loaded rows in (read-only lists only).</summary>
    Public Shared Sub RevealRows(host As Control)
        Motion.Reveal(host)
    End Sub
End Class

' =============================================================================
'  Pager  —  "Showing 51–100 of 1,234" · ‹ 1 2 3 … ›
'  Only presentation: the screen keeps its own page size and query, and
'  reloads in its PageChanged handler.
' =============================================================================
<DesignerCategory("Code")>
Public Class Pager
    Inherits Panel

    Private _page As Integer = 1
    Private _pageSize As Integer = 50
    Private _total As Integer
    Private ReadOnly _summary As Label
    Private ReadOnly _buttons As FlowLayoutPanel

    Public Event PageChanged(sender As Object, page As Integer)

    Public Sub New()
        DoubleBuffered = True
        BackColor = Theme.N0
        Height = Theme.Dense(48, 42)
        Padding = New Padding(Theme.S4, 0, Theme.S3, 0)
        _summary = New Label With {.Dock = DockStyle.Left, .AutoSize = False, .Width = 260, .Font = Theme.FontSmall,
                                   .ForeColor = Theme.N600, .TextAlign = ContentAlignment.MiddleLeft, .BackColor = Theme.Clear}
        _buttons = New FlowLayoutPanel With {.Dock = DockStyle.Right, .AutoSize = True, .WrapContents = False,
                                             .FlowDirection = FlowDirection.LeftToRight, .BackColor = Theme.Clear,
                                             .Padding = New Padding(0, (Height - Theme.ButtonSmH) \ 2, 0, 0)}
        Controls.Add(_buttons)
        Controls.Add(_summary)
    End Sub

    Public Property PageSize As Integer
        Get
            Return _pageSize
        End Get
        Set(value As Integer)
            _pageSize = Math.Max(1, value)
            Rebuild()
        End Set
    End Property

    Public ReadOnly Property PageCount As Integer
        Get
            Return Math.Max(1, CInt(Math.Ceiling(_total / CDbl(_pageSize))))
        End Get
    End Property

    Public Property Page As Integer
        Get
            Return _page
        End Get
        Set(value As Integer)
            _page = Math.Max(1, Math.Min(value, PageCount))
            Rebuild()
        End Set
    End Property

    Public Sub SetTotal(total As Integer, Optional page As Integer = -1)
        _total = Math.Max(0, total)
        If page > 0 Then _page = page
        _page = Math.Max(1, Math.Min(_page, PageCount))
        Rebuild()
    End Sub

    Private Sub Rebuild()
        Dim first As Integer = If(_total = 0, 0, (_page - 1) * _pageSize + 1)
        Dim last As Integer = Math.Min(_total, _page * _pageSize)
        _summary.Text = If(_total = 0, "No records",
            "Showing " & first.ToString("N0") & ChrW(&H2013) & last.ToString("N0") & " of " & _total.ToString("N0"))

        _buttons.SuspendLayout()
        For Each c As Control In _buttons.Controls.Cast(Of Control).ToList()
            c.Dispose()
        Next
        _buttons.Controls.Clear()
        If PageCount > 1 Then
            AddNav(Icons.ChevronLeft, "Previous page", _page - 1, _page > 1)
            For Each p In PageList()
                If p = 0 Then
                    _buttons.Controls.Add(New Label With {.Text = ChrW(&H2026), .AutoSize = False, .Size = New Size(20, Theme.ButtonSmH),
                                                          .TextAlign = ContentAlignment.MiddleCenter, .ForeColor = Theme.N500})
                Else
                    Dim b = AppButton.Create(p.ToString(), If(p = _page, ButtonVariant.Primary, ButtonVariant.Ghost),
                                             "", Nothing, AppButtonSize.Sm)
                    b.Width = b.CompactWidth()
                    b.Margin = New Padding(2, 0, 2, 0)
                    Dim target As Integer = p
                    AddHandler b.Click, Sub() GoTo_(target)
                    _buttons.Controls.Add(b)
                End If
            Next
            AddNav(Icons.ChevronRight, "Next page", _page + 1, _page < PageCount)
        End If
        _buttons.ResumeLayout()
    End Sub

    Private Sub AddNav(glyph As String, tip As String, target As Integer, enabled As Boolean)
        Dim b = AppButton.IconOnly(glyph, tip, ButtonVariant.Ghost, Nothing, Theme.ButtonSmH)
        b.Enabled = enabled
        b.Margin = New Padding(2, 0, 2, 0)
        AddHandler b.Click, Sub() GoTo_(target)
        _buttons.Controls.Add(b)
    End Sub

    ' 1 … 4 5 6 … 20   (0 = ellipsis)
    Private Function PageList() As List(Of Integer)
        Dim n As Integer = PageCount
        Dim res As New List(Of Integer)
        For p As Integer = 1 To n
            If p = 1 OrElse p = n OrElse Math.Abs(p - _page) <= 1 Then
                If res.Count > 0 AndAlso res(res.Count - 1) <> 0 AndAlso p - res(res.Count - 1) > 1 Then res.Add(0)
                res.Add(p)
            End If
        Next
        Return res
    End Function

    Private Sub GoTo_(p As Integer)
        p = Math.Max(1, Math.Min(p, PageCount))
        If p = _page Then Return
        _page = p
        Rebuild()
        RaiseEvent PageChanged(Me, p)
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        MyBase.OnPaint(e)
        Using pen As New Pen(Theme.N200)
            e.Graphics.DrawLine(pen, 0, 0, Width, 0)
        End Using
    End Sub
End Class
