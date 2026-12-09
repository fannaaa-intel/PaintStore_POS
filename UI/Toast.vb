Imports System.ComponentModel
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Runtime.InteropServices
Imports System.Windows.Forms

' =============================================================================
'  Toast  —  non-blocking feedback in the bottom-right of the shell.
'
'      Toast.Success(Me, "PO-0042 created as Draft")
'      Toast.Warning(Me, "Printer is offline. The sale was saved.")
'
'  * slides in 24 px and fades in (Motion.Base); fades out (Motion.Slow).
'  * success and info leave after 3.5 s (the timer pauses while hovered);
'    warning and error stay until closed with the ×.
'  * at most 3 on screen; the oldest goes first.
'  * never takes focus (WS_EX_NOACTIVATE): the cashier keeps typing or
'    scanning into the field they were in.
'  * success toasts draw their check mark in (the "sale done" moment).
'  Errors that need a decision still use AppModal.
' =============================================================================
Public NotInheritable Class Toast

    Private Sub New()
    End Sub

    Private Const MaxOnScreen As Integer = 3
    Private Const StayMs As Integer = 3500
    Private Shared ReadOnly _open As New List(Of ToastForm)

    Public Shared Sub Success(owner As Control, message As String)
        ShowToast(owner, message, Tone.Success)
    End Sub

    Public Shared Sub Info(owner As Control, message As String)
        ShowToast(owner, message, Tone.Info)
    End Sub

    Public Shared Sub Warning(owner As Control, message As String)
        ShowToast(owner, message, Tone.Warning)
    End Sub

    Public Shared Sub [Error](owner As Control, message As String)
        ShowToast(owner, message, Tone.Danger)
    End Sub

    Public Shared Sub ShowToast(owner As Control, message As String, tone As Tone)
        Try
            Dim host As Form = TopOwner(owner)
            If host Is Nothing OrElse host.IsDisposed OrElse Not host.Visible Then
                ' Nowhere to anchor a toast: fall back to the blocking modal.
                AppModal.Show(message, "", MessageBoxButtons.OK,
                              If(tone = Tone.Danger, MessageBoxIcon.Error,
                                 If(tone = Tone.Warning, MessageBoxIcon.Warning, MessageBoxIcon.Information)))
                Return
            End If

            While _open.Count >= MaxOnScreen
                _open(0).Dismiss(fast:=True)
            End While

            Dim t As New ToastForm(host, message, tone)
            _open.Add(t)
            AddHandler t.FormClosed, Sub()
                                         _open.Remove(t)
                                         Restack(host, animate:=True)
                                     End Sub
            Restack(host, animate:=False, newcomer:=t)
            t.ShowIn(host)
            Restack(host, animate:=True)
        Catch ex As Exception
            Debug.WriteLine("Toast failed: " & ex.Message)
        End Try
    End Sub

    Private Shared Function TopOwner(c As Control) As Form
        Dim f As Form = If(c Is Nothing, Form.ActiveForm, c.FindForm())
        If f Is Nothing Then f = Form.ActiveForm
        ' A toast owned by a closing dialog would vanish with it.
        While f IsNot Nothing AndAlso f.Owner IsNot Nothing
            f = f.Owner
        End While
        Return f
    End Function

    ' Newest at the bottom, older ones pushed up.
    Private Shared Sub Restack(host As Form, animate As Boolean, Optional newcomer As ToastForm = Nothing)
        Dim area As Rectangle = host.RectangleToScreen(host.ClientRectangle)
        Dim margin As Integer = Theme.S4
        Dim y As Integer = area.Bottom - margin
        For i As Integer = _open.Count - 1 To 0 Step -1
            Dim t = _open(i)
            If t.IsDisposed Then Continue For
            y -= t.Height
            Dim target As New Point(area.Right - margin - t.Width, y)
            If t Is newcomer OrElse Not animate Then
                t.Home = target
            Else
                t.MoveTo(target)
            End If
            y -= Theme.S2
        Next
    End Sub

    ' ── The toast window ─────────────────────────────────────────────────────
    <DesignerCategory("Code")>
    Private NotInheritable Class ToastForm
        Inherits Form

        <DllImport("dwmapi.dll")>
        Private Shared Function DwmSetWindowAttribute(hwnd As IntPtr, attr As Integer, ByRef value As Integer, size As Integer) As Integer
        End Function

        Private ReadOnly _message As String
        Private ReadOnly _tone As Tone
        Private ReadOnly _stay As Timer
        Private _check As Double = 1.0
        Private _closing As Boolean
        Private _hoverClose As Boolean
        Public Home As Point

        Private Const W As Integer = 340
        Private Const BarW As Integer = 4

        Public Sub New(host As Form, message As String, tone As Tone)
            _message = message
            _tone = tone
            FormBorderStyle = FormBorderStyle.None
            ShowInTaskbar = False
            StartPosition = FormStartPosition.Manual
            BackColor = Theme.N0
            DoubleBuffered = True
            Font = Theme.FontBody
            Dim textW As Integer = W - 56 - 36
            Dim textH As Integer = TextRenderer.MeasureText(message, Theme.FontBody, New Size(textW, 0),
                                                            TextFormatFlags.WordBreak Or TextFormatFlags.NoPrefix).Height
            Size = New Size(W, Math.Max(52, textH + 28))

            If tone = Tone.Success OrElse tone = Tone.Info Then
                _stay = New Timer With {.Interval = StayMs}
                AddHandler _stay.Tick, Sub()
                                           _stay.Stop()
                                           Dismiss()
                                       End Sub
            End If
            If tone = Tone.Success Then _check = 0
        End Sub

        Protected Overrides ReadOnly Property ShowWithoutActivation As Boolean
            Get
                Return True
            End Get
        End Property

        Protected Overrides ReadOnly Property CreateParams As CreateParams
            Get
                Dim cp = MyBase.CreateParams
                cp.ExStyle = cp.ExStyle Or &H8000000 Or &H80   ' WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                cp.ClassStyle = cp.ClassStyle Or &H20000       ' CS_DROPSHADOW
                Return cp
            End Get
        End Property

        Protected Overrides Sub OnHandleCreated(e As EventArgs)
            MyBase.OnHandleCreated(e)
            ' Windows 11 rounds the corners (smooth, with its own shadow);
            ' on Windows 10 the call fails and a rounded region is used.
            Dim pref As Integer = 2   ' DWMWCP_ROUND
            Dim ok As Boolean = False
            Try
                ok = DwmSetWindowAttribute(Handle, 33, pref, 4) = 0
            Catch
            End Try
            If Not ok Then
                Using p = Surface.RoundRect(New Rectangle(0, 0, Width, Height), Theme.RadiusMd)
                    Region = New Region(p)
                End Using
            End If
        End Sub

        Public Sub ShowIn(host As Form)
            Opacity = If(Motion.Enabled, 0, 1)
            Location = New Point(Home.X + If(Motion.Enabled, 24, 0), Home.Y)
            Show(host)
            Motion.Run(Motion.Base,
                Sub(t)
                    If IsDisposed Then Return
                    Opacity = t
                    Location = New Point(Home.X + CInt(24 * (1 - t)), Home.Y)
                End Sub,
                Sub()
                    If IsDisposed Then Return
                    If _tone = Tone.Success Then
                        Motion.Run(Motion.Slow, Sub(t2)
                                                    _check = t2
                                                    Invalidate()
                                                End Sub, owner:=Me, key:="check")
                    End If
                    If _stay IsNot Nothing Then _stay.Start()
                End Sub,
                owner:=Me, key:="in")
        End Sub

        Public Sub MoveTo(target As Point)
            Dim from As Point = Location
            Home = target
            If from = target Then Return
            Motion.Run(Motion.Base, Sub(t)
                                        If Not IsDisposed AndAlso Not _closing Then
                                            Location = New Point(Motion.LerpInt(from.X, target.X, t), Motion.LerpInt(from.Y, target.Y, t))
                                        End If
                                    End Sub, owner:=Me, key:="move")
        End Sub

        Public Sub Dismiss(Optional fast As Boolean = False)
            If _closing OrElse IsDisposed Then Return
            _closing = True
            If _stay IsNot Nothing Then _stay.Stop()
            _open.Remove(Me)
            If fast OrElse Not Motion.Enabled Then
                Close()
                Return
            End If
            Dim startOpacity As Double = Opacity
            Motion.Run(Motion.Slow, Sub(t)
                                        If Not IsDisposed Then Opacity = startOpacity * (1 - t)
                                    End Sub,
                       Sub()
                           If Not IsDisposed Then Close()
                       End Sub, owner:=Me, key:="out")
        End Sub

        Protected Overrides Sub OnFormClosed(e As FormClosedEventArgs)
            MyBase.OnFormClosed(e)
            If _stay IsNot Nothing Then _stay.Dispose()
            BeginInvokeDispose()
        End Sub

        Private Sub BeginInvokeDispose()
            Try
                If IsHandleCreated Then BeginInvoke(New MethodInvoker(AddressOf Dispose)) Else Dispose()
            Catch
            End Try
        End Sub

        ' Hover pauses the countdown, so a toast being read is not pulled away.
        Protected Overrides Sub OnMouseEnter(e As EventArgs)
            MyBase.OnMouseEnter(e)
            If _stay IsNot Nothing AndAlso Not _closing Then _stay.Stop()
        End Sub

        Protected Overrides Sub OnMouseLeave(e As EventArgs)
            MyBase.OnMouseLeave(e)
            _hoverClose = False
            Invalidate()
            If _stay IsNot Nothing AndAlso Not _closing Then _stay.Start()
        End Sub

        Private ReadOnly Property CloseRect As Rectangle
            Get
                Return New Rectangle(Width - 34, 10, 24, 24)
            End Get
        End Property

        Protected Overrides Sub OnMouseMove(e As MouseEventArgs)
            MyBase.OnMouseMove(e)
            Dim hot As Boolean = CloseRect.Contains(e.Location)
            If hot <> _hoverClose Then
                _hoverClose = hot
                Cursor = If(hot, Cursors.Hand, Cursors.Default)
                Invalidate()
            End If
        End Sub

        Protected Overrides Sub OnMouseClick(e As MouseEventArgs)
            MyBase.OnMouseClick(e)
            ' The × closes; a click anywhere else on a success/info toast does too.
            If CloseRect.Contains(e.Location) OrElse _stay IsNot Nothing Then Dismiss()
        End Sub

        Protected Overrides Sub OnPaint(e As PaintEventArgs)
            Dim g = e.Graphics
            g.Clear(Theme.N0)
            Surface.HighQuality(g)
            Dim c = StatusBadge.Colors(_tone)
            Using br As New SolidBrush(c.solid)
                g.FillRectangle(br, 0, 0, BarW, Height)
            End Using
            Using pen As New Pen(Theme.N200)
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1)
            End Using

            Dim iconRect As New Rectangle(BarW + 14, (Height - 24) \ 2, 24, 24)
            If _tone = Tone.Success Then
                SuccessCheck.DrawCheck(g, iconRect, _check, c.solid)
            Else
                Dim glyph As String = If(_tone = Tone.Danger, Icons.ErrorBadge,
                                         If(_tone = Tone.Warning, Icons.Warning, Icons.Info))
                Icons.Draw(g, glyph, iconRect, c.solid, 20)
            End If

            TextRenderer.DrawText(g, _message, Theme.FontBody,
                New Rectangle(iconRect.Right + 12, 0, Width - iconRect.Right - 12 - 40, Height), Theme.N800,
                TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or TextFormatFlags.WordBreak Or TextFormatFlags.NoPrefix)

            Dim cr As Rectangle = CloseRect
            If _hoverClose Then Surface.Fill(g, cr, Theme.RadiusSm, Theme.N100)
            Icons.Draw(g, Icons.Close, cr, If(_hoverClose, Theme.N800, Theme.N500), 10)
        End Sub
    End Class
End Class

' =============================================================================
'  SuccessCheck  —  a filled circle that pops in, then a check that draws in.
'  Used by success toasts, the POS "sale complete" card, and saves/receives.
' =============================================================================
<DesignerCategory("Code")>
Public Class SuccessCheck
    Inherits Control

    Private _progress As Double = 1.0
    Private _color As Color = Theme.Success

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.SupportsTransparentBackColor Or
                 ControlStyles.ResizeRedraw, True)
        BackColor = Theme.Clear
        Size = New Size(56, 56)
        TabStop = False
    End Sub

    Public Property CheckColor As Color
        Get
            Return _color
        End Get
        Set(value As Color)
            _color = value
            Invalidate()
        End Set
    End Property

    ''' <summary>Plays the pop + draw-in once (instant when motion is off).</summary>
    Public Sub Play()
        Motion.Run(Motion.Slow + 100, Sub(t)
                                          _progress = t
                                          Invalidate()
                                      End Sub, ease:=AddressOf Motion.Linear, owner:=Me, key:="check")
    End Sub

    Protected Overrides Sub OnHandleCreated(e As EventArgs)
        MyBase.OnHandleCreated(e)
        _progress = 0
        BeginInvoke(New MethodInvoker(AddressOf Play))
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim d As Integer = Math.Min(Width, Height) - 2
        DrawCheck(e.Graphics, New Rectangle((Width - d) \ 2, (Height - d) \ 2, d, d), _progress, _color)
    End Sub

    ''' <summary>progress 0..1: first 45% the circle pops, the rest draws the check.</summary>
    Public Shared Sub DrawCheck(g As Graphics, rect As Rectangle, progress As Double, color As Color)
        Dim oldMode = g.SmoothingMode
        g.SmoothingMode = SmoothingMode.AntiAlias
        Dim pCircle As Double = Math.Min(1.0, progress / 0.45)
        Dim pCheck As Double = Math.Max(0.0, (progress - 0.45) / 0.55)
        Dim scale As Double = Motion.EaseOutBack(pCircle)
        Dim cx As Single = rect.X + rect.Width / 2.0F, cy As Single = rect.Y + rect.Height / 2.0F
        Dim r As Single = CSng(rect.Width / 2.0 * Math.Max(0, scale))
        If r > 0.5F Then
            Using br As New SolidBrush(color)
                g.FillEllipse(br, cx - r, cy - r, r * 2, r * 2)
            End Using
        End If
        If pCheck > 0 Then
            ' Check from (0.28,0.52) to (0.44,0.68) to (0.73,0.36) of the box.
            Dim pts = {New PointF(rect.X + rect.Width * 0.28F, rect.Y + rect.Height * 0.52F),
                       New PointF(rect.X + rect.Width * 0.44F, rect.Y + rect.Height * 0.68F),
                       New PointF(rect.X + rect.Width * 0.73F, rect.Y + rect.Height * 0.36F)}
            Dim l1 As Double = Dist(pts(0), pts(1)), l2 As Double = Dist(pts(1), pts(2))
            Dim drawn As Double = Motion.EaseOut(pCheck) * (l1 + l2)
            Using pen As New Pen(Theme.White, Math.Max(2.0F, rect.Width / 10.0F)) With {
                      .StartCap = LineCap.Round, .EndCap = LineCap.Round, .LineJoin = LineJoin.Round}
                If drawn <= l1 Then
                    g.DrawLine(pen, pts(0), Along(pts(0), pts(1), drawn / l1))
                Else
                    g.DrawLines(pen, {pts(0), pts(1), Along(pts(1), pts(2), (drawn - l1) / l2)})
                End If
            End Using
        End If
        g.SmoothingMode = oldMode
    End Sub

    Private Shared Function Dist(a As PointF, b As PointF) As Double
        Return Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
    End Function

    Private Shared Function Along(a As PointF, b As PointF, t As Double) As PointF
        Return New PointF(CSng(a.X + (b.X - a.X) * t), CSng(a.Y + (b.Y - a.Y) * t))
    End Function
End Class
