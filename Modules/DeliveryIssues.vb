Imports MySql.Data.MySqlClient

' =============================================================================
'  DeliveryIssues — problems found when a delivery is checked in.
'
'  Receive Goods records, per product line, whether what arrived was:
'
'    Defective   units arrived damaged or wrong. The receiver chooses what
'                happens to them:
'                  Return to Supplier  not stocked; the PO stays open for the
'                                      replacement units
'                  Accept as-is        stocked anyway; kept on record
'    Missing     units never arrived (short delivery). Not stocked; the PO
'                stays open, awaiting the rest from the supplier.
'
'  Stored one row per problem line in goods_receipt_issues (migrations.sql
'  section 22), linked to the goods_receipts row of the delivery it belongs
'  to. Receive Goods writes it; Delivery Tracking, the PO details window and
'  Procurement Reports read it.
'
'  Every reader is tolerant of an un-migrated database: HasTable() is False
'  and the screens simply show no problems, as before.
'
'  WHO DOES WHAT (migrations.sql section 28c, Dec 2026)
'    Inventory receives and records the problem (Receive Goods).
'    Procurement settles it with the supplier (Procurement > Delivery Issues):
'      Open -> Returned to Supplier -> Replaced   (replacements are received
'                                                  by Inventory as usual)
'           -> Credited   supplier credit/refund, no replacement: the units
'                         are no longer owed, so the PO can close
'           -> Closed
'    'Accept as-is' problems are stocked anyway and start Closed.
' =============================================================================
Public Module DeliveryIssues

    ' Values stored in goods_receipt_issues.issue_type / .action_taken. They
    ' must match the ENUMs in migrations.sql section 22 exactly.
    Public Const TYPE_DEFECTIVE As String = "Defective"
    Public Const TYPE_MISSING As String = "Missing"

    Public Const ACTION_RETURN As String = "Return to Supplier"
    Public Const ACTION_ACCEPT As String = "Accept as-is"
    Public Const ACTION_AWAITING As String = "Awaiting Supplier"

    ' goods_receipt_issues.status (migration 28c).
    Public Const STATUS_OPEN As String = "Open"
    Public Const STATUS_RETURNED As String = "Returned to Supplier"
    Public Const STATUS_REPLACED As String = "Replaced"
    Public Const STATUS_CREDITED As String = "Credited"
    Public Const STATUS_CLOSED As String = "Closed"

    ''' <summary>Still needs Procurement: Open, or sent back and waiting for replacements.</summary>
    Public Function IsUnresolved(status As String) As Boolean
        Return status = STATUS_OPEN OrElse status = STATUS_RETURNED
    End Function

    Public Class Issue
        Public IssueId As Integer
        Public PoId As Integer
        Public ProductId As Integer
        Public ProductName As String = ""
        Public IssueType As String = ""
        Public Qty As Integer
        Public Details As String = ""
        Public Action As String = ""
        Public RecordedAt As DateTime
        Public Status As String = ""            ' "" before migration 28c
        Public ResolutionNote As String = ""
        Public PoNo As String = ""
        Public SupplierName As String = ""
        Public RecordedBy As String = ""

        ' One line a person can read: "Defective 2 - dented lids - Return to Supplier".
        Public ReadOnly Property Summary As String
            Get
                Dim s As String = IssueType & " " & Qty.ToString("N0")
                If Details <> "" Then s &= " " & ChrW(8212) & " " & Details
                s &= "   " & ChrW(8226) & "   " & Action
                If Status <> "" Then s &= "   " & ChrW(8226) & "   " & Status &
                                          If(ResolutionNote = "", "", " (" & ResolutionNote & ")")
                Return s
            End Get
        End Property
    End Class

    ''' <summary>
    ''' Units that do NOT go into stock for this problem: defective units sent
    ''' back and units that never arrived. Accepted-as-is units are stocked.
    ''' </summary>
    Public Function UnitsNotStocked(issueType As String, action As String, qty As Integer) As Integer
        If String.Equals(issueType, TYPE_MISSING, StringComparison.OrdinalIgnoreCase) Then Return qty
        If String.Equals(action, ACTION_RETURN, StringComparison.OrdinalIgnoreCase) Then Return qty
        Return 0
    End Function

    ''' <summary>True when goods_receipt_issues exists (migration 22 applied).</summary>
    Public Function HasTable() As Boolean
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Return HasTable(conn)
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("DeliveryIssues.HasTable", swallowed)
            Return False
        End Try
    End Function

    Public Function HasTable(conn As MySqlConnection, Optional tx As MySqlTransaction = Nothing) As Boolean
        Try
            Using cmd As New MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.tables " &
                "WHERE table_schema = DATABASE() AND table_name = 'goods_receipt_issues'", conn, tx)
                Return Convert.ToInt32(cmd.ExecuteScalar()) > 0
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("DeliveryIssues.HasTable", swallowed)
            Return False
        End Try
    End Function

    ''' <summary>Writes one problem line inside the caller's receipt transaction.</summary>
    Public Sub Save(conn As MySqlConnection, tx As MySqlTransaction,
                    receiptId As Integer, poId As Integer, poItemId As Integer,
                    productId As Integer, issueType As String, qty As Integer,
                    details As String, action As String)
        Using cmd As New MySqlCommand(
            "INSERT INTO goods_receipt_issues " &
            "(receipt_id, po_id, po_item_id, product_id, issue_type, qty, details, " &
            " action_taken, recorded_by, recorded_at" & If(HasStatus(conn, tx), ", status", "") & ") " &
            "VALUES (@rid, @po, @poi, @pid, @type, @qty, @det, @act, @by, NOW()" &
            If(HasStatus(conn, tx), ", @st", "") & ")", conn, tx)
            ' Accepted as-is: stocked, nothing for Procurement to settle.
            cmd.Parameters.AddWithValue("@st", If(action = ACTION_ACCEPT, STATUS_CLOSED, STATUS_OPEN))
            cmd.Parameters.AddWithValue("@rid", If(receiptId > 0, CObj(receiptId), CObj(DBNull.Value)))
            cmd.Parameters.AddWithValue("@po", poId)
            cmd.Parameters.AddWithValue("@poi", If(poItemId > 0, CObj(poItemId), CObj(DBNull.Value)))
            cmd.Parameters.AddWithValue("@pid", productId)
            cmd.Parameters.AddWithValue("@type", issueType)
            cmd.Parameters.AddWithValue("@qty", qty)
            cmd.Parameters.AddWithValue("@det", If(String.IsNullOrWhiteSpace(details), CObj(DBNull.Value), CObj(details.Trim())))
            cmd.Parameters.AddWithValue("@act", action)
            cmd.Parameters.AddWithValue("@by", If(Session.CurrentUserId = 0, CObj(DBNull.Value), CObj(Session.CurrentUserId)))
            cmd.ExecuteNonQuery()
        End Using
    End Sub

    ''' <summary>Every problem recorded against a PO, oldest first. Empty when none or un-migrated.</summary>
    Public Function ForPo(poId As Integer) As List(Of Issue)
        Dim result As New List(Of Issue)
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                If Not HasTable(conn) Then Return result
                Using cmd As New MySqlCommand(SelectSql(conn) & "WHERE gi.po_id = @po ORDER BY gi.recorded_at, gi.issue_id", conn)
                    cmd.Parameters.AddWithValue("@po", poId)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            result.Add(ReadIssue(rdr))
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("DeliveryIssues.ForPo (PO " & poId & ")", ex)
            result.Clear()
        End Try
        Return result
    End Function

    Private _hasStatus As Boolean = False

    ''' <summary>True when migration 28c added goods_receipt_issues.status.</summary>
    Public Function HasStatus(conn As MySqlConnection, Optional tx As MySqlTransaction = Nothing) As Boolean
        If _hasStatus Then Return True
        _hasStatus = SupplierPayments.ColumnExists(conn, "goods_receipt_issues", "status", tx)
        Return _hasStatus
    End Function

    ' One SELECT for every reader (alias gi). Status columns only after 28c.
    Private Function SelectSql(conn As MySqlConnection) As String
        Dim st As Boolean = HasStatus(conn)
        Return "SELECT gi.issue_id, gi.po_id, gi.product_id, p.name AS pname, gi.issue_type, " &
               "gi.qty, COALESCE(gi.details,'') AS details, gi.action_taken, gi.recorded_at, " &
               If(st, "gi.status, COALESCE(gi.resolution_note,'') AS resolution_note, ",
                      "'' AS status, '' AS resolution_note, ") &
               "COALESCE(po.po_no,'') AS po_no, COALESCE(s.name,'') AS sname, COALESCE(u.full_name,'') AS recby " &
               "FROM goods_receipt_issues gi JOIN products p ON p.product_id = gi.product_id " &
               "LEFT JOIN purchase_orders po ON po.po_id = gi.po_id " &
               "LEFT JOIN suppliers s ON s.supplier_id = po.supplier_id " &
               "LEFT JOIN users u ON u.user_id = gi.recorded_by "
    End Function

    Private Function ReadIssue(rdr As MySqlDataReader) As Issue
        Return New Issue With {
            .IssueId = Convert.ToInt32(rdr("issue_id")),
            .PoId = Convert.ToInt32(rdr("po_id")),
            .ProductId = Convert.ToInt32(rdr("product_id")),
            .ProductName = rdr("pname").ToString(),
            .IssueType = rdr("issue_type").ToString(),
            .Qty = Convert.ToInt32(rdr("qty")),
            .Details = rdr("details").ToString(),
            .Action = rdr("action_taken").ToString(),
            .RecordedAt = Convert.ToDateTime(rdr("recorded_at")),
            .Status = rdr("status").ToString(),
            .ResolutionNote = rdr("resolution_note").ToString(),
            .PoNo = rdr("po_no").ToString(),
            .SupplierName = rdr("sname").ToString(),
            .RecordedBy = rdr("recby").ToString()
        }
    End Function

    ''' <summary>
    ''' Issues for Procurement > Delivery Issues, newest first.
    ''' unresolvedOnly: Open and Returned to Supplier.
    ''' </summary>
    Public Function List(unresolvedOnly As Boolean) As List(Of Issue)
        Dim result As New List(Of Issue)
        Using conn = Db.GetConnection()
            conn.Open()
            If Not HasTable(conn) Then Return result
            Dim where As String = ""
            If unresolvedOnly AndAlso HasStatus(conn) Then
                where = "WHERE gi.status IN ('" & STATUS_OPEN & "','" & STATUS_RETURNED & "') "
            End If
            Using cmd As New MySqlCommand(SelectSql(conn) & where &
                                          "ORDER BY gi.recorded_at DESC, gi.issue_id DESC LIMIT 500", conn)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        result.Add(ReadIssue(rdr))
                    End While
                End Using
            End Using
        End Using
        Return result
    End Function

    ''' <summary>Issues still waiting for Procurement (badge on the menu). 0 when unknown.</summary>
    Public Function OpenCount() As Integer
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                If Not HasTable(conn) OrElse Not HasStatus(conn) Then Return 0
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM goods_receipt_issues WHERE status IN ('" & STATUS_OPEN & "','" & STATUS_RETURNED & "')", conn)
                    Return Convert.ToInt32(cmd.ExecuteScalar())
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("DeliveryIssues.OpenCount", swallowed)
            Return 0
        End Try
    End Function

    ''' <summary>
    ''' SQL: units of a PO line (alias pi) the supplier credited instead of
    ''' delivering. They are no longer owed. "0" before migration 28c.
    ''' </summary>
    Public Function CreditedSql(conn As MySqlConnection, Optional poItemAlias As String = "pi",
                                Optional tx As MySqlTransaction = Nothing) As String
        If Not HasTable(conn, tx) OrElse Not HasStatus(conn, tx) Then Return "0"
        Return "COALESCE((SELECT SUM(cgi.qty) FROM goods_receipt_issues cgi " &
               "WHERE cgi.po_item_id = " & poItemAlias & ".po_item_id AND cgi.status = '" & STATUS_CREDITED & "'), 0)"
    End Function

    ' =========================================================================
    '  RESOLVE - Procurement records what was done with the supplier.
    '  Returns "" or why not. A note is required.
    '
    '  Credited: the units are no longer owed. If that leaves nothing owed on
    '  the PO (every line received or credited), the PO closes as Received.
    ' =========================================================================
    Public Function Resolve(issueId As Integer, newStatus As String, note As String) As String
        If Not Permissions.Can(Permissions.ManagePo) Then Return Permissions.DeniedMessage("settle delivery issues")
        If String.IsNullOrWhiteSpace(note) Then Return "Write a note: what was agreed with the supplier."
        If newStatus <> STATUS_RETURNED AndAlso newStatus <> STATUS_REPLACED AndAlso
           newStatus <> STATUS_CREDITED AndAlso newStatus <> STATUS_CLOSED Then Return "Choose what happened."
        note = Left(note.Trim(), 255)
        Dim poId As Integer = 0
        Dim poClosed As Boolean = False
        Dim label As String = ""
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                If Not HasStatus(conn) Then
                    Return "Settling delivery issues needs the latest database update (migrations.sql, section 28). Ask the admin to run it."
                End If
                Using tx = conn.BeginTransaction()
                    Dim cur As String = "", itype As String = "", act As String = ""
                    Dim qty As Integer = 0
                    Using cmd As New MySqlCommand(
                        "SELECT gi.status, gi.issue_type, gi.action_taken, gi.qty, gi.po_id, p.name " &
                        "FROM goods_receipt_issues gi JOIN products p ON p.product_id = gi.product_id " &
                        "WHERE gi.issue_id = @id FOR UPDATE", conn, tx)
                        cmd.Parameters.AddWithValue("@id", issueId)
                        Using rdr = cmd.ExecuteReader()
                            If rdr.Read() Then
                                cur = rdr("status").ToString()
                                itype = rdr("issue_type").ToString()
                                act = rdr("action_taken").ToString()
                                qty = Convert.ToInt32(rdr("qty"))
                                poId = Convert.ToInt32(rdr("po_id"))
                                label = rdr("name").ToString() & ": " & itype & " " & qty
                            End If
                        End Using
                    End Using
                    If cur = "" Then Return "This issue no longer exists."
                    If Not IsUnresolved(cur) Then Return "This issue was already settled (" & cur & ")."
                    If newStatus = STATUS_CREDITED AndAlso UnitsNotStocked(itype, act, qty) = 0 Then
                        Return "Only units that were sent back or never arrived can be credited."
                    End If
                    If newStatus = STATUS_RETURNED AndAlso itype <> TYPE_DEFECTIVE Then
                        Return "Only defective units can be returned to the supplier."
                    End If

                    Using cmd As New MySqlCommand(
                        "UPDATE goods_receipt_issues SET status = @st, resolved_by = @uid, resolved_at = NOW(), " &
                        "resolution_note = @n WHERE issue_id = @id", conn, tx)
                        cmd.Parameters.AddWithValue("@st", newStatus)
                        cmd.Parameters.AddWithValue("@uid", If(Session.CurrentUserId = 0, CObj(DBNull.Value), CObj(Session.CurrentUserId)))
                        cmd.Parameters.AddWithValue("@n", note)
                        cmd.Parameters.AddWithValue("@id", issueId)
                        cmd.ExecuteNonQuery()
                    End Using

                    If newStatus = STATUS_CREDITED Then
                        poClosed = CloseIfNothingOwed(conn, tx, poId)
                        ' The credit lowers what can be billed; payments made
                        ' may now cover it all, so the PO becomes Paid.
                        If SupplierPayments.SettleIfCovered(conn, tx, poId) Then poClosed = True
                    End If
                    tx.Commit()
                End Using
            End Using
        Catch ex As Exception
            Return "Could not save: " & ErrorLog.ForUser(ex)
        End Try
        ActivityLog.Record("DELIVERY_ISSUE_" & newStatus.ToUpperInvariant().Replace(" ", "_"),
                           "purchase_order", poId,
                           Left(label & " -> " & newStatus & ": " & note & If(poClosed, " (PO now fully settled)", ""), 255))
        Return ""
    End Function

    ' Every line received or credited, and something was received: the PO is
    ' done. A PO that received nothing at all is left for Procurement to cancel.
    Public Function CloseIfNothingOwed(conn As MySqlConnection, tx As MySqlTransaction, poId As Integer) As Boolean
        Dim owed As Integer, received As Integer
        Using cmd As New MySqlCommand(
            "SELECT COALESCE(SUM(GREATEST(0, pi.qty - COALESCE(rcv.q, 0) - " & CreditedSql(conn, "pi", tx) & ")), 0) AS owed, " &
            "COALESCE(SUM(COALESCE(rcv.q, 0)), 0) AS received " &
            "FROM po_items pi LEFT JOIN (SELECT product_id, SUM(qty_change) AS q FROM stock_movements " &
            "  WHERE reference_type = 'receive' AND reference_id = @po GROUP BY product_id) rcv " &
            "  ON rcv.product_id = pi.product_id " &
            "WHERE pi.po_id = @po", conn, tx)
            cmd.Parameters.AddWithValue("@po", poId)
            Using rdr = cmd.ExecuteReader()
                rdr.Read()
                owed = Convert.ToInt32(rdr("owed"))
                received = Convert.ToInt32(rdr("received"))
            End Using
        End Using
        If owed > 0 OrElse received = 0 Then Return False
        Using cmd As New MySqlCommand(
            "UPDATE purchase_orders SET status = 'Received', received_at = COALESCE(received_at, NOW()) " &
            "WHERE po_id = @po AND status IN ('Ordered','Partially Received')", conn, tx)
            cmd.Parameters.AddWithValue("@po", poId)
            Return cmd.ExecuteNonQuery() > 0
        End Using
    End Function

    ' =========================================================================
    '  NOTIFY - Inventory recorded problems on a delivery: email every active
    '  Procurement user with an address (same Mailer as other notices). The
    '  open count also shows as a badge on Procurement > Delivery Issues.
    ' =========================================================================
    Public Sub NotifyProcurement(poNo As String, supplierName As String, problems As IEnumerable(Of String))
        Try
            If Not Mailer.IsConfigured() OrElse Not AccountRequests.HasEmailColumn() Then Return
            Dim recipients As New List(Of (email As String, name As String))
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT u.email, u.full_name FROM users u JOIN roles r ON r.role_id = u.role_id " &
                    "WHERE r.role_name = 'Procurement' AND u.is_active = 1 AND COALESCE(u.email,'') <> ''", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            recipients.Add((rdr("email").ToString(), rdr("full_name").ToString()))
                        End While
                    End Using
                End Using
            End Using
            Dim body As String = "Inventory recorded a problem with the delivery for " & poNo &
                                 If(supplierName = "", "", " (" & supplierName & ")") & ":" & vbCrLf & vbCrLf &
                                 "  - " & String.Join(vbCrLf & "  - ", problems) & vbCrLf & vbCrLf &
                                 "Please settle it with the supplier in Procurement > Delivery Issues." & vbCrLf & vbCrLf &
                                 "- " & StoreSettings.StoreName
            For Each r In recipients
                Mailer.SendInBackground(r.email, "Delivery problem on " & poNo,
                                        "Hello " & r.name & "," & vbCrLf & vbCrLf & body, "purchase_order", 0)
            Next
        Catch swallowed As Exception
            ErrorLog.Write("DeliveryIssues.NotifyProcurement", swallowed)
        End Try
    End Sub

    ''' <summary>How many problem lines each PO has, for badges on a list.</summary>
    Public Function CountsByPo() As Dictionary(Of Integer, Integer)
        Dim result As New Dictionary(Of Integer, Integer)
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                If Not HasTable(conn) Then Return result
                Using cmd As New MySqlCommand(
                    "SELECT po_id, COUNT(*) AS n FROM goods_receipt_issues GROUP BY po_id", conn)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            result(Convert.ToInt32(rdr("po_id"))) = Convert.ToInt32(rdr("n"))
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("DeliveryIssues.CountsByPo error", ex)
        End Try
        Return result
    End Function

End Module
