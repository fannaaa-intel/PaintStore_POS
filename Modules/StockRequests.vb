Imports MySql.Data.MySqlClient

' =============================================================================
'  StockRequests - Inventory asks Procurement; Procurement asks the Admin.
'
'  THE FLOW (migrations.sql section 28a, Dec 2026)
'    Inventory  -> Stock Request  -> Procurement
'                   Pending    waiting for Procurement
'                   Converted  Procurement made a PR from it (pr_source_requests)
'                   Rejected   Procurement refused it; reason in review_note
'    Procurement -> PR -> Admin  (Pending -> Approved / Rejected -> Quoted ->
'                                 Converted = on a purchase order)
'
'  Both kinds live in purchase_requests (request_type) and share the request
'  form, the lines table and the REQ-0000 numbering. Only a PR ever reaches
'  the admin, a quotation or a purchase order: every read that feeds those
'  screens adds PrOnly().
'
'  UN-MIGRATED DATABASE
'  Before section 28 every request is a PR, so PrOnly() adds nothing and
'  StockOnly() matches nothing. Saving a Stock Request then refuses with a
'  "run the update" message rather than sending it to the admin by mistake.
' =============================================================================
Public Module StockRequests

    Public Const TypeStock As String = "Stock Request"
    Public Const TypePr As String = "PR"

    ' Cached only once found: the column cannot disappear while the app runs,
    ' but a migration can add it.
    Private _hasType As Boolean = False
    Private _hasLinks As Boolean = False

    ''' <summary>True when migration 28 added purchase_requests.request_type.</summary>
    Public Function HasRequestType(conn As MySqlConnection, Optional tx As MySqlTransaction = Nothing) As Boolean
        If _hasType Then Return True
        _hasType = SupplierPayments.ColumnExists(conn, "purchase_requests", "request_type", tx)
        Return _hasType
    End Function

    ''' <summary>True when the pr_source_requests link table exists.</summary>
    Public Function HasLinkTable(conn As MySqlConnection, Optional tx As MySqlTransaction = Nothing) As Boolean
        If _hasLinks Then Return True
        Try
            Using cmd As New MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.tables " &
                "WHERE table_schema = DATABASE() AND table_name = 'pr_source_requests'", conn, tx)
                _hasLinks = Convert.ToInt32(cmd.ExecuteScalar()) > 0
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("StockRequests.HasLinkTable", swallowed)
        End Try
        Return _hasLinks
    End Function

    ''' <summary>" AND x.request_type = 'PR' " - only PRs (empty before migration 28).</summary>
    Public Function PrOnly(conn As MySqlConnection, tableAlias As String,
                           Optional tx As MySqlTransaction = Nothing) As String
        Return If(HasRequestType(conn, tx), " AND " & tableAlias & ".request_type = 'PR' ", " ")
    End Function

    ''' <summary>" AND x.request_type = 'Stock Request' " - matches nothing before migration 28.</summary>
    Public Function StockOnly(conn As MySqlConnection, tableAlias As String,
                              Optional tx As MySqlTransaction = Nothing) As String
        Return If(HasRequestType(conn, tx), " AND " & tableAlias & ".request_type = 'Stock Request' ", " AND 1 = 0 ")
    End Function

    ''' <summary>SQL for a request's type: the column, or 'PR' before migration 28.</summary>
    Public Function TypeSql(conn As MySqlConnection, tableAlias As String) As String
        Return If(HasRequestType(conn), tableAlias & ".request_type", "'PR'")
    End Function

    ''' <summary>
    ''' SQL (one value) listing the PRs a Stock Request was turned into, e.g.
    ''' "REQ-0009 Approved, REQ-0011 Pending". NULL when none / no link table.
    ''' </summary>
    Public Function LinkedPrsSql(conn As MySqlConnection, tableAlias As String) As String
        If Not HasLinkTable(conn) Then Return "NULL"
        Return "(SELECT GROUP_CONCAT(CONCAT('REQ-', LPAD(l.pr_id, 4, '0'), ' ', " &
               "        IF(o.status = 'Converted', 'Ordered', o.status), " &
               "        IF(o.status IN ('Approved','Quoted','Converted') AND " & PrLines.PartialSql(conn, "o") &
               ", ' (partially approved)', '')) ORDER BY l.pr_id SEPARATOR ', ') " &
               " FROM pr_source_requests l JOIN purchase_requests o ON o.request_id = l.pr_id " &
               " WHERE l.stock_request_id = " & tableAlias & ".request_id)"
    End Function

    ''' <summary>SQL (one value): the Stock Requests a PR was made from, e.g. "REQ-0003, REQ-0004".</summary>
    Public Function SourcesSql(conn As MySqlConnection, tableAlias As String) As String
        If Not HasLinkTable(conn) Then Return "NULL"
        Return "(SELECT GROUP_CONCAT(CONCAT('REQ-', LPAD(l.stock_request_id, 4, '0')) " &
               "        ORDER BY l.stock_request_id SEPARATOR ', ') " &
               " FROM pr_source_requests l WHERE l.pr_id = " & tableAlias & ".request_id)"
    End Function

    ''' <summary>A Stock Request changed (converted, rejected or removed) after it was picked.</summary>
    Public Class ChangedException
        Inherits Exception
        Public Sub New(message As String)
            MyBase.New(message)
        End Sub
    End Class

    ' =========================================================================
    '  CONVERT - inside the transaction that saves the new PR.
    '
    '  Each source is locked and re-checked: if Inventory edited it into
    '  something else, removed it, or another Procurement user converted or
    '  rejected it meanwhile, ChangedException rolls the whole PR back.
    ' =========================================================================
    Public Sub LinkSources(conn As MySqlConnection, tx As MySqlTransaction,
                           prId As Integer, sourceIds As IEnumerable(Of Integer))
        For Each sid In sourceIds.Distinct()
            Dim status As String = ""
            Dim kind As String = ""
            Using cmd As New MySqlCommand(
                "SELECT status, request_type FROM purchase_requests WHERE request_id = @id FOR UPDATE", conn, tx)
                cmd.Parameters.AddWithValue("@id", sid)
                Using rdr = cmd.ExecuteReader()
                    If rdr.Read() Then
                        status = rdr("status").ToString()
                        kind = rdr("request_type").ToString()
                    End If
                End Using
            End Using
            If status = "" Then
                Throw New ChangedException(RequestReviewModal.RequestNo(sid) & " was removed by Inventory.")
            End If
            If kind <> TypeStock OrElse status <> "Pending" Then
                Throw New ChangedException(RequestReviewModal.RequestNo(sid) & " is no longer waiting " &
                                           "(it is now " & If(status = "Converted", "converted to a PR", status.ToLower()) & ").")
            End If

            Using cmd As New MySqlCommand(
                "INSERT IGNORE INTO pr_source_requests (pr_id, stock_request_id) VALUES (@pr, @sr)", conn, tx)
                cmd.Parameters.AddWithValue("@pr", prId)
                cmd.Parameters.AddWithValue("@sr", sid)
                cmd.ExecuteNonQuery()
            End Using
            Using cmd As New MySqlCommand(
                "UPDATE purchase_requests SET status = 'Converted', reviewed_by = @uid, reviewed_at = NOW() " &
                "WHERE request_id = @id AND status = 'Pending'", conn, tx)
                cmd.Parameters.AddWithValue("@uid", If(Session.CurrentUserId = 0, CObj(DBNull.Value), CObj(Session.CurrentUserId)))
                cmd.Parameters.AddWithValue("@id", sid)
                cmd.ExecuteNonQuery()
            End Using
        Next
    End Sub

    ' =========================================================================
    '  REJECT - Procurement refuses a Stock Request. Returns "" or why not.
    ' =========================================================================
    Public Function Reject(requestId As Integer, reason As String) As String
        If Not Permissions.Can(Permissions.RequestPurchase) Then Return Permissions.DeniedMessage("reject stock requests")
        If String.IsNullOrWhiteSpace(reason) Then Return "A reason is required so Inventory knows why."
        reason = Left(reason.Trim(), 255)
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                If Not HasRequestType(conn) Then Return NotMigrated()
                Using cmd As New MySqlCommand(
                    "UPDATE purchase_requests SET status = 'Rejected', reviewed_by = @uid, reviewed_at = NOW(), " &
                    "review_note = @r WHERE request_id = @id AND request_type = 'Stock Request' AND status = 'Pending'", conn)
                    cmd.Parameters.AddWithValue("@uid", If(Session.CurrentUserId = 0, CObj(DBNull.Value), CObj(Session.CurrentUserId)))
                    cmd.Parameters.AddWithValue("@r", reason)
                    cmd.Parameters.AddWithValue("@id", requestId)
                    If cmd.ExecuteNonQuery() = 0 Then
                        Return "This stock request was already handled, edited or removed. The list will reload."
                    End If
                End Using
            End Using
        Catch ex As Exception
            Return "Could not reject: " & ErrorLog.ForUser(ex)
        End Try
        ActivityLog.Record("STOCKREQ_REJECT", "purchase_request", requestId,
                           RequestReviewModal.RequestNo(requestId) & " - " & Left(reason, 150))
        NotifyRequester(requestId, "rejected by Procurement", "Reason: " & reason)
        Return ""
    End Function

    ' =========================================================================
    '  REMOVE / RESTORE of a PR made from Stock Requests
    ' =========================================================================

    ' Before a Pending PR is deleted: its Stock Requests go back to Procurement's
    ' queue (Pending), unless another PR still carries them.
    Public Sub ReleaseSources(conn As MySqlConnection, tx As MySqlTransaction, prId As Integer)
        If Not HasLinkTable(conn, tx) Then Return
        Dim ids As New List(Of Integer)
        Using cmd As New MySqlCommand(
            "SELECT l.stock_request_id FROM pr_source_requests l " &
            "WHERE l.pr_id = @pr AND NOT EXISTS (SELECT 1 FROM pr_source_requests l2 " &
            "  WHERE l2.stock_request_id = l.stock_request_id AND l2.pr_id <> @pr)", conn, tx)
            cmd.Parameters.AddWithValue("@pr", prId)
            Using rdr = cmd.ExecuteReader()
                While rdr.Read()
                    ids.Add(Convert.ToInt32(rdr(0)))
                End While
            End Using
        End Using
        For Each sid In ids
            Using cmd As New MySqlCommand(
                "UPDATE purchase_requests SET status = 'Pending', reviewed_by = NULL, reviewed_at = NULL " &
                "WHERE request_id = @id AND status = 'Converted'", conn, tx)
                cmd.Parameters.AddWithValue("@id", sid)
                cmd.ExecuteNonQuery()
            End Using
        Next
    End Sub

    ' After the Recycle Bin put a PR (and its links) back: its Stock Requests
    ' are converted again.
    Public Sub AfterPrRestored(conn As MySqlConnection, tx As MySqlTransaction, prId As Integer)
        If Not HasLinkTable(conn, tx) Then Return
        Using cmd As New MySqlCommand(
            "UPDATE purchase_requests s JOIN pr_source_requests l ON l.stock_request_id = s.request_id " &
            "SET s.status = 'Converted' WHERE l.pr_id = @pr AND s.status = 'Pending'", conn, tx)
            cmd.Parameters.AddWithValue("@pr", prId)
            cmd.ExecuteNonQuery()
        End Using
    End Sub

    ' =========================================================================
    '  NOTIFY - email the requester (same mechanism as payment method requests).
    '  Silent when mail is not set up or the account has no email; the status
    '  is always visible on screen (My Requests / Purchase Requests).
    ' =========================================================================
    Public Sub NotifyRequester(requestId As Integer, verb As String, detail As String,
                               Optional whereToLook As String = "Low Stock Alerts > My Requests")
        Try
            If Not Mailer.IsConfigured() Then Return
            Dim userId As Integer = 0
            Dim name As String = ""
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT pr.requested_by, COALESCE(u.full_name, '') AS nm FROM purchase_requests pr " &
                    "LEFT JOIN users u ON u.user_id = pr.requested_by WHERE pr.request_id = @id", conn)
                    cmd.Parameters.AddWithValue("@id", requestId)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            userId = Convert.ToInt32(rdr("requested_by"))
                            name = rdr("nm").ToString()
                        End If
                    End Using
                End Using
            End Using
            If userId = 0 OrElse userId = Session.CurrentUserId Then Return
            Dim email As String = AccountRequests.GetEmail(userId)
            If email = "" Then Return
            Dim no As String = RequestReviewModal.RequestNo(requestId)
            Mailer.SendInBackground(email,
                "Your request " & no & " was " & verb,
                "Hello " & name & "," & vbCrLf & vbCrLf &
                "Your request " & no & " was " & verb & "." & vbCrLf & vbCrLf &
                detail & vbCrLf & vbCrLf &
                "You can follow all your requests in " & whereToLook & "." & vbCrLf & vbCrLf &
                "- " & StoreSettings.StoreName,
                "purchase_request", requestId)
        Catch swallowed As Exception
            ErrorLog.Write("StockRequests.NotifyRequester", swallowed)
        End Try
    End Sub

    Public Function NotMigrated() As String
        Return "Stock requests are not set up on this database yet. Run migrations.sql " &
               "(section 28) from the Database folder, then try again."
    End Function

End Module
