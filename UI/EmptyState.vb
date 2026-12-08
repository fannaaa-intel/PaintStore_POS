Imports System.ComponentModel
Imports System.Drawing
Imports System.Windows.Forms

' =============================================================================
'  EmptyState  —  centred icon (N300), title (BodyStrong N700), one-line hint
'  (Small N500) and an optional action button. CardTableBody.EmptyText is
'  painted through EmptyState.Paint so every empty table reads the same.
' =============================================================================
<DesignerCategory("Code")>
Public Class EmptyState
    Inherits Control

    Private _glyph As String = Icons.List
    Private _title As String = "Nothing here yet"
    Private _hint As String = ""
    Private _action As AppButton

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw, True)
        BackColor = Theme.N0
        TabStop = False
    End Sub

    Public Shared Function Create(title As String, Optional hint As String = "",
                                  Optional glyph As String = Nothing) As EmptyState
        Return New EmptyState With {.Title = title, .Hint = hint, .Glyph = If(glyph, Icons.List)}
    End Function

    Public Property Glyph As String
        Get
            Return _glyph
        End Get
        Set(value As String)
            _glyph = If(value, "")
            Invalidate()
        End Set
    End Property

    Public Property Title As String
        Get
            Return _title
        End Get
        Set(value As String)
            _title = If(value, "")
            Invalidate()
        End Set
    End Property

    Public Property Hint As String
        Get
            Return _hint
        End Get
        Set(value As String)
            _hint = If(value, "")
            Invalidate()
        End Set
    End Property

    ''' <summary>Adds a Secondary action button under the hint.</summary>
    Public Sub SetAction(text As String, onClick As EventHandler)
        If _action IsNot Nothing Then
            Controls.Remove(_action)
            _action.Dispose()
        End If
        _action = AppButton.Create(text, ButtonVariant.Secondary, "", onClick, AppButtonSize.Sm)
        Controls.Add(_action)
        LayoutAction()
    End Sub

    Protected Overrides Sub OnResize(e As EventArgs)
        MyBase.OnResize(e)
        LayoutAction()
    End Sub

    Private Sub LayoutAction()
        If _action Is Nothing Then Return
        Dim block = BlockRect(ClientRectangle, _hint <> "", True)
        _action.Location = New Point((Width - _action.Width) \ 2, block.Bottom - _action.Height)
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        e.Graphics.Clear(BackColor)
        DrawEmpty(e.Graphics, ClientRectangle, _glyph, _title, _hint, _action IsNot Nothing)
    End Sub

    Private Shared Function BlockRect(area As Rectangle, hasHint As Boolean, hasAction As Boolean) As Rectangle
        Dim h As Integer = 40 + 8 + 20 + If(hasHint, 20, 0) + If(hasAction, Theme.S3 + Theme.ButtonSmH, 0)
        Return New Rectangle(area.X, area.Y + Math.Max(0, (area.Height - h) \ 2), area.Width, h)
    End Function

    ''' <summary>Paints an empty state centred in area (for painted tables).</summary>
    Public Shared Sub DrawEmpty(g As Graphics, area As Rectangle, glyph As String, title As String,
                                    Optional hint As String = "", Optional reserveAction As Boolean = False)
        If area.Width < 60 OrElse area.Height < 40 Then Return
        Dim block = BlockRect(area, hint <> "", reserveAction)
        Dim y As Integer = block.Y
        ' Very short hosts (a 2-row card) show just the title line.
        If area.Height >= 110 AndAlso Not String.IsNullOrEmpty(glyph) Then
            Icons.Draw(g, glyph, New Rectangle(area.X, y, area.Width, 40), Theme.N300, 32)
            y += 48
        Else
            y = area.Y + (area.Height - 20 - If(hint <> "", 20, 0)) \ 2
        End If
        TextRenderer.DrawText(g, title, Theme.FontBodyStrong, New Rectangle(area.X + 8, y, area.Width - 16, 20),
                              Theme.N700, Surface.TextCenter)
        y += 20
        If hint <> "" Then
            TextRenderer.DrawText(g, hint, Theme.FontSmall, New Rectangle(area.X + 8, y, area.Width - 16, 20),
                                  Theme.N500, Surface.TextCenter)
        End If
    End Sub
End Class
