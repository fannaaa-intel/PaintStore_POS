Option Strict On
Option Explicit On

Imports System.ComponentModel
Imports System.Drawing
Imports System.Runtime.InteropServices
Imports System.Windows.Forms

' =============================================================================
'  BorderlessWindow  —  a Form without the Windows frame (same approach as the
'  Chua Hardware project). The dashboards inherit it; ShellTopBar draws the
'  ─ ☐ ✕ buttons at the right end of the top bar.
'
'  - Rounded corners on Windows 11 (DWM); square with a drop shadow on 10.
'  - Drag by any control passed to MakeDraggable (or call BeginDrag from a
'    MouseDown). The drag goes through Windows' own caption handling, so Aero
'    Snap (screen edges, Win+Arrow) keeps working. Double-click = maximize.
'  - Resize from a 6 px band on every edge and corner, even where child
'    controls cover the edge.
'  - Maximize fills the working area of whichever monitor the window is on,
'    so the taskbar stays visible.
'  - ConfirmExit (set by ShellChrome on the dashboards): closing the window
'    asks "Are you sure you want to exit?" and then ends the app. Log out
'    shows the log-in screen before it closes the dashboard, so it is not
'    asked and works exactly as before.
' =============================================================================
<DesignerCategory("Form")>
Public Class BorderlessWindow
    Inherits Form
    Implements IMessageFilter

    Private Const EdgeBand As Integer = 6

    Private _resizable As Boolean = True
    Private _exitConfirmed As Boolean

    Public Sub New()
        FormBorderStyle = FormBorderStyle.None
        DoubleBuffered = True
        SetStyle(ControlStyles.ResizeRedraw, True)
    End Sub

    ''' <summary>When True the edges resize the window and it can be maximized.</summary>
    <Category("Behavior"), DefaultValue(True)>
    Public Property Resizable As Boolean
        Get
            Return _resizable
        End Get
        Set(value As Boolean)
            _resizable = value
            If IsHandleCreated Then RecreateHandle()
        End Set
    End Property

    ''' <summary>Ask before closing and end the app afterwards (the role dashboards).</summary>
    <Category("Behavior"), DefaultValue(False)>
    Public Property ConfirmExit As Boolean

    ''' <summary>Raised when the window is maximized, restored or minimized (by any means).</summary>
    Public Event WindowStateChanged As EventHandler

    Private _lastState As FormWindowState = FormWindowState.Normal

    ' Style bits a borderless form lacks: the minimize box makes the taskbar
    ' button minimize/restore it, the maximize box lets Win+Up and drag-to-top
    ' maximize it, and the system menu gives Alt+Space and the taskbar menu.
    Protected Overrides ReadOnly Property CreateParams As CreateParams
        Get
            Dim cp = MyBase.CreateParams
            cp.ClassStyle = cp.ClassStyle Or NativeMethods.CS_DROPSHADOW
            cp.Style = cp.Style Or NativeMethods.WS_MINIMIZEBOX Or NativeMethods.WS_SYSMENU
            If _resizable Then cp.Style = cp.Style Or NativeMethods.WS_MAXIMIZEBOX
            Return cp
        End Get
    End Property

    Protected Overrides Sub OnHandleCreated(e As EventArgs)
        MyBase.OnHandleCreated(e)
        ' Windows 11: smooth rounded corners. Windows 10 has no such attribute
        ' (the call returns an error) and keeps square corners.
        Dim pref = NativeMethods.DWMWCP_ROUND
        Try
            NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, pref, 4)
        Catch ex As DllNotFoundException
        Catch ex As EntryPointNotFoundException
        End Try
        If Not DesignMode Then Application.AddMessageFilter(Me)
    End Sub

    Protected Overrides Sub OnHandleDestroyed(e As EventArgs)
        Application.RemoveMessageFilter(Me)
        MyBase.OnHandleDestroyed(e)
    End Sub

    Protected Overrides Sub OnLoad(e As EventArgs)
        MyBase.OnLoad(e)
        _lastState = WindowState
    End Sub

    Protected Overrides Sub OnResize(e As EventArgs)
        MyBase.OnResize(e)
        If WindowState <> _lastState Then
            Dim wasMaximized As Boolean = _lastState = FormWindowState.Maximized
            _lastState = WindowState
            ' Queued: WinForms re-applies its remembered size after this event,
            ' which would undo a resize made here.
            If wasMaximized AndAlso WindowState = FormWindowState.Normal AndAlso IsHandleCreated Then
                BeginInvoke(New MethodInvoker(AddressOf FitRestoredSize))
            End If
            RaiseEvent WindowStateChanged(Me, EventArgs.Empty)
        End If
    End Sub

    ' The dashboards open maximized with a designer size (1924 px wide) that
    ' is larger than the store's 1366x768 laptops, so Restore Down would give
    ' a window bigger than the screen. A restored window that does not fit
    ' becomes 85% of the working area, centred; a size the user chose and
    ' that fits is kept.
    Private Sub FitRestoredSize()
        If IsDisposed OrElse WindowState <> FormWindowState.Normal Then Return
        Dim wa = Screen.FromHandle(Handle).WorkingArea
        If Width <= wa.Width AndAlso Height <= wa.Height AndAlso wa.IntersectsWith(Bounds) Then Return
        Dim w = Math.Min(wa.Width, Math.Max(MinimumSize.Width, CInt(wa.Width * 0.85)))
        Dim h = Math.Min(wa.Height, Math.Max(MinimumSize.Height, CInt(wa.Height * 0.85)))
        Bounds = New Rectangle(wa.X + (wa.Width - w) \ 2, wa.Y + (wa.Height - h) \ 2, w, h)
    End Sub

#Region "Window buttons"

    Public Sub ToggleMaximize()
        If Not _resizable Then Return
        WindowState = If(WindowState = FormWindowState.Maximized, FormWindowState.Normal, FormWindowState.Maximized)
    End Sub

    Public Sub MinimizeWindow()
        WindowState = FormWindowState.Minimized
    End Sub

#End Region

#Region "Drag"

    ''' <summary>
    ''' Hands the current left press to Windows as a press on the title bar:
    ''' Windows then moves the window itself, with Aero Snap.
    ''' </summary>
    Public Sub BeginDrag()
        NativeMethods.ReleaseCapture()
        NativeMethods.SendMessage(Handle, NativeMethods.WM_NCLBUTTONDOWN, New IntPtr(NativeMethods.HTCAPTION), IntPtr.Zero)
    End Sub

    ''' <summary>Dragging ctrl moves the window; double-clicking it toggles maximize.</summary>
    Public Sub MakeDraggable(ctrl As Control)
        If ctrl Is Nothing Then Return
        AddHandler ctrl.MouseDown,
            Sub(s As Object, e As MouseEventArgs)
                If e.Button <> MouseButtons.Left Then Return
                If e.Clicks >= 2 Then
                    ToggleMaximize()
                Else
                    BeginDrag()
                End If
            End Sub
    End Sub

#End Region

#Region "Maximize to the working area, resize from the edges"

    Protected Overrides Sub WndProc(ByRef m As Message)
        Select Case m.Msg
            Case NativeMethods.WM_GETMINMAXINFO
                MyBase.WndProc(m)      ' fills MinTrackSize from MinimumSize
                FitMaximizeToWorkArea(m.LParam)
                Return

            Case NativeMethods.WM_NCHITTEST
                ' The form's own surface (where no child covers it): edges
                ' answer as resize borders. Children are handled by the
                ' message filter below.
                MyBase.WndProc(m)
                If m.Result.ToInt32() = NativeMethods.HTCLIENT Then
                    ' lParam = screen point (signed 16-bit x, y: negative on a left/upper monitor).
                    Dim lp As Integer = CInt(m.LParam.ToInt64() And &HFFFFFFFFL)
                    Dim pt As New Point(Signed16(lp And &HFFFF), Signed16((lp >> 16) And &HFFFF))
                    Dim hit = EdgeHit(pt)
                    If hit <> 0 Then m.Result = New IntPtr(hit)
                End If
                Return
        End Select
        MyBase.WndProc(m)
    End Sub

    Private Shared Function Signed16(v As Integer) As Integer
        Return If(v > &H7FFF, v - &H10000, v)
    End Function

    ' Without this a borderless window maximizes over the whole monitor and
    ' hides the taskbar. The working area is read from the monitor the window
    ' is on, so it is right on a second screen with a different size too.
    Private Sub FitMaximizeToWorkArea(lParam As IntPtr)
        Dim mon = NativeMethods.MonitorFromWindow(Handle, NativeMethods.MONITOR_DEFAULTTONEAREST)
        If mon = IntPtr.Zero Then Return
        Dim info As New NativeMethods.MONITORINFO With {.Size = Marshal.SizeOf(GetType(NativeMethods.MONITORINFO))}
        If Not NativeMethods.GetMonitorInfo(mon, info) Then Return
        Dim mmi = DirectCast(Marshal.PtrToStructure(lParam, GetType(NativeMethods.MINMAXINFO)), NativeMethods.MINMAXINFO)
        mmi.MaxPosition.X = info.Work.Left - info.Monitor.Left
        mmi.MaxPosition.Y = info.Work.Top - info.Monitor.Top
        mmi.MaxSize.X = info.Work.Right - info.Work.Left
        mmi.MaxSize.Y = info.Work.Bottom - info.Work.Top
        Marshal.StructureToPtr(mmi, lParam, False)
    End Sub

    ' Which resize border (HTLEFT ... HTBOTTOMRIGHT) a screen point is on; 0 = none.
    Private Function EdgeHit(screenPt As Point) As Integer
        If Not _resizable OrElse WindowState <> FormWindowState.Normal Then Return 0
        Dim pt = PointToClient(screenPt)
        If pt.X < 0 OrElse pt.Y < 0 OrElse pt.X >= Width OrElse pt.Y >= Height Then Return 0
        Dim left = pt.X < EdgeBand
        Dim right = pt.X >= Width - EdgeBand
        Dim top = pt.Y < EdgeBand
        Dim bottom = pt.Y >= Height - EdgeBand
        If top AndAlso left Then Return NativeMethods.HTTOPLEFT
        If top AndAlso right Then Return NativeMethods.HTTOPRIGHT
        If bottom AndAlso left Then Return NativeMethods.HTBOTTOMLEFT
        If bottom AndAlso right Then Return NativeMethods.HTBOTTOMRIGHT
        If left Then Return NativeMethods.HTLEFT
        If right Then Return NativeMethods.HTRIGHT
        If top Then Return NativeMethods.HTTOP
        If bottom Then Return NativeMethods.HTBOTTOM
        Return 0
    End Function

    Private Shared Function CursorFor(hit As Integer) As Cursor
        Select Case hit
            Case NativeMethods.HTLEFT, NativeMethods.HTRIGHT : Return Cursors.SizeWE
            Case NativeMethods.HTTOP, NativeMethods.HTBOTTOM : Return Cursors.SizeNS
            Case NativeMethods.HTTOPLEFT, NativeMethods.HTBOTTOMRIGHT : Return Cursors.SizeNWSE
            Case Else : Return Cursors.SizeNESW
        End Select
    End Function

    Private Function BelongsToMe(hwnd As IntPtr) As Boolean
        If hwnd = Handle Then Return True
        Dim c = Control.FromChildHandle(hwnd)
        Return c IsNot Nothing AndAlso c.FindForm() Is Me
    End Function

    ' Child controls (sidebar, top bar, screens) cover the edges, so their
    ' mouse messages are watched here: near an edge the cursor becomes a
    ' resize arrow and a press starts Windows' own resize.
    Public Function PreFilterMessage(ByRef m As Message) As Boolean Implements IMessageFilter.PreFilterMessage
        If m.Msg <> NativeMethods.WM_MOUSEMOVE AndAlso m.Msg <> NativeMethods.WM_LBUTTONDOWN Then Return False
        If Not IsHandleCreated OrElse Not Visible OrElse Not BelongsToMe(m.HWnd) Then Return False
        Dim hit = EdgeHit(Control.MousePosition)
        If hit = 0 Then Return False
        If m.Msg = NativeMethods.WM_MOUSEMOVE Then
            Cursor.Current = CursorFor(hit)
            Return False
        End If
        NativeMethods.ReleaseCapture()
        NativeMethods.SendMessage(Handle, NativeMethods.WM_NCLBUTTONDOWN, New IntPtr(hit), IntPtr.Zero)
        Return True
    End Function

#End Region

#Region "Exit"

    ' A log-in screen on show means this close is a log out (the dashboards
    ' show a new LogIn before they close themselves), not an exit.
    Private Function LogInShowing() As Boolean
        For Each f As Form In Application.OpenForms
            If TypeOf f Is LogIn AndAlso f.Visible Then Return True
        Next
        Return False
    End Function

    ' Asked BEFORE the screen's own FormClosing handlers run, so Cancel leaves
    ' everything as it was (POS_STAFF closes the shift in its handler).
    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        If ConfirmExit AndAlso Not _exitConfirmed AndAlso
           e.CloseReason = CloseReason.UserClosing AndAlso Not LogInShowing() Then
            If WindowState = FormWindowState.Minimized Then WindowState = FormWindowState.Normal
            If AppModal.Show("Are you sure you want to exit?", "Exit",
                             MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then
                e.Cancel = True
                Return
            End If
            _exitConfirmed = True
        End If
        MyBase.OnFormClosing(e)
        If e.Cancel Then _exitConfirmed = False
    End Sub

    ' The app's main form is the hidden log-in screen, so closing a dashboard
    ' used to leave the program running unseen. After a confirmed exit the
    ' user is logged out and the app ends.
    Protected Overrides Sub OnFormClosed(e As FormClosedEventArgs)
        MyBase.OnFormClosed(e)
        If Not _exitConfirmed Then Return
        Try
            ActivityLog.Record("LOGOUT")
            Session.Clear()
        Catch ex As Exception
            ErrorLog.Write("exit log out", ex)
        End Try
        Application.Exit()
    End Sub

#End Region

End Class
