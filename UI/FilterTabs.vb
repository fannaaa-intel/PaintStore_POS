Imports System.ComponentModel
Imports System.Drawing
Imports System.Windows.Forms

' =============================================================================
'  FilterTabs  —  a row of status/category chips where one is selected
'  ("All · Completed · Partial · On Hold ..."). Replaces the per-screen
'  hand-painted tab buttons. Selected = Brand600 fill + white text; others
'  are N100 chips that tint on hover (Motion.Fast). Never takes focus, so a
'  barcode scan or a typed search keeps its caret.
'
'      Dim tabs As New FilterTabs({"All", "Completed", "On Hold"})
'      AddHandler tabs.SelectedChanged, Sub(s, i) Reload(tabs.SelectedText)
' =============================================================================
<DesignerCategory("Code")>
Public Class FilterTabs
    Inherits Control

    Public Event SelectedChanged(sender As Object, index As Integer)

    Private ReadOnly _items As New List(Of String)
    Private _selected As Integer
    Private _hover As Integer = -1
    Private _hoverT As Double() = {}
    Private _rects As New List(Of Rectangle)

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw Or
                 ControlStyles.SupportsTransparentBackColor, True)
        SetStyle(ControlStyles.Selectable, False)
        TabStop = False
        Font = Theme.FontBody
        Height = Theme.ButtonSmH
        Cursor = Cursors.Hand
    End Sub

    Public Sub New(items As IEnumerable(Of String), Optional selected As Integer = 0)
        Me.New()
        _items.AddRange(items)
        _selected = Math.Max(0, Math.Min(selected, _items.Count - 1))
        _hoverT = New Double(_items.Count - 1) {}
        Measure()
    End Sub

    Public ReadOnly Property Items As IList(Of String)
        Get
            Return _items.AsReadOnly()
        End Get
    End Property

    Public Property SelectedIndex As Integer
        Get
            Return _selected
        End Get
        Set(value As Integer)
            If value < 0 OrElse value >= _items.Count OrElse value = _selected Then Return
            _selected = value
            Invalidate()
            RaiseEvent SelectedChanged(Me, value)
        End Set
    End Property

    Public ReadOnly Property SelectedText As String
        Get
            Return If(_selected >= 0 AndAlso _selected < _items.Count, _items(_selected), "")
        End Get
    End Property

    ''' <summary>Width the chips need (the control sizes itself to it).</summary>
    Public ReadOnly Property NeededWidth As Integer
        Get
            Return If(_rects.Count = 0, 0, _rects(_rects.Count - 1).Right + 1)
        End Get
    End Property

    Private Sub Measure()
        _rects = New List(Of Rectangle)
        Dim x As Integer = 0
        For Each it In _items
            Dim w As Integer = Math.Max(56, Surface.TextWidth(it, Theme.FontBodyStrong) + Theme.S3 * 2)
            _rects.Add(New Rectangle(x, 0, w, Height - 1))
            x += w + Theme.S1 + 2
        Next
        Width = Math.Max(1, NeededWidth)
    End Sub

    Protected Overrides Sub OnSizeChanged(e As EventArgs)
        MyBase.OnSizeChanged(e)
        For i = 0 To _rects.Count - 1
            Dim r = _rects(i)
            _rects(i) = New Rectangle(r.X, 0, r.Width, Height - 1)
        Next
    End Sub

    Private Function HitTest(p As Point) As Integer
        For i = 0 To _rects.Count - 1
            If _rects(i).Contains(p) Then Return i
        Next
        Return -1
    End Function

    Protected Overrides Sub OnMouseMove(e As MouseEventArgs)
        MyBase.OnMouseMove(e)
        Dim i = HitTest(e.Location)
        If i = _hover Then Return
        Dim old = _hover
        _hover = i
        Cursor = If(i >= 0, Cursors.Hand, Cursors.Default)
        AnimateHover(old, 0.0)
        AnimateHover(i, 1.0)
    End Sub

    Protected Overrides Sub OnMouseLeave(e As EventArgs)
        MyBase.OnMouseLeave(e)
        Dim old = _hover
        _hover = -1
        AnimateHover(old, 0.0)
    End Sub

    Private Sub AnimateHover(i As Integer, target As Double)
        If i < 0 OrElse i >= _hoverT.Length Then Return
        Dim from As Double = _hoverT(i)
        Motion.Run(Motion.Fast, Sub(t)
                                    If i < _hoverT.Length Then _hoverT(i) = Motion.Lerp(from, target, t)
                                    Invalidate()
                                End Sub, owner:=Me, key:="hover" & i)
    End Sub

    Protected Overrides Sub OnMouseClick(e As MouseEventArgs)
        MyBase.OnMouseClick(e)
        Dim i = HitTest(e.Location)
        If i >= 0 Then SelectedIndex = i
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        Using br As New SolidBrush(Motion.BackOf(If(Parent, CType(Me, Control))))
            g.FillRectangle(br, ClientRectangle)
        End Using
        Surface.HighQuality(g)
        For i = 0 To _rects.Count - 1
            Dim r = _rects(i)
            Dim sel As Boolean = (i = _selected)
            Dim fill As Color = If(sel, Theme.Brand600, Theme.Mix(Theme.N100, Theme.Brand50, _hoverT(i)))
            Dim fore As Color = If(sel, Theme.N0, Theme.Mix(Theme.N700, Theme.Brand800, _hoverT(i)))
            Surface.Fill(g, r, Theme.RadiusMd, fill)
            TextRenderer.DrawText(g, _items(i), If(sel, Theme.FontBodyStrong, Theme.FontBody), r, fore, Surface.TextCenter)
        Next
    End Sub
End Class
