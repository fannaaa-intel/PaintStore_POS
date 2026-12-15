Imports System.Collections.Generic
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Drawing.Imaging
Imports System.IO
Imports System.Threading
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  SharedImages - product photos and supplier logos, shared by every laptop.
'
'  One server laptop runs MySQL; the others connect to it over Wi-Fi. Pictures
'  used to live only as files in ProductImages\ / SupplierImages\ on the laptop
'  that added them, so the other laptops showed blank tiles.
'
'  Now every picture is ALSO kept in the database, in stored_images
'  (migrations.sql section 31), keyed by the very text products.image_path /
'  suppliers.image_path already hold (e.g. "ProductImages\PROD_ab12.png").
'  Nothing that reads image_path had to change:
'
'    Adding     the file is copied into the folder as before, then uploaded.
'    Showing    ImageCache.ToFullPath looks for the file on disk; when this
'               laptop does not have it, Download() writes the database copy
'               into the same folder, once. Every later look is a plain file.
'               File names carry a GUID, so a replaced picture is a new key
'               and a cached copy can never be out of date.
'    Older      UploadMissingInBackground() runs at the log-in screen: any
'    pictures   picture a product or supplier points to, that this laptop has
'               on disk and the database does not, is uploaded.
'
'  Size: XAMPP's MySQL accepts at most 1 MB per statement (max_allowed_packet)
'  and a backup writes each picture as hex (twice the size). So anything over
'  MaxBytes is shrunk to a JPEG first. That is still far larger than any tile
'  the app draws.
'
'  Without section 31 everything behaves exactly as before (local files only).
' =============================================================================
Public Module SharedImages

    Public Const MaxBytes As Integer = 400 * 1024

    ' How long a "not in the database" answer, or an unreachable database, is
    ' remembered. Thumbnails are requested on every paint; without this a
    ' missing picture would cost a database round-trip each time.
    Private Const RetryAfterMinutes As Integer = 2

    Private ReadOnly _lock As New Object()
    Private ReadOnly _misses As New Dictionary(Of String, DateTime)(StringComparer.OrdinalIgnoreCase)
    Private _offlineUntil As DateTime = DateTime.MinValue
    Private _hasTable As Boolean?

    ''' <summary>True when stored_images exists (section 31 has been run).</summary>
    Public Function HasTable() As Boolean
        If _hasTable.HasValue Then Return _hasTable.Value
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM information_schema.tables " &
                    "WHERE table_schema = DATABASE() AND table_name = 'stored_images'", conn)
                    _hasTable = Convert.ToInt32(cmd.ExecuteScalar()) > 0
                End Using
            End Using
            Return _hasTable.Value
        Catch ex As Exception
            ' Unreachable: do not remember the answer, ask again later - but
            ' not for every tile on the screen, each waiting out a timeout.
            SyncLock _lock
                _offlineUntil = DateTime.Now.AddMinutes(RetryAfterMinutes)
            End SyncLock
            ErrorLog.Write("SharedImages.HasTable", ex)
            Return False
        End Try
    End Function

    ''' <summary>
    ''' Write the database copy of a picture to targetPath. False when there is
    ''' none or the database cannot be reached; the caller then shows no picture,
    ''' as it always did for a missing file. Never throws.
    ''' </summary>
    Public Function Download(imageKey As String, targetPath As String) As Boolean
        If String.IsNullOrWhiteSpace(imageKey) OrElse String.IsNullOrWhiteSpace(targetPath) Then Return False
        Dim retry As DateTime
        SyncLock _lock
            If File.Exists(targetPath) Then Return True
            If DateTime.Now < _offlineUntil Then Return False
            If _misses.TryGetValue(imageKey, retry) AndAlso DateTime.Now < retry Then Return False
        End SyncLock

        Try
            If Not HasTable() Then
                RememberMiss(imageKey)
                Return False
            End If

            Dim data As Byte() = Nothing
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT image_data FROM stored_images WHERE image_key = @k", conn)
                    cmd.Parameters.AddWithValue("@k", imageKey)
                    Dim o As Object = cmd.ExecuteScalar()
                    If o IsNot Nothing AndAlso Not IsDBNull(o) Then data = DirectCast(o, Byte())
                End Using
            End Using
            If data Is Nothing OrElse data.Length = 0 Then
                RememberMiss(imageKey)
                Return False
            End If

            SyncLock _lock
                If File.Exists(targetPath) Then Return True
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath))
                ' Write then rename, so a half-written file is never read as
                ' the picture.
                Dim tmp As String = targetPath & ".part"
                File.WriteAllBytes(tmp, data)
                File.Move(tmp, targetPath)
            End SyncLock
            Return True
        Catch ex As MySqlException
            ' Most likely the server laptop is off or out of range. Stop asking
            ' for a while instead of stalling every tile on a timeout.
            SyncLock _lock
                _offlineUntil = DateTime.Now.AddMinutes(RetryAfterMinutes)
            End SyncLock
            ErrorLog.Write("SharedImages.Download", ex)
            Return False
        Catch ex As Exception
            RememberMiss(imageKey)
            ErrorLog.Write("SharedImages.Download " & imageKey, ex)
            Return False
        End Try
    End Function

    ''' <summary>
    ''' Put a picture in the database under imageKey (its image_path text).
    ''' Returns "" on success - or when section 31 has not been run, in which
    ''' case the picture simply stays on this laptop, as before - otherwise a
    ''' message for the user.
    ''' </summary>
    Public Function Upload(imageKey As String, filePath As String) As String
        If String.IsNullOrWhiteSpace(imageKey) Then Return ""
        Try
            If Not HasTable() Then Return ""
            Dim data As Byte() = PrepareBytes(filePath)
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "INSERT INTO stored_images (image_key, image_data, byte_size) VALUES (@k, @d, @n) " &
                    "ON DUPLICATE KEY UPDATE image_data = VALUES(image_data), " &
                    "  byte_size = VALUES(byte_size), uploaded_at = NOW()", conn)
                    cmd.Parameters.AddWithValue("@k", imageKey)
                    cmd.Parameters.Add("@d", MySqlDbType.LongBlob).Value = data
                    cmd.Parameters.AddWithValue("@n", data.Length)
                    cmd.ExecuteNonQuery()
                End Using
            End Using
            SyncLock _lock
                _misses.Remove(imageKey)
            End SyncLock
            Return ""
        Catch ex As Exception
            ErrorLog.Write("SharedImages.Upload " & imageKey, ex)
            Return ErrorLog.ForUser(ex)
        End Try
    End Function

    ''' <summary>
    ''' Upload a picture just picked in a form. The picture is kept on this
    ''' laptop either way; if the upload fails the user is told, and the
    ''' log-in screen tries again next time (UploadMissingInBackground).
    ''' </summary>
    Public Sub ShareNewPicture(imageKey As String, filePath As String)
        Dim err As String = Upload(imageKey, filePath)
        If err = "" Then Return
        AppModal.Show("The picture was saved on this laptop, but the other laptops cannot see it yet:" &
                      Environment.NewLine & err & Environment.NewLine & Environment.NewLine &
                      "It will be shared automatically the next time the log-in screen opens on this laptop.",
                      "Picture Not Shared", MessageBoxButtons.OK, MessageBoxIcon.Warning)
    End Sub

    ''' <summary>
    ''' Upload, on a background thread, every picture that products or
    ''' suppliers point to, that this laptop has as a file, and that the
    ''' database does not have yet. Called from the log-in screen; quiet.
    ''' </summary>
    Public Sub UploadMissingInBackground()
        ThreadPool.QueueUserWorkItem(
            Sub(state)
                Try
                    UploadMissing()
                Catch ex As Exception
                    ErrorLog.Write("SharedImages.UploadMissing", ex)
                End Try
            End Sub)
    End Sub

    Private Sub UploadMissing()
        If Not HasTable() Then Return
        Dim keys As New List(Of String)
        Using conn = Db.GetConnection()
            conn.Open()
            Dim hasSupplierImages As Boolean
            Using cmd As New MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() " &
                "AND table_name = 'suppliers' AND column_name = 'image_path'", conn)
                hasSupplierImages = Convert.ToInt32(cmd.ExecuteScalar()) > 0
            End Using
            Dim sql As String =
                "SELECT DISTINCT p.image_path FROM products p " &
                "LEFT JOIN stored_images si ON si.image_key = p.image_path " &
                "WHERE p.image_path IS NOT NULL AND p.image_path <> '' AND si.image_key IS NULL"
            If hasSupplierImages Then
                sql &= " UNION SELECT DISTINCT s.image_path FROM suppliers s " &
                       "LEFT JOIN stored_images si ON si.image_key = s.image_path " &
                       "WHERE s.image_path IS NOT NULL AND s.image_path <> '' AND si.image_key IS NULL"
            End If
            Using cmd As New MySqlCommand(sql, conn)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        keys.Add(rdr.GetString(0))
                    End While
                End Using
            End Using
        End Using

        Dim uploaded As Integer = 0
        For Each key In keys
            Dim local As String = ImageCache.FindLocalFile(key)
            If local = "" Then Continue For   ' another laptop has it; it will upload it
            If Upload(key, local) = "" Then uploaded += 1
        Next
        If uploaded > 0 Then ErrorLog.Write("SharedImages", "Shared " & uploaded & " picture(s) from this laptop.")
    End Sub

    Private Sub RememberMiss(imageKey As String)
        SyncLock _lock
            _misses(imageKey) = DateTime.Now.AddMinutes(RetryAfterMinutes)
        End SyncLock
    End Sub

    ' The file's bytes, or a smaller JPEG of it when it is over MaxBytes.
    Private Function PrepareBytes(filePath As String) As Byte()
        Dim original As Byte() = File.ReadAllBytes(filePath)
        If original.Length <= MaxBytes Then Return original

        Dim best As Byte() = original
        Using ms As New MemoryStream(original)
            Using src As Image = Image.FromStream(ms)
                For Each side In {1024, 800, 600, 400, 256}
                    Dim scale As Double = Math.Min(1.0, side / CDbl(Math.Max(src.Width, src.Height)))
                    Dim w As Integer = Math.Max(1, CInt(src.Width * scale))
                    Dim h As Integer = Math.Max(1, CInt(src.Height * scale))
                    Using bmp As New Bitmap(w, h, PixelFormat.Format24bppRgb)
                        Using g As Graphics = Graphics.FromImage(bmp)
                            ' JPEG has no transparency: put see-through logos on white.
                            g.Clear(Color.White)
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic
                            g.DrawImage(src, 0, 0, w, h)
                        End Using
                        best = EncodeJpeg(bmp, 82L)
                    End Using
                    If best.Length <= MaxBytes Then Exit For
                Next
            End Using
        End Using
        Return best
    End Function

    Private Function EncodeJpeg(bmp As Bitmap, quality As Long) As Byte()
        Dim codec As ImageCodecInfo = Nothing
        For Each c In ImageCodecInfo.GetImageEncoders()
            If c.FormatID = ImageFormat.Jpeg.Guid Then codec = c : Exit For
        Next
        Using out As New MemoryStream()
            If codec Is Nothing Then
                bmp.Save(out, ImageFormat.Jpeg)
            Else
                Using ep As New EncoderParameters(1)
                    ep.Param(0) = New EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality)
                    bmp.Save(out, codec, ep)
                End Using
            End If
            Return out.ToArray()
        End Using
    End Function

End Module
