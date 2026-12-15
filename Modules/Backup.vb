Imports System.Configuration
Imports System.IO
Imports MySql.Data.MySqlClient

' =============================================================================
'  Backup - whole-database backup and restore (Settings > Database Backup).
'  Admin and Inventory can back up. The Admin can restore; Inventory can only
'  with an Admin's password typed at the time (AdminApprovalModal).
'
'  A backup is a plain .sql file written by mysqldump: it can be restored
'  from this screen, or pasted into phpMyAdmin if this PC is lost.
'
'  TOOLS
'  The XAMPP tools are preferred (C:\xampp\mysql\bin) - migrations.sql explains
'  why the MySQL 8.0 client must not be used against this MariaDB database.
'  Client laptops have no XAMPP, so there Back Up and Restore just say
'  "Backups can only be made on the server laptop." --hex-blob keeps the
'  pictures in stored_images (section 31) byte-exact in the .sql file.
'  Connection details come from the same PosDb connection string the app uses,
'  so a backup always targets the database the POS is actually running on.
'
'  RESTORE
'  Restoring replaces EVERYTHING with the file's contents. So before it runs,
'  a safety backup of the current data is taken automatically; if the restore
'  was a mistake, that file puts things back.
' =============================================================================
Public Module Backup

    Private ReadOnly ToolDirs As String() = {
        "C:\xampp\mysql\bin",
        "D:\xampp\mysql\bin"
    }

    ' Default folder: "Backups" beside the program.
    Public ReadOnly Property DefaultFolder As String
        Get
            Return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Backups")
        End Get
    End Property

    ' Client laptops connect to the server laptop's MySQL and have no XAMPP,
    ' so they have neither mysqldump.exe nor mysql.exe.
    Public Const ServerOnlyMessage As String = "Backups can only be made on the server laptop."
    Public Const RestoreServerOnlyMessage As String = "Backups can only be restored on the server laptop."

    ' True when this laptop has the tools to back up (and restore).
    Public Function ToolsAvailable() As Boolean
        Return FindTool("mysqldump.exe") <> "" AndAlso FindTool("mysql.exe") <> ""
    End Function

    ' Full path of a MySQL tool (mysqldump.exe / mysql.exe), or "" if absent.
    Public Function FindTool(exeName As String) As String
        For Each d In ToolDirs
            Dim p As String = Path.Combine(d, exeName)
            If File.Exists(p) Then Return p
        Next
        Return ""
    End Function

    Private Function ConnInfo() As MySqlConnectionStringBuilder
        Return New MySqlConnectionStringBuilder(
            ConfigurationManager.ConnectionStrings("PosDb").ConnectionString)
    End Function

    ' Backups already in a folder, newest first.
    Public Function ListBackups(folder As String) As List(Of FileInfo)
        If Not Directory.Exists(folder) Then Return New List(Of FileInfo)
        Return New DirectoryInfo(folder).GetFiles("*.sql").
            OrderByDescending(Function(f) f.LastWriteTime).ToList()
    End Function

    ' Writes a backup into the folder. Returns the file path; errorMessage is
    ' "" on success.
    Public Function Create(folder As String, ByRef errorMessage As String,
                           Optional tag As String = "") As String
        errorMessage = ""
        If Not Permissions.Can(Permissions.BackupData) Then
            errorMessage = Permissions.DeniedMessage("make a backup")
            Return ""
        End If
        Dim dump As String = FindTool("mysqldump.exe")
        If dump = "" Then
            errorMessage = ServerOnlyMessage
            Return ""
        End If

        Dim cs = ConnInfo()
        Try
            Directory.CreateDirectory(folder)
        Catch ex As Exception
            errorMessage = "Cannot use that folder: " & ErrorLog.ForUser(ex)
            Return ""
        End Try

        Dim fileName As String = cs.Database & "_" & DateTime.Now.ToString("yyyy-MM-dd_HHmmss") &
                                 If(tag = "", "", "_" & tag) & ".sql"
        Dim outPath As String = Path.Combine(folder, fileName)

        ' --single-transaction: a consistent snapshot without locking the tills.
        ' --routines/--events/--triggers: everything, not just the tables.
        Dim args As String =
            "--host=" & Quote(cs.Server) & " --port=" & cs.Port.ToString() &
            " --user=" & Quote(cs.UserID) &
            " --single-transaction --routines --events --triggers --hex-blob" &
            " --default-character-set=utf8mb4" &
            " --result-file=" & Quote(outPath) & " " & Quote(cs.Database)

        Dim err As String = Run(dump, args, cs.Password, stdinFile:=Nothing)
        If err <> "" Then
            Try : File.Delete(outPath) : Catch : End Try
            errorMessage = "Backup failed: " & err
            Return ""
        End If
        If Not File.Exists(outPath) OrElse New FileInfo(outPath).Length = 0 Then
            errorMessage = "Backup failed: the file came out empty."
            Return ""
        End If

        ActivityLog.Record("BACKUP_CREATE", "database", Nothing, fileName)
        Return outPath
    End Function

    ' Replaces the database with a backup file. Takes a safety backup first.
    ' Returns "" on success, else what went wrong; safetyPath is set to the
    ' safety backup's location either way (when one was made).
    ' approval: the Admin who typed their password, when the person signed in
    ' is not the Admin.
    Public Function RestoreFrom(sqlFile As String, ByRef safetyPath As String,
                                Optional approval As AdminApprovalModal.Result = Nothing) As String
        safetyPath = ""
        ' Backing up is open to Inventory staff; replacing every record needs an Admin.
        Dim isAdmin As Boolean = String.Equals(Session.CurrentRole, "Admin", StringComparison.OrdinalIgnoreCase)
        If isAdmin Then
            If Not Permissions.Can(Permissions.RestoreData) Then Return Permissions.DeniedMessage("restore a backup")
        ElseIf approval Is Nothing OrElse approval.AdminId <= 0 OrElse Not Permissions.Can(Permissions.BackupData) Then
            Return "An Admin must approve restoring a backup."
        End If
        Dim mysql As String = FindTool("mysql.exe")
        If mysql = "" Then Return RestoreServerOnlyMessage
        Dim fileErr As String = CheckFile(sqlFile)
        If fileErr <> "" Then Return fileErr

        Dim safetyErr As String = ""
        safetyPath = Create(DefaultFolder, safetyErr, tag:="before-restore")
        If safetyErr <> "" Then
            Return "Restore was NOT started, because a safety copy of the current data " &
                   "could not be made first. " & safetyErr
        End If

        Dim cs = ConnInfo()
        Dim args As String =
            "--host=" & Quote(cs.Server) & " --port=" & cs.Port.ToString() &
            " --user=" & Quote(cs.UserID) &
            " --default-character-set=utf8mb4 " & Quote(cs.Database)

        Dim err As String = Run(mysql, args, cs.Password, stdinFile:=sqlFile)
        If err <> "" Then Return "Restore failed: " & err

        ' The restored database may have a different shape; let every screen
        ' re-check which optional columns and tables exist.
        AccountRequests.ResetSchemaCache()
        PaymentMethods.ResetSchemaCache()
        ActivityLog.Record("BACKUP_RESTORE", "database", Nothing, Path.GetFileName(sqlFile) &
                           If(approval Is Nothing, "",
                              " - approved by " & approval.AdminName & ", reason: " & approval.Reason))
        Return ""
    End Function

    ' Is this really a backup of THIS system? Browse lets any .sql be picked,
    ' and running the wrong one (an update script, another program's database)
    ' could damage the data before failing. "" when it looks right.
    Public Function CheckFile(sqlFile As String) As String
        If Not File.Exists(sqlFile) Then Return "That backup file no longer exists."
        Dim needed As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase) From {"users", "products", "sales"}
        Dim dbName As String = ConnInfo().Database
        Try
            For Each line In File.ReadLines(sqlFile)
                If line.Length > 400 Then Continue For   ' data rows
                Dim m = System.Text.RegularExpressions.Regex.Match(line,
                    "^\s*CREATE TABLE (?:IF NOT EXISTS )?`?(\w+)`?", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                If m.Success Then
                    needed.Remove(m.Groups(1).Value)
                    Continue For
                End If
                m = System.Text.RegularExpressions.Regex.Match(line,
                    "^\s*USE\s+`?([^`;\s]+)`?\s*;", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                If m.Success AndAlso Not String.Equals(m.Groups(1).Value, dbName, StringComparison.OrdinalIgnoreCase) Then
                    Return "That file is for another database (" & m.Groups(1).Value & "), so it was not restored."
                End If
            Next
        Catch ex As Exception
            Return "That file could not be read: " & ErrorLog.ForUser(ex)
        End Try
        If needed.Count > 0 Then Return "That file is not a full backup of this system, so it was not restored."
        Return ""
    End Function

    ' Runs a MySQL tool and waits. The password goes through MYSQL_PWD rather
    ' than the command line, where any other program could read it.
    Private Function Run(exe As String, args As String, password As String,
                         stdinFile As String) As String
        Dim psi As New ProcessStartInfo(exe, args) With {
            .UseShellExecute = False,
            .CreateNoWindow = True,
            .RedirectStandardError = True,
            .RedirectStandardOutput = True,
            .RedirectStandardInput = stdinFile IsNot Nothing
        }
        If Not String.IsNullOrEmpty(password) Then psi.EnvironmentVariables("MYSQL_PWD") = password

        Try
            Using p As Process = Process.Start(psi)
                ' Read stderr/stdout on other threads so a chatty tool cannot
                ' fill its pipe and deadlock while we wait for it.
                Dim errTask = p.StandardError.ReadToEndAsync()
                Dim outTask = p.StandardOutput.ReadToEndAsync()
                If stdinFile IsNot Nothing Then
                    Using src As New FileStream(stdinFile, FileMode.Open, FileAccess.Read)
                        src.CopyTo(p.StandardInput.BaseStream)
                    End Using
                    p.StandardInput.Close()
                End If
                p.WaitForExit()
                Dim stderr As String = errTask.Result.Trim()
                If p.ExitCode <> 0 Then
                    Return If(stderr = "", "exit code " & p.ExitCode.ToString(), stderr)
                End If
            End Using
            Return ""
        Catch ex As Exception
            Return ex.Message
        End Try
    End Function

    ' Days since the last backup made from ANY computer (read from the
    ' activity log, so a backup saved to a USB folder still counts).
    ' -1 = never backed up; Nothing = could not tell (database unreachable).
    Public Function DaysSinceLastBackup() As Integer?
        Try
            Using cn = Db.GetConnection()
                cn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT DATEDIFF(NOW(), MAX(created_at)) FROM activity_logs " &
                    "WHERE action = 'BACKUP_CREATE'", cn)
                    Dim o = cmd.ExecuteScalar()
                    If o Is Nothing OrElse IsDBNull(o) Then Return -1
                    Return Convert.ToInt32(o)
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("Backup.DaysSinceLastBackup", ex)
            Return Nothing
        End Try
    End Function

    ' Shown to the Admin after sign-in when the newest backup is more than a
    ' day old (or there is none). Offers to make one on the spot into the
    ' default folder; the Settings screen is still the place to pick another.
    Public Sub RemindIfStale()
        If Not Permissions.Can(Permissions.BackupData) Then Return
        Dim days As Integer? = DaysSinceLastBackup()
        If Not days.HasValue OrElse (days.Value >= 0 AndAlso days.Value < 1) Then Return

        Dim msg As String = If(days.Value < 0,
            "This database has never been backed up.",
            "The last backup was " & days.Value & If(days.Value = 1, " day", " days") & " ago.") &
            Environment.NewLine & Environment.NewLine &
            "If " & If(Db.IsServerLaptop, "this computer", "the server laptop") & " breaks or is stolen, every sale and stock record since then is lost." &
            Environment.NewLine & Environment.NewLine
        ' A client laptop cannot make one: say where to do it instead of
        ' offering a button that would fail.
        If FindTool("mysqldump.exe") = "" Then
            AppModal.Show(msg & ServerOnlyMessage & " Sign in there and use Settings > Database Backup.",
                          "Backup Reminder", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        msg &= "Back up now? (Takes a few seconds. Copy the file to a USB drive afterwards.)"
        If AppModal.Show(msg, "Backup Reminder", MessageBoxButtons.YesNo,
                         MessageBoxIcon.Warning) <> DialogResult.Yes Then Return

        Dim err As String = ""
        Dim path As String
        Cursor.Current = Cursors.WaitCursor
        Try
            path = Create(DefaultFolder, err)
        Finally
            Cursor.Current = Cursors.Default
        End Try
        If err <> "" Then
            AppModal.Show(err, "Backup", MessageBoxButtons.OK, MessageBoxIcon.Error)
        Else
            AppModal.Show("Backup saved:" & Environment.NewLine & path, "Backup Complete",
                          MessageBoxButtons.OK, MessageBoxIcon.Information)
        End If
    End Sub

    Private Function Quote(s As String) As String
        Return """" & If(s, "").Replace("""", "") & """"
    End Function

End Module
