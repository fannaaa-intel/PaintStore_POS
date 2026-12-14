Imports MySql.Data.MySqlClient

' =============================================================================
'  LedgerExclusions - entries the accountant removed from the books (Dec 2026).
'
'  The ledger is GENERATED from sales, returns, deliveries received and cash
'  movements; it has no journal rows of its own to delete. Deleting the sale,
'  return or PO would break stock and history, so instead a "deleted" entry is
'  one row in ledger_exclusions (migrations.sql section 29):
'
'      source_type  sale | return | receipt | cash
'      source_id    sales.sale_id | returns.return_id | cash_movements.movement_id
'                   | receipt: the FIRST stock_movements.movement_id of that
'                     delivery (one Receive Goods save = one PO + one timestamp)
'
'  A whole entry is excluded together, never one line, so every entry left in
'  the books still balances and so does the Trial Balance.
'
'  WHERE IT APPLIES (the accountant's books only): Journal Entries, General
'  Ledger, Trial Balance, Income Statement, Balance Sheet (and their PDF /
'  print), Accountant Dashboard totals. Operational screens - Payables, Sales
'  History, Inventory, Procurement, Admin Financial Reports - keep showing the
'  real records.
'
'  On a database without the table every filter here is empty, so nothing
'  changes until the migration is run.
' =============================================================================
Public Module LedgerExclusions

    Public Const TypeSale As String = "sale"
    Public Const TypeReturn As String = "return"
    Public Const TypeReceipt As String = "receipt"
    Public Const TypeCash As String = "cash"

    ' Cached only once found: a database migrated while the app runs is picked
    ' up on the next screen load.
    Private _tableKnown As Boolean = False

    Public Function TableExists(conn As MySqlConnection) As Boolean
        If _tableKnown Then Return True
        Try
            Using cmd As New MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.tables " &
                "WHERE table_schema = DATABASE() AND table_name = 'ledger_exclusions'", conn)
                _tableKnown = Convert.ToInt32(cmd.ExecuteScalar()) > 0
            End Using
        Catch ex As Exception
            ErrorLog.Write("LedgerExclusions.TableExists", ex)
        End Try
        Return _tableKnown
    End Function

    ''' <summary>
    ''' " AND NOT EXISTS (...)" leaving out excluded rows of one source type,
    ''' or "" when the table is not there yet. idExpr is the row's id column,
    ''' e.g. "s.sale_id". sourceType must be one of the Type* constants.
    ''' </summary>
    Public Function AndNotExcluded(conn As MySqlConnection, sourceType As String, idExpr As String) As String
        If Not TableExists(conn) Then Return ""
        Return " AND NOT EXISTS (SELECT 1 FROM ledger_exclusions le " &
               "WHERE le.source_type = '" & sourceType & "' AND le.source_id = " & idExpr & ") "
    End Function

    ''' <summary>
    ''' Condition on a receipt row (PurchaseCost.ReceiptRowsSql columns: po_id,
    ''' received_at) that is False when its delivery was excluded. "" when the
    ''' table is not there yet.
    ''' </summary>
    Public Function ReceiptNotExcluded(conn As MySqlConnection, rowAlias As String) As String
        If Not TableExists(conn) Then Return ""
        Return "NOT EXISTS (SELECT 1 FROM ledger_exclusions le " &
               "JOIN stock_movements xm ON xm.movement_id = le.source_id " &
               "WHERE le.source_type = 'receipt' AND xm.reference_type = 'receive' " &
               "AND xm.reference_id = " & rowAlias & ".po_id AND xm.created_at = " & rowAlias & ".received_at)"
    End Function

    ''' <summary>Every excluded entry, as "type:id" keys.</summary>
    Public Function LoadKeys(conn As MySqlConnection) As HashSet(Of String)
        Dim keys As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        If Not TableExists(conn) Then Return keys
        Using cmd As New MySqlCommand("SELECT source_type, source_id FROM ledger_exclusions", conn)
            Using rdr = cmd.ExecuteReader()
                While rdr.Read()
                    keys.Add(KeyOf(rdr.GetString(0), Convert.ToInt32(rdr("source_id"))))
                End While
            End Using
        End Using
        Return keys
    End Function

    Public Function KeyOf(sourceType As String, sourceId As Integer) As String
        Return sourceType & ":" & sourceId.ToString()
    End Function

    ''' <summary>
    ''' Takes a whole entry out of the books. Returns "" on success, otherwise
    ''' the message to show.
    ''' </summary>
    Public Function Exclude(sourceType As String, sourceId As Integer, refNo As String,
                            reason As String) As String
        If Not Permissions.Can(Permissions.EditLedger) Then
            Return Permissions.DeniedMessage("delete ledger entries")
        End If
        reason = If(reason, "").Trim()
        If reason.Length > 255 Then reason = reason.Substring(0, 255)
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                If Not TableExists(conn) Then
                    Return "The database is missing the ledger_exclusions table. " &
                           "Import UPDATE_migrations.sql (in the LATEST folder inside Database) first."
                End If
                Using cmd As New MySqlCommand(
                    "INSERT IGNORE INTO ledger_exclusions (source_type, source_id, ref_no, excluded_by, reason) " &
                    "VALUES (@t, @id, @ref, @by, @reason)", conn)
                    cmd.Parameters.AddWithValue("@t", sourceType)
                    cmd.Parameters.AddWithValue("@id", sourceId)
                    cmd.Parameters.AddWithValue("@ref", If(refNo, ""))
                    cmd.Parameters.AddWithValue("@by", If(Session.CurrentUserId = 0, CObj(DBNull.Value), CObj(Session.CurrentUserId)))
                    cmd.Parameters.AddWithValue("@reason", If(reason = "", CObj(DBNull.Value), CObj(reason)))
                    cmd.ExecuteNonQuery()
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("LedgerExclusions.Exclude", ex)
            Return "The entry could not be deleted: " & ErrorLog.ForUser(ex)
        End Try
        ActivityLog.Record("LEDGER_ENTRY_DELETED", "ledger_" & sourceType, sourceId,
                           refNo & If(reason = "", "", " - reason: " & reason))
        Return ""
    End Function

    ''' <summary>Puts an excluded entry back in the books. "" on success.</summary>
    Public Function Restore(sourceType As String, sourceId As Integer, refNo As String) As String
        If Not Permissions.Can(Permissions.EditLedger) Then
            Return Permissions.DeniedMessage("restore ledger entries")
        End If
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                If Not TableExists(conn) Then Return ""
                Using cmd As New MySqlCommand(
                    "DELETE FROM ledger_exclusions WHERE source_type = @t AND source_id = @id", conn)
                    cmd.Parameters.AddWithValue("@t", sourceType)
                    cmd.Parameters.AddWithValue("@id", sourceId)
                    cmd.ExecuteNonQuery()
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("LedgerExclusions.Restore", ex)
            Return "The entry could not be restored: " & ErrorLog.ForUser(ex)
        End Try
        ActivityLog.Record("LEDGER_ENTRY_RESTORED", "ledger_" & sourceType, sourceId, refNo)
        Return ""
    End Function

End Module
