Imports MySql.Data.MySqlClient

' =============================================================================
'  PrLines - the lines of a PR after the admin's decision (migrations.sql 28b).
'
'  The admin approves a PR line by line (RequestReviewModal):
'    Approved   approved_qty units may be ordered (1 .. qty_requested)
'    Removed    kept on record, struck through, with the admin's note
'  A PR with a Removed line, or a line approved for less than asked, is
'  "Partially approved".
'
'  Purchase orders: every PO line points at one Approved PR line
'  (po_items.pr_item_id) and may not order more than what is left of it:
'      approved_qty - qty on other purchase orders that are not Cancelled.
'
'  UN-MIGRATED DATABASE: Has() is False, every line counts as approved for
'  its full quantity, and purchase orders behave as before.
' =============================================================================
Public Module PrLines

    Private _has As Boolean = False

    ''' <summary>True when migration 28b added the line decision and the PO link.</summary>
    Public Function Has(conn As MySqlConnection, Optional tx As MySqlTransaction = Nothing) As Boolean
        If _has Then Return True
        _has = SupplierPayments.ColumnExists(conn, "purchase_request_items", "line_status", tx) AndAlso
               SupplierPayments.ColumnExists(conn, "po_items", "pr_item_id", tx)
        Return _has
    End Function

    ''' <summary>" AND pri.line_status = 'Approved' " (alias pri), or nothing before 28b.</summary>
    Public Function ApprovedOnly(conn As MySqlConnection, Optional itemAlias As String = "pri") As String
        Return If(Has(conn), " AND " & itemAlias & ".line_status = 'Approved' ", " ")
    End Function

    ' " AND pri.line_status <> 'Removed' " (alias pri), or nothing before 28b.
    Public Function NotRemoved(conn As MySqlConnection, Optional itemAlias As String = "pri") As String
        Return If(Has(conn), " AND " & itemAlias & ".line_status <> 'Removed' ", " ")
    End Function

    ''' <summary>" AND x.line_status = 'Removed' ", or a match-nothing before 28b.</summary>
    Public Function RemovedOnly(conn As MySqlConnection, Optional itemAlias As String = "pri") As String
        Return If(Has(conn), " AND " & itemAlias & ".line_status = 'Removed' ", " AND 1 = 0 ")
    End Function

    ''' <summary>SQL: units the admin approved on a line.</summary>
    Public Function ApprovedQtySql(conn As MySqlConnection, Optional itemAlias As String = "pri") As String
        Return If(Has(conn), "COALESCE(" & itemAlias & ".approved_qty, " & itemAlias & ".qty_requested)",
                  itemAlias & ".qty_requested")
    End Function

    ''' <summary>SQL: units a line stands for now - requested while undecided,
    ''' approved once approved, 0 once removed.</summary>
    Public Function EffectiveQtySql(conn As MySqlConnection, Optional itemAlias As String = "pri") As String
        If Not Has(conn) Then Return itemAlias & ".qty_requested"
        Return "(CASE " & itemAlias & ".line_status WHEN 'Removed' THEN 0 " &
               "WHEN 'Approved' THEN COALESCE(" & itemAlias & ".approved_qty, " & itemAlias & ".qty_requested) " &
               "ELSE " & itemAlias & ".qty_requested END)"
    End Function

    ''' <summary>SQL: units of a line already on purchase orders that are not cancelled.</summary>
    Public Function OrderedQtySql(conn As MySqlConnection, Optional itemAlias As String = "pri") As String
        If Not Has(conn) Then Return "0"
        Return "(SELECT COALESCE(SUM(opi.qty), 0) FROM po_items opi " &
               " JOIN purchase_orders opo ON opo.po_id = opi.po_id " &
               " WHERE opi.pr_item_id = " & itemAlias & ".pr_item_id AND opo.status <> 'Cancelled')"
    End Function

    ''' <summary>SQL: units of a line still to be ordered.</summary>
    Public Function RemainingQtySql(conn As MySqlConnection, Optional itemAlias As String = "pri") As String
        Return "(" & ApprovedQtySql(conn, itemAlias) & " - " & OrderedQtySql(conn, itemAlias) & ")"
    End Function

    ''' <summary>SQL (0/1): the request (alias) was approved only in part.</summary>
    Public Function PartialSql(conn As MySqlConnection, requestAlias As String) As String
        If Not Has(conn) Then Return "0"
        Return "EXISTS (SELECT 1 FROM purchase_request_items xi WHERE xi.request_id = " & requestAlias & ".request_id " &
               "AND (xi.line_status = 'Removed' OR (xi.line_status = 'Approved' AND xi.approved_qty < xi.qty_requested)))"
    End Function

    ''' <summary>Units of a PR line still to be ordered, read and locked inside a transaction.</summary>
    Public Class LineCheck
        Public Found As Boolean
        Public RequestId As Integer
        Public ProductId As Integer
        Public LineStatus As String = ""
        Public RequestStatus As String = ""
        Public RequestType As String = ""
        Public Approved As Integer
        Public OrderedElsewhere As Integer
        Public ReadOnly Property Remaining As Integer
            Get
                Return Approved - OrderedElsewhere
            End Get
        End Property
    End Class

    Public Function CheckLine(conn As MySqlConnection, tx As MySqlTransaction, prItemId As Integer) As LineCheck
        Dim r As New LineCheck()
        Using cmd As New MySqlCommand(
            "SELECT pri.request_id, pri.product_id, pri.line_status, COALESCE(pri.approved_qty, pri.qty_requested) AS appr, " &
            "pr.status, " & StockRequests.TypeSql(conn, "pr") & " AS rtype " &
            "FROM purchase_request_items pri JOIN purchase_requests pr ON pr.request_id = pri.request_id " &
            "WHERE pri.pr_item_id = @id FOR UPDATE", conn, tx)
            cmd.Parameters.AddWithValue("@id", prItemId)
            Using rdr = cmd.ExecuteReader()
                If rdr.Read() Then
                    r.Found = True
                    r.RequestId = Convert.ToInt32(rdr("request_id"))
                    r.ProductId = Convert.ToInt32(rdr("product_id"))
                    r.LineStatus = rdr("line_status").ToString()
                    r.Approved = Convert.ToInt32(rdr("appr"))
                    r.RequestStatus = rdr("status").ToString()
                    r.RequestType = rdr("rtype").ToString()
                End If
            End Using
        End Using
        If Not r.Found Then Return r
        Using cmd As New MySqlCommand(
            "SELECT COALESCE(SUM(pi.qty), 0) FROM po_items pi JOIN purchase_orders po ON po.po_id = pi.po_id " &
            "WHERE pi.pr_item_id = @id AND po.status <> 'Cancelled'", conn, tx)
            cmd.Parameters.AddWithValue("@id", prItemId)
            r.OrderedElsewhere = Convert.ToInt32(cmd.ExecuteScalar())
        End Using
        Return r
    End Function

    ''' <summary>
    ''' After PO lines were saved: a request becomes 'Converted' (Ordered) only
    ''' when every approved line is fully on purchase orders; until then it
    ''' stays where it was, so the rest can still be ordered.
    ''' </summary>
    Public Sub MarkConvertedIfFullyOrdered(conn As MySqlConnection, tx As MySqlTransaction, requestId As Integer)
        Using cmd As New MySqlCommand(
            "UPDATE purchase_requests SET status = 'Converted' " &
            "WHERE request_id = @rid AND status IN ('Approved','Quoted')" &
            StockRequests.PrOnly(conn, "purchase_requests", tx) &
            "AND NOT EXISTS (SELECT 1 FROM purchase_request_items pri WHERE pri.request_id = @rid " &
            "  AND pri.line_status = 'Approved' AND " & RemainingQtySql(conn) & " > 0)", conn, tx)
            cmd.Parameters.AddWithValue("@rid", requestId)
            cmd.ExecuteNonQuery()
        End Using
    End Sub

End Module
