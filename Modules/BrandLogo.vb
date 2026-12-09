Imports System.Drawing
Imports System.IO
Imports System.Reflection

' =============================================================================
'  BrandLogo - the Paint Center logo, from one file.
'
'  PaintCenter.ico is embedded in the exe (and is also the exe's own icon), so
'  the logo shows no matter which folder the program starts from. Every screen
'  that shows the logo asks this module for it:
'    Icon         - window title bars and the taskbar (set once at startup)
'    Image(size)  - a sharp bitmap for the sidebar, log-in, lock screen,
'                   receipts and printed reports
'
'  The .ico holds PNG frames at 16, 24, 32, 48, 64, 128 and 256 px; Image picks
'  the smallest frame at least as big as asked, so it is never scaled up.
' =============================================================================
Public Module BrandLogo

    Private Const RESOURCE As String = "PaintCenter.ico"

    Private _bytes As Byte()
    Private _icon As Icon
    Private ReadOnly _images As New Dictionary(Of Integer, Image)

    Private Function Bytes() As Byte()
        If _bytes Is Nothing Then
            Try
                Using s As Stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(RESOURCE)
                    If s Is Nothing Then Return Nothing
                    Using ms As New MemoryStream()
                        s.CopyTo(ms)
                        _bytes = ms.ToArray()
                    End Using
                End Using
            Catch
                _bytes = Nothing
            End Try
        End If
        Return _bytes
    End Function

    ' The window icon. Nothing if the resource is missing.
    Public ReadOnly Property Icon As Icon
        Get
            If _icon Is Nothing Then
                Dim b = Bytes()
                If b Is Nothing Then Return Nothing
                Try
                    _icon = New Icon(New MemoryStream(b))
                Catch
                    ' Fallback: build the icon from the 32 px frame.
                    Try
                        Dim bmp = TryCast(Image(32), Bitmap)
                        If bmp IsNot Nothing Then _icon = System.Drawing.Icon.FromHandle(bmp.GetHicon())
                    Catch
                    End Try
                End Try
            End If
            Return _icon
        End Get
    End Property

    ' The logo as a bitmap of at least `size` pixels. Cached and shared:
    ' callers must not dispose it. Nothing if the resource is missing.
    Public Function Image(Optional size As Integer = 64) As Image
        If _images.ContainsKey(size) Then Return _images(size)
        Dim result As Image = Nothing
        Dim b = Bytes()
        If b IsNot Nothing AndAlso b.Length >= 6 Then
            Try
                Dim count As Integer = BitConverter.ToUInt16(b, 4)
                Dim bestOff As Integer = -1, bestLen As Integer = 0, bestW As Integer = 0
                Dim bigOff As Integer = -1, bigLen As Integer = 0, bigW As Integer = 0
                For i As Integer = 0 To count - 1
                    Dim e As Integer = 6 + 16 * i
                    Dim w As Integer = If(b(e) = 0, 256, CInt(b(e)))
                    Dim len As Integer = BitConverter.ToInt32(b, e + 8)
                    Dim off As Integer = BitConverter.ToInt32(b, e + 12)
                    If w >= size AndAlso (bestOff < 0 OrElse w < bestW) Then bestOff = off : bestLen = len : bestW = w
                    If w > bigW Then bigOff = off : bigLen = len : bigW = w
                Next
                If bestOff < 0 Then bestOff = bigOff : bestLen = bigLen
                If bestOff >= 0 Then
                    Using ms As New MemoryStream(b, bestOff, bestLen)
                        Using src As Image = System.Drawing.Image.FromStream(ms)
                            result = New Bitmap(src)
                        End Using
                    End Using
                End If
            Catch
                ' A frame that is not PNG: let the Icon class decode it.
                Try
                    Using ic As New Icon(New MemoryStream(b), size, size)
                        result = ic.ToBitmap()
                    End Using
                Catch
                    result = Nothing
                End Try
            End Try
        End If
        _images(size) = result
        Return result
    End Function

    ' Draw the logo into r (high-quality scaling). Returns False if there
    ' is no logo, so the caller can draw a fallback.
    Public Function Draw(g As Graphics, r As Rectangle) As Boolean
        Dim img = Image(Math.Max(r.Width, r.Height))
        If img Is Nothing Then Return False
        Dim old = g.InterpolationMode
        g.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBicubic
        g.DrawImage(img, r)
        g.InterpolationMode = old
        Return True
    End Function

    ' Every Form created after this uses the Paint Center icon in its title
    ' bar and on the taskbar, instead of the stock WinForms icon. Form keeps
    ' its default in a private shared field; setting it once covers all the
    ' dashboards, dialogs and previews without touching each one.
    Public Sub ApplyAsDefaultFormIcon()
        Dim ic = Icon
        If ic Is Nothing Then Return
        Try
            Dim f = GetType(Form).GetField("defaultIcon", BindingFlags.NonPublic Or BindingFlags.Static)
            If f IsNot Nothing Then f.SetValue(Nothing, ic)
        Catch
        End Try
    End Sub

End Module
