Imports System.ComponentModel
Imports System.Drawing
Imports System.Runtime.InteropServices
Imports System.Windows.Forms

' =============================================================================
'  ModalFrame  —  what every dialog shares: the scrim behind it (N900 at 45%,
'  fading in over Motion.Base), Windows 11 rounded corners, and the header /
'  footer recipe (icon chip in the tone colour + H2 title; right-aligned
'  buttons, Secondary then Primary).
'
'      ModalFrame.Attach(f)          ' before f.ShowDialog(...): adds the scrim
'      ModalFrame.RoundCorners(f)    ' smooth corners (Win11) or a region (Win10)
'
'  Attach does not change how the dialog is shown or what it returns, so
'  existing ShowDialog call sites stay exactly as they are.
' =============================================================================
Public NotInheritable Class ModalFrame

    Private Sub New()
    End Sub

    <DllImport("dwmapi.dll")>
    Private Shared Function DwmSetWindowAttribute(hwnd As IntPtr, attr As Integer, ByRef value As Integer, size As Integer) As Integer
    End Function

    <DllImport("user32.dll")>
    Private Shared Function GetWindow(hWnd As IntPtr, uCmd As Integer) As IntPtr
    End Function

    <DllImport("user32.dll")>
    Private Shared Function SetWindowPos(hWnd As IntPtr, hWndInsertAfter As IntPtr, x As Integer, y As Integer,
                                         cx As Integer, cy As Integer, flags As Integer) As Boolean
    End Function

    <DllImport("user32.dll")>
    Private Shared Function GetWindowRect(hWnd As IntPtr, ByRef rect As RECT) As Boolean
    End Function

    <StructLayout(LayoutKind.Sequential)>
    Private Structure RECT
        Public Left, Top, Right, Bottom As Integer
    End Structure

    Private Const GW_OWNER As Integer = 4
    Private Const SWP_NOMOVE As Integer = &H2
    Private Const SWP_NOSIZE As Integer = &H1
    Private Const SWP_NOACTIVATE As Integer = &H10

    Public Const ScrimOpacity As Double = 0.45

    ''' <summary>
    ''' Rounds the corners of a borderless form: DWM on Windows 11 (smooth,
    ''' with the system shadow), otherwise a rounded region. Returns True
    ''' when DWM did it.
    ''' </summary>
    Public Shared Function RoundCorners(f As Form, Optional radius As Integer = Theme.RadiusXl) As Boolean
        Dim apply = Function() As Boolean
                        Dim pref As Integer = 2  ' DWMWCP_ROUND
                        Try
                            If DwmSetWindowAttribute(f.Handle, 33, pref, 4) = 0 Then Return True
                        Catch
                        End Try
                        Using p = Surface.RoundRect(New Rectangle(0, 0, f.Width, f.Height), radius)
                            f.Region = New Region(p)
                        End Using
                        Return False
                    End Function
        If f.IsHandleCreated Then Return apply()
        AddHandler f.HandleCreated, Sub() apply()
        Return False
    End Function

    ''' <summary>Shows a fading scrim behind f while it is open.</summary>
    Public Shared Sub Attach(f As Form)
        If f Is Nothing Then Return
        Dim scrim As ScrimForm = Nothing
        AddHandler f.Shown,
            Sub()
                Try
                    Dim ownerHwnd As IntPtr = GetWindow(f.Handle, GW_OWNER)
                    If ownerHwnd = IntPtr.Zero Then Return
                    Dim ownerForm = TryCast(Control.FromHandle(ownerHwnd), Form)
                    If ownerForm Is Nothing OrElse TypeOf ownerForm Is ScrimForm Then Return
                    If ownerForm.WindowState = FormWindowState.Minimized Then Return
                    Dim r As RECT
                    If Not GetWindowRect(ownerHwnd, r) Then Return
                    scrim = New ScrimForm With {
                        .Bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom)}
                    scrim.Show(ownerForm)
                    ' Just behind the dialog, above everything else of the owner.
                    SetWindowPos(scrim.Handle, f.Handle, 0, 0, 0, 0, SWP_NOMOVE Or SWP_NOSIZE Or SWP_NOACTIVATE)
                    scrim.FadeIn()
                Catch ex As Exception
                    Debug.WriteLine("Scrim failed: " & ex.Message)
                End Try
            End Sub
        AddHandler f.FormClosed,
            Sub()
                If scrim IsNot Nothing AndAlso Not scrim.IsDisposed Then
                    scrim.Close()
                    scrim.Dispose()
                End If
            End Sub
    End Sub

    <DesignerCategory("Code")>
    Private NotInheritable Class ScrimForm
        Inherits Form

        Public Sub New()
            FormBorderStyle = FormBorderStyle.None
            ShowInTaskbar = False
            StartPosition = FormStartPosition.Manual
            BackColor = Theme.N900
            Opacity = If(Motion.Enabled, 0.0, ScrimOpacity)
        End Sub

        Protected Overrides ReadOnly Property ShowWithoutActivation As Boolean
            Get
                Return True
            End Get
        End Property

        Protected Overrides ReadOnly Property CreateParams As CreateParams
            Get
                Dim cp = MyBase.CreateParams
                cp.ExStyle = cp.ExStyle Or &H8000000 Or &H80   ' NOACTIVATE | TOOLWINDOW
                Return cp
            End Get
        End Property

        Public Sub FadeIn()
            Motion.Run(Motion.Base, Sub(t)
                                        If Not IsDisposed Then Opacity = ScrimOpacity * t
                                    End Sub, owner:=Me, key:="scrim")
        End Sub

        ' A click on the scrim gives focus back to the dialog in front.
        Protected Overrides Sub WndProc(ByRef m As Message)
            Const WM_MOUSEACTIVATE As Integer = &H21
            Const MA_NOACTIVATE As Integer = 3
            If m.Msg = WM_MOUSEACTIVATE Then
                m.Result = New IntPtr(MA_NOACTIVATE)
                Return
            End If
            MyBase.WndProc(m)
        End Sub
    End Class

    ' ── Header / footer recipe ───────────────────────────────────────────────
    Public Shared ReadOnly Property Pad As Integer
        Get
            Return Theme.Dense(24, 20)
        End Get
    End Property

    ''' <summary>Tone and glyph for a MessageBoxIcon.</summary>
    Public Shared Function ToneOf(icon As MessageBoxIcon) As (tone As Tone, glyph As String)
        Select Case icon
            Case MessageBoxIcon.Information : Return (Tone.Info, Icons.Info)
            Case MessageBoxIcon.Warning : Return (Tone.Warning, Icons.Warning)
            Case MessageBoxIcon.Error : Return (Tone.Danger, Icons.ErrorBadge)
            Case MessageBoxIcon.Question : Return (Tone.Info, Icons.Info)
            Case Else : Return (Tone.Brand, Icons.Completed)
        End Select
    End Function

    ''' <summary>Paints the tinted icon chip; returns the x where the title starts.</summary>
    Public Shared Function DrawChip(g As Graphics, x As Integer, y As Integer, tone As Tone, glyph As String,
                                    Optional size As Integer = 36) As Integer
        Dim c = StatusBadge.Colors(tone)
        Dim r As New Rectangle(x, y, size, size)
        Surface.HighQuality(g)
        Surface.Fill(g, r, Theme.RadiusMd + 2, c.bg)
        Icons.Draw(g, glyph, r, c.solid, 18)
        Return r.Right + Theme.S3
    End Function

    ''' <summary>The dialog card outline (hairline N200, RadiusXl) for a region-clipped form.</summary>
    Public Shared Sub DrawOutline(g As Graphics, f As Form, Optional dwmRounded As Boolean = True)
        ' Windows 11 draws its own hairline round a DWM-rounded window.
        If dwmRounded Then Return
        Surface.HighQuality(g)
        Dim r As New Rectangle(0, 0, f.ClientSize.Width - 1, f.ClientSize.Height - 1)
        Using pen As New Pen(Theme.N300, 1.0F), p = Surface.RoundRect(r, Theme.RadiusXl)
            g.DrawPath(pen, p)
        End Using
    End Sub
End Class
