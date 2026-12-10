Imports System.Drawing
Imports System.Drawing.Text
Imports System.Windows.Forms

' =============================================================================
'  Icons  —  one outline icon set from the Windows icon font.
'
'  Segoe Fluent Icons (Windows 11) with Segoe MDL2 Assets (Windows 10) as the
'  fallback. Every codepoint below was checked with GetGlyphIndicesW against
'  BOTH fonts on 2026-12-08 (76 glyphs, none missing), so the fallback draws
'  the same picture. See docs/DESIGN_SYSTEM.md §5.
'
'      Icons.Draw(g, Icons.Cart, rect, Theme.N600, 16)
'      btn.Image = Icons.ToBitmap(Icons.Print, 16, Theme.N700)   ' cached, never dispose
' =============================================================================
Public NotInheritable Class Icons

    Private Sub New()
    End Sub

    Public Shared ReadOnly Home As String = ChrW(&HE80F)
    Public Shared ReadOnly Cart As String = ChrW(&HE7BF)
    Public Shared ReadOnly History As String = ChrW(&HE81C)
    Public Shared ReadOnly Returns As String = ChrW(&HE7A7)
    Public Shared ReadOnly Card As String = ChrW(&HE8C7)
    Public Shared ReadOnly Bank As String = ChrW(&HE825)
    Public Shared ReadOnly Box As String = ChrW(&HE7B8)
    Public Shared ReadOnly Warning As String = ChrW(&HE7BA)
    Public Shared ReadOnly Checklist As String = ChrW(&HE9D5)
    Public Shared ReadOnly Document As String = ChrW(&HE8A5)
    Public Shared ReadOnly Library As String = ChrW(&HE8F1)
    Public Shared ReadOnly Truck As String = ChrW(&HE806)
    Public Shared ReadOnly People As String = ChrW(&HE716)
    Public Shared ReadOnly Contact As String = ChrW(&HE77B)
    Public Shared ReadOnly Chart As String = ChrW(&HE9D9)
    Public Shared ReadOnly Calculator As String = ChrW(&HE8EF)
    Public Shared ReadOnly Settings As String = ChrW(&HE713)
    Public Shared ReadOnly Bell As String = ChrW(&HEA8F)
    Public Shared ReadOnly SignOut As String = ChrW(&HF3B1)
    Public Shared ReadOnly Menu As String = ChrW(&HE700)
    Public Shared ReadOnly Search As String = ChrW(&HE721)
    Public Shared ReadOnly Add As String = ChrW(&HE710)
    Public Shared ReadOnly Minus As String = ChrW(&HE738)
    Public Shared ReadOnly Edit As String = ChrW(&HE70F)
    Public Shared ReadOnly Delete As String = ChrW(&HE74D)
    Public Shared ReadOnly Close As String = ChrW(&HE711)
    Public Shared ReadOnly Check As String = ChrW(&HE73E)
    Public Shared ReadOnly ChevronRight As String = ChrW(&HE76C)
    Public Shared ReadOnly ChevronLeft As String = ChrW(&HE76B)
    Public Shared ReadOnly ChevronDown As String = ChrW(&HE70D)
    Public Shared ReadOnly ChevronUp As String = ChrW(&HE70E)
    Public Shared ReadOnly Back As String = ChrW(&HE72B)
    Public Shared ReadOnly TrendUp As String = ChrW(&HE70E)
    Public Shared ReadOnly TrendDown As String = ChrW(&HE70D)
    Public Shared ReadOnly Eye As String = ChrW(&HE7B3)
    Public Shared ReadOnly EyeOff As String = ChrW(&HED1A)
    Public Shared ReadOnly Print As String = ChrW(&HE749)
    Public Shared ReadOnly Save As String = ChrW(&HE74E)
    Public Shared ReadOnly Download As String = ChrW(&HE896)
    Public Shared ReadOnly Phone As String = ChrW(&HE717)
    Public Shared ReadOnly Mail As String = ChrW(&HE715)
    Public Shared ReadOnly Location As String = ChrW(&HE707)
    Public Shared ReadOnly Lock As String = ChrW(&HE72E)
    Public Shared ReadOnly Clock As String = ChrW(&HE823)
    Public Shared ReadOnly Calendar As String = ChrW(&HE787)
    Public Shared ReadOnly Info As String = ChrW(&HE946)
    Public Shared ReadOnly ErrorBadge As String = ChrW(&HEA39)
    Public Shared ReadOnly Completed As String = ChrW(&HE930)
    Public Shared ReadOnly Filter As String = ChrW(&HE71C)
    Public Shared ReadOnly Sort As String = ChrW(&HE8CB)
    Public Shared ReadOnly Copy As String = ChrW(&HE8C8)
    Public Shared ReadOnly List As String = ChrW(&HE8FD)
    Public Shared ReadOnly Sync As String = ChrW(&HE895)
    Public Shared ReadOnly Pin As String = ChrW(&HE718)
    Public Shared ReadOnly Folder As String = ChrW(&HE8B7)
    Public Shared ReadOnly Page As String = ChrW(&HE7C3)
    Public Shared ReadOnly Repair As String = ChrW(&HE90F)
    Public Shared ReadOnly Power As String = ChrW(&HE7E8)
    Public Shared ReadOnly Cancel As String = ChrW(&HE8BB)
    Public Shared ReadOnly Tag As String = ChrW(&HE8EC)      ' discount
    ' Window buttons (ChromeMinimize / ChromeMaximize / ChromeRestore / ChromeClose):
    ' the glyphs Windows itself uses, in both Segoe Fluent Icons and MDL2 Assets.
    Public Shared ReadOnly WindowMinimize As String = ChrW(&HE921)
    Public Shared ReadOnly WindowMaximize As String = ChrW(&HE922)
    Public Shared ReadOnly WindowRestore As String = ChrW(&HE923)
    Public Shared ReadOnly WindowClose As String = ChrW(&HE8BB)
    Public Shared ReadOnly Pause As String = ChrW(&HE769)    ' hold a sale

    ' ── The font ─────────────────────────────────────────────────────────────
    Public Shared ReadOnly Family As String = PickFamily()

    Private Shared Function PickFamily() As String
        Try
            Using fonts As New InstalledFontCollection()
                Dim hasMdl As Boolean = False
                For Each ff As FontFamily In fonts.Families
                    If String.Equals(ff.Name, "Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase) Then
                        Return ff.Name
                    End If
                    If String.Equals(ff.Name, "Segoe MDL2 Assets", StringComparison.OrdinalIgnoreCase) Then hasMdl = True
                Next
                If hasMdl Then Return "Segoe MDL2 Assets"
            End Using
        Catch
        End Try
        Return "Segoe MDL2 Assets"
    End Function

    ''' <summary>The icon font at a pixel size (cached by Theme).</summary>
    Public Shared Function IconFont(px As Integer) As Font
        Return Theme.GetFont(Family, px, FontStyle.Regular, GraphicsUnit.Pixel)
    End Function

    ''' <summary>Draws a glyph centred in rect.</summary>
    Public Shared Sub Draw(g As Graphics, glyph As String, rect As Rectangle, color As Color,
                           Optional px As Integer = 16)
        If String.IsNullOrEmpty(glyph) OrElse rect.Width <= 0 OrElse rect.Height <= 0 Then Return
        TextRenderer.DrawText(g, glyph, IconFont(px), rect, color,
            TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter Or
            TextFormatFlags.NoPadding Or TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine)
    End Sub

    ''' <summary>
    ''' Draws a glyph with GDI+ so it can carry alpha (fade-ins) on any
    ''' surface. TextRenderer ignores alpha.
    ''' </summary>
    Public Shared Sub DrawAlpha(g As Graphics, glyph As String, rect As RectangleF, color As Color,
                                Optional px As Integer = 16)
        If String.IsNullOrEmpty(glyph) Then Return
        Dim oldHint = g.TextRenderingHint
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit
        Using br As New SolidBrush(color), sf As New StringFormat(StringFormat.GenericTypographic) With {
                  .Alignment = StringAlignment.Center, .LineAlignment = StringAlignment.Center}
            g.DrawString(glyph, IconFont(px), br, rect, sf)
        End Using
        g.TextRenderingHint = oldHint
    End Sub

    ' ── Bitmaps for controls that need an Image (designer nav buttons) ──────
    Private Shared ReadOnly _bitmaps As New Dictionary(Of String, Bitmap)

    ''' <summary>A cached, transparent bitmap of a glyph. Never dispose it.</summary>
    Public Shared Function ToBitmap(glyph As String, px As Integer, color As Color) As Bitmap
        Dim key As String = AscW(glyph).ToString() & "|" & px & "|" & color.ToArgb()
        SyncLock _bitmaps
            Dim bmp As Bitmap = Nothing
            If _bitmaps.TryGetValue(key, bmp) Then Return bmp
            Dim size As Integer = px + 4
            bmp = New Bitmap(size, size)
            Using g As Graphics = Graphics.FromImage(bmp)
                g.Clear(Theme.Clear)
                DrawAlpha(g, glyph, New RectangleF(0, 0, size, size), color, px)
            End Using
            _bitmaps(key) = bmp
            Return bmp
        End SyncLock
    End Function

End Class
