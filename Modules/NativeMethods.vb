Option Strict On
Option Explicit On

Imports System.Runtime.InteropServices

' =============================================================================
'  NativeMethods  —  the Win32 calls behind the borderless dashboard window
'  (see UI/BorderlessWindow.vb). Same set as the Chua Hardware project, plus
'  WM_GETMINMAXINFO so a maximized window stops at the taskbar on every monitor.
' =============================================================================
Friend NotInheritable Class NativeMethods

    Private Sub New()
    End Sub

    ' ── Messages ─────────────────────────────────────────────────────────────
    Friend Const WM_GETMINMAXINFO As Integer = &H24     ' Windows asks how big "maximized" is
    Friend Const WM_NCHITTEST As Integer = &H84         ' Windows asks what part of the window is under the mouse
    Friend Const WM_NCLBUTTONDOWN As Integer = &HA1     ' left press on the frame: starts the system move/size loop
    Friend Const WM_MOUSEMOVE As Integer = &H200
    Friend Const WM_LBUTTONDOWN As Integer = &H201

    ' ── WM_NCHITTEST answers ─────────────────────────────────────────────────
    Friend Const HTCLIENT As Integer = 1
    Friend Const HTCAPTION As Integer = 2               ' "title bar": drag moves the window, Aero Snap applies
    Friend Const HTLEFT As Integer = 10
    Friend Const HTRIGHT As Integer = 11
    Friend Const HTTOP As Integer = 12
    Friend Const HTTOPLEFT As Integer = 13
    Friend Const HTTOPRIGHT As Integer = 14
    Friend Const HTBOTTOM As Integer = 15
    Friend Const HTBOTTOMLEFT As Integer = 16
    Friend Const HTBOTTOMRIGHT As Integer = 17

    ' ── Window styles ────────────────────────────────────────────────────────
    Friend Const CS_DROPSHADOW As Integer = &H20000     ' class style: soft shadow round a borderless window
    Friend Const WS_MINIMIZEBOX As Integer = &H20000    ' lets the taskbar button minimize / restore the window
    Friend Const WS_MAXIMIZEBOX As Integer = &H10000    ' lets Win+Up and drag-to-top maximize it
    Friend Const WS_SYSMENU As Integer = &H80000        ' Alt+Space menu and the taskbar's right-click menu

    ' ── DWM (Windows 11 rounded corners) ─────────────────────────────────────
    Friend Const DWMWA_WINDOW_CORNER_PREFERENCE As Integer = 33
    Friend Const DWMWCP_ROUND As Integer = 2

    Friend Const MONITOR_DEFAULTTONEAREST As Integer = 2

    <StructLayout(LayoutKind.Sequential)>
    Friend Structure POINTAPI
        Public X As Integer
        Public Y As Integer
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Friend Structure RECT
        Public Left As Integer
        Public Top As Integer
        Public Right As Integer
        Public Bottom As Integer
    End Structure

    ''' <summary>Filled in on WM_GETMINMAXINFO. MaxPosition is relative to the monitor's top-left.</summary>
    <StructLayout(LayoutKind.Sequential)>
    Friend Structure MINMAXINFO
        Public Reserved As POINTAPI
        Public MaxSize As POINTAPI
        Public MaxPosition As POINTAPI
        Public MinTrackSize As POINTAPI
        Public MaxTrackSize As POINTAPI
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Friend Structure MONITORINFO
        Public Size As Integer
        Public Monitor As RECT      ' whole screen
        Public Work As RECT         ' screen minus the taskbar
        Public Flags As Integer
    End Structure

    ''' <summary>Lets go of the mouse so the press can be handed to Windows' own move/size loop.</summary>
    <DllImport("user32.dll")>
    Friend Shared Function ReleaseCapture() As <MarshalAs(UnmanagedType.Bool)> Boolean
    End Function

    <DllImport("user32.dll", EntryPoint:="SendMessageW")>
    Friend Shared Function SendMessage(hWnd As IntPtr, msg As Integer, wParam As IntPtr, lParam As IntPtr) As IntPtr
    End Function

    <DllImport("user32.dll")>
    Friend Shared Function MonitorFromWindow(hwnd As IntPtr, flags As Integer) As IntPtr
    End Function

    <DllImport("user32.dll")>
    Friend Shared Function GetMonitorInfo(hMonitor As IntPtr, ByRef info As MONITORINFO) As <MarshalAs(UnmanagedType.Bool)> Boolean
    End Function

    ''' <summary>Windows 11 rounded window corners. Fails harmlessly (returns an error code) on Windows 10.</summary>
    <DllImport("dwmapi.dll")>
    Friend Shared Function DwmSetWindowAttribute(hwnd As IntPtr, attribute As Integer, ByRef value As Integer, size As Integer) As Integer
    End Function

End Class
