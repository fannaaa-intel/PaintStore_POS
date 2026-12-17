Imports System.ComponentModel
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Drawing.Imaging
Imports System.IO
Imports System.Windows.Forms

' =============================================================================
'  SignaturePad  —  sign with the mouse, a pen or a finger.
'
'      Dim pad As New SignaturePad With {.Size = New Size(360, 130)}
'      pad.LoadPng(bytes)          ' show a saved signature (it can be signed over)
'      AddHandler pad.Changed, ...  ' after every stroke, Undo and Clear
'      Dim png = pad.ToPng()        ' Nothing when the pad is empty
'
'  Ink is drawn live into a 2x bitmap (crisp when printed), with the stroke a
'  little thinner where the hand moves fast, like a real pen. ToPng crops to
'  the ink on a transparent background, so it sits on any page.
' =============================================================================
<DesignerCategory("Code")>
Public Class SignaturePad
    Inherits Control

    Private Const K As Single = 2.0F                 ' backing bitmap scale
    Private Shared ReadOnly InkColor As Color = Theme.FromRgb(27, 42, 74)    ' blue-black pen
    Private Const MaxW As Single = 3.0F, MinW As Single = 1.3F

    Private _ink As Bitmap
    Private _base As Image                            ' a loaded signature, under the strokes
    Private ReadOnly _strokes As New List(Of List(Of (p As PointF, w As Single)))
    Private _current As List(Of (p As PointF, w As Single))
    Private _lastW As Single = MaxW
    Private _hot As Boolean

    ''' <summary>Raised after a stroke ends, and on Undo / Clear / LoadPng.</summary>
    Public Event Changed As EventHandler

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw Or
                 ControlStyles.Selectable, True)
        DoubleBuffered = True
        BackColor = Theme.N0
        Cursor = Cursors.Cross
        Size = New Size(360, 130)
    End Sub

    ''' <summary>The colour around the pad's rounded corners.</summary>
    Public Property SurfaceColor As Color = Theme.N0

    ''' <summary>The hint shown while the pad is empty.</summary>
    Public Property Hint As String = "Sign here with the mouse or a pen"

    Public ReadOnly Property HasInk As Boolean
        Get
            Return _base IsNot Nothing OrElse _strokes.Count > 0
        End Get
    End Property

    Public ReadOnly Property CanUndo As Boolean
        Get
            Return _strokes.Count > 0
        End Get
    End Property

    Public Sub Clear()
        _strokes.Clear()
        If _base IsNot Nothing Then _base.Dispose()
        _base = Nothing
        Redraw()
        RaiseEvent Changed(Me, EventArgs.Empty)
    End Sub

    Public Sub Undo()
        If _strokes.Count = 0 Then Return
        _strokes.RemoveAt(_strokes.Count - 1)
        Redraw()
        RaiseEvent Changed(Me, EventArgs.Empty)
    End Sub

    ''' <summary>Shows a saved signature (PNG bytes); Nothing or empty clears.</summary>
    Public Sub LoadPng(bytes As Byte())
        _strokes.Clear()
        If _base IsNot Nothing Then _base.Dispose()
        _base = Nothing
        If bytes IsNot Nothing AndAlso bytes.Length > 0 Then
            Try
                Using ms As New MemoryStream(bytes)
                    Using img = Image.FromStream(ms)
                        _base = New Bitmap(img)
                    End Using
                End Using
            Catch ex As Exception
                ErrorLog.Write("SignaturePad.LoadPng", ex)
            End Try
        End If
        Redraw()
        RaiseEvent Changed(Me, EventArgs.Empty)
    End Sub

    ''' <summary>The ink, cropped, on a transparent background; Nothing if empty.</summary>
    Public Function ToImage() As Bitmap
        If Not HasInk OrElse _ink Is Nothing Then Return Nothing
        Dim r As Rectangle = InkBounds(_ink)
        If r.Width <= 0 OrElse r.Height <= 0 Then Return Nothing
        r.Inflate(CInt(6 * K), CInt(6 * K))
        r.Intersect(New Rectangle(0, 0, _ink.Width, _ink.Height))
        Return _ink.Clone(r, PixelFormat.Format32bppArgb)
    End Function

    Public Function ToPng() As Byte()
        Using img = ToImage()
            If img Is Nothing Then Return Nothing
            Using ms As New MemoryStream()
                img.Save(ms, ImageFormat.Png)
                Return ms.ToArray()
            End Using
        End Using
    End Function

    ' ── Drawing ──────────────────────────────────────────────────────────────
    Private Sub EnsureInk()
        Dim w As Integer = Math.Max(1, CInt(ClientSize.Width * K))
        Dim h As Integer = Math.Max(1, CInt(ClientSize.Height * K))
        If _ink IsNot Nothing AndAlso _ink.Width = w AndAlso _ink.Height = h Then Return
        If _ink IsNot Nothing Then _ink.Dispose()
        _ink = New Bitmap(w, h, PixelFormat.Format32bppPArgb)
        Redraw()
    End Sub

    ' Re-renders the base signature and every stroke into the ink bitmap.
    Private Sub Redraw()
        If _ink Is Nothing Then
            Invalidate()
            Return
        End If
        Using g = Graphics.FromImage(_ink)
            g.Clear(Color.Transparent)
            g.SmoothingMode = SmoothingMode.AntiAlias
            g.InterpolationMode = InterpolationMode.HighQualityBicubic
            If _base IsNot Nothing Then
                ' Fit inside the pad (above the sign line), centred.
                Dim area As New RectangleF(12 * K, 8 * K, _ink.Width - 24 * K, _ink.Height - 26 * K)
                Dim sc As Single = Math.Min(1.0F, Math.Min(area.Width / _base.Width, area.Height / _base.Height))
                Dim dw As Single = _base.Width * sc, dh As Single = _base.Height * sc
                g.DrawImage(_base, area.X + (area.Width - dw) / 2, area.Bottom - dh, dw, dh)
            End If
            For Each st In _strokes
                DrawStroke(g, st, 0)
            Next
        End Using
        Invalidate()
    End Sub

    ' Smooth stroke: quadratic curves through segment midpoints, width eased
    ' along the way. from = first segment index to draw (live drawing).
    Private Shared Sub DrawStroke(g As Graphics, st As List(Of (p As PointF, w As Single)), from As Integer)
        If st.Count = 1 Then
            Dim d As Single = st(0).w * K
            Using br As New SolidBrush(InkColor)
                g.FillEllipse(br, st(0).p.X * K - d / 2, st(0).p.Y * K - d / 2, d, d)
            End Using
            Return
        End If
        For i As Integer = Math.Max(1, from) To st.Count - 1
            Dim p0 = st(i - 1).p, p1 = st(i).p
            Dim prevMid As PointF = If(i >= 2, Mid(st(i - 2).p, p0), p0)
            Dim mid1 As PointF = Mid(p0, p1)
            Using pen As New Pen(InkColor, (st(i - 1).w + st(i).w) / 2 * K)
                pen.StartCap = LineCap.Round : pen.EndCap = LineCap.Round : pen.LineJoin = LineJoin.Round
                ' Quadratic (prevMid -> p0 -> mid1) as a cubic Bézier.
                Dim c1 As New PointF(prevMid.X + 2.0F / 3 * (p0.X - prevMid.X), prevMid.Y + 2.0F / 3 * (p0.Y - prevMid.Y))
                Dim c2 As New PointF(mid1.X + 2.0F / 3 * (p0.X - mid1.X), mid1.Y + 2.0F / 3 * (p0.Y - mid1.Y))
                g.DrawBezier(pen, Sc(prevMid), Sc(c1), Sc(c2), Sc(mid1))
                If i = st.Count - 1 Then g.DrawLine(pen, Sc(mid1), Sc(p1))
            End Using
        Next
    End Sub

    Private Shared Function Mid(a As PointF, b As PointF) As PointF
        Return New PointF((a.X + b.X) / 2, (a.Y + b.Y) / 2)
    End Function

    Private Shared Function Sc(p As PointF) As PointF
        Return New PointF(p.X * K, p.Y * K)
    End Function

    Protected Overrides Sub OnResize(e As EventArgs)
        MyBase.OnResize(e)
        ' Strokes are kept in control pixels; a resize simply re-renders them.
        If ClientSize.Width > 0 AndAlso ClientSize.Height > 0 Then EnsureInk()
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.SmoothingMode = SmoothingMode.AntiAlias
        ' The card colour behind the rounded corners (cards paint their white
        ' surface over a page-coloured panel, so the parent's colour is wrong).
        g.Clear(SurfaceColor)
        Dim rc As Rectangle = ClientRectangle : rc.Inflate(-1, -1)
        Using br As New SolidBrush(Theme.N0)
            g.FillRoundedRectangle(br, rc, Theme.RadiusMd)
        End Using
        Using pen As New Pen(If(Focused OrElse _hot, Theme.Primary, Theme.BorderMuted), If(Focused, 1.6F, 1.0F))
            g.DrawRoundedRectangle(pen, rc, Theme.RadiusMd)
        End Using

        ' The line to sign on, with an x at its start.
        Dim lineY As Integer = Height - 26
        Using pen As New Pen(Theme.N300, 1.0F)
            g.DrawLine(pen, 34, lineY, Width - 18, lineY)
            g.DrawLine(pen, 16, lineY - 9, 24, lineY - 1)
            g.DrawLine(pen, 24, lineY - 9, 16, lineY - 1)
        End Using
        If Not HasInk Then
            TextRenderer.DrawText(g, Hint, Theme.FontSmall, New Rectangle(0, 0, Width, lineY - 4), Theme.N400,
                                  TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter Or
                                  TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine)
        End If

        If _ink IsNot Nothing Then
            g.InterpolationMode = InterpolationMode.HighQualityBilinear
            g.DrawImage(_ink, New Rectangle(0, 0, ClientSize.Width, ClientSize.Height))
        End If
    End Sub

    ' ── Input ────────────────────────────────────────────────────────────────
    Protected Overrides Sub OnMouseDown(e As MouseEventArgs)
        MyBase.OnMouseDown(e)
        If e.Button <> MouseButtons.Left Then Return
        Focus()
        EnsureInk()
        _lastW = MaxW * 0.85F
        _current = New List(Of (p As PointF, w As Single)) From {(New PointF(e.X, e.Y), _lastW)}
        _strokes.Add(_current)
        Using g = Graphics.FromImage(_ink)
            g.SmoothingMode = SmoothingMode.AntiAlias
            DrawStroke(g, _current, 0)
        End Using
        Invalidate()
    End Sub

    Protected Overrides Sub OnMouseMove(e As MouseEventArgs)
        MyBase.OnMouseMove(e)
        If _current Is Nothing Then Return
        Dim last = _current(_current.Count - 1).p
        Dim dx As Single = e.X - last.X, dy As Single = e.Y - last.Y
        Dim dist As Single = CSng(Math.Sqrt(dx * dx + dy * dy))
        If dist < 1.5F Then Return
        ' Faster = thinner, eased so the width never jumps.
        Dim target As Single = Math.Max(MinW, Math.Min(MaxW, MaxW - dist * 0.09F))
        _lastW = _lastW * 0.6F + target * 0.4F
        _current.Add((New PointF(e.X, e.Y), _lastW))
        Using g = Graphics.FromImage(_ink)
            g.SmoothingMode = SmoothingMode.AntiAlias
            ' Redraw the last two segments so the curve joins smoothly.
            DrawStroke(g, _current, Math.Max(1, _current.Count - 2))
        End Using
        Dim minX As Integer = CInt(Math.Min(last.X, e.X)) - 8, minY As Integer = CInt(Math.Min(last.Y, e.Y)) - 8
        Invalidate(New Rectangle(minX - 20, minY - 20, CInt(Math.Abs(dx)) + 56, CInt(Math.Abs(dy)) + 56))
    End Sub

    Protected Overrides Sub OnMouseUp(e As MouseEventArgs)
        MyBase.OnMouseUp(e)
        If _current Is Nothing Then Return
        _current = Nothing
        Redraw()
        RaiseEvent Changed(Me, EventArgs.Empty)
    End Sub

    Protected Overrides Sub OnMouseEnter(e As EventArgs)
        MyBase.OnMouseEnter(e)
        _hot = True : Invalidate()
    End Sub

    Protected Overrides Sub OnMouseLeave(e As EventArgs)
        MyBase.OnMouseLeave(e)
        _hot = False : Invalidate()
    End Sub

    Protected Overrides Sub OnGotFocus(e As EventArgs)
        MyBase.OnGotFocus(e) : Invalidate()
    End Sub

    Protected Overrides Sub OnLostFocus(e As EventArgs)
        MyBase.OnLostFocus(e) : Invalidate()
    End Sub

    ' Smallest rectangle holding non-transparent pixels.
    Private Shared Function InkBounds(bmp As Bitmap) As Rectangle
        Dim data = bmp.LockBits(New Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb)
        Try
            Dim stride As Integer = data.Stride
            Dim buf(stride * bmp.Height - 1) As Byte
            Runtime.InteropServices.Marshal.Copy(data.Scan0, buf, 0, buf.Length)
            Dim minX As Integer = bmp.Width, minY As Integer = bmp.Height, maxX As Integer = -1, maxY As Integer = -1
            For y As Integer = 0 To bmp.Height - 1
                Dim row As Integer = y * stride
                For x As Integer = 0 To bmp.Width - 1
                    If buf(row + x * 4 + 3) > 8 Then
                        If x < minX Then minX = x
                        If x > maxX Then maxX = x
                        If y < minY Then minY = y
                        If y > maxY Then maxY = y
                    End If
                Next
            Next
            If maxX < 0 Then Return Rectangle.Empty
            Return Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1)
        Finally
            bmp.UnlockBits(data)
        End Try
    End Function

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then
            If _ink IsNot Nothing Then _ink.Dispose()
            If _base IsNot Nothing Then _base.Dispose()
        End If
        MyBase.Dispose(disposing)
    End Sub
End Class
