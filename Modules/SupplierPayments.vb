Imports System.Drawing
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  SupplierPayments
'
'  One set of rules for paying suppliers, shared by Procurement > Payment
'  Records, Accountant > Payables and the PO details window.
'
'  A purchase order can be paid in parts. Its payment status is never stored;
'  it is worked out from what has been recorded against it:
'
'    Unpaid    nothing recorded yet
'    Partial   something paid, a balance is still owed
'    Paid      purchase_orders.paid_at is set -- the payments reached the PO
'              total, or the last one was marked final (the supplier accepted
'              less, with the reason written in remarks)
'
'  WHAT IS BILLABLE: the PO total less the value of units the supplier
'  CREDITED (Delivery Issues > Credited: never delivered and no longer owed).
'  Before Dec 2026 the balance stayed at the full ordered total, so a PO
'  closed by a credit showed "Partial" for ever and the form let Procurement
'  pay for goods that never came.
'
'  Payment numbers are written from the row id, like request numbers
'  ("PAY-0007"), so they can never clash or skip.
'
'  Migration 23 adds supplier_payments.invoice_no / invoice_date. Without it
'  the invoice number is kept in reference_no, as before.
' =============================================================================
Public Module SupplierPayments

    Public Const STATUS_UNPAID As String = "Unpaid"
    Public Const STATUS_PARTIAL As String = "Partial"
    Public Const STATUS_PAID As String = "Paid"

    ''' <summary>"PAY-0007" — the one way a payment number is written.</summary>
    Public Function PaymentNo(paymentId As Integer) As String
        Return "PAY-" & paymentId.ToString("0000")
    End Function

    Public Function StatusOf(isPaid As Boolean, amountPaid As Decimal) As String
        If isPaid Then Return STATUS_PAID
        Return If(amountPaid > 0D, STATUS_PARTIAL, STATUS_UNPAID)
    End Function

    ''' <summary>Badge colours for a payment status, matching the Paid / Unpaid pills in Payables.</summary>
    Public Function StatusColors(status As String) As (fore As Color, back As Color)
        Select Case status
            Case STATUS_PAID : Return (Theme.Deep, Theme.Brand100)
            Case STATUS_PARTIAL : Return (Theme.WarningText, Theme.WarningBg)
            Case Else : Return (Theme.Danger, Theme.DangerBg)
        End Select
    End Function

    Public Function ColumnExists(conn As MySqlConnection, table As String, column As String,
                                 Optional tx As MySqlTransaction = Nothing) As Boolean
        Try
            Using cmd As New MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() " &
                "AND table_name = @t AND column_name = @c", conn, tx)
                cmd.Parameters.AddWithValue("@t", table)
                cmd.Parameters.AddWithValue("@c", column)
                Return Convert.ToInt32(cmd.ExecuteScalar()) > 0
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("SupplierPayments.ColumnExists", swallowed)
            Return False
        End Try
    End Function

    Public Function HasInvoiceColumns(conn As MySqlConnection, Optional tx As MySqlTransaction = Nothing) As Boolean
        Return ColumnExists(conn, "supplier_payments", "invoice_no", tx)
    End Function

    ' ── A purchase order as the payment form sees it ─────────────────────────
    Public Class PayablePo
        Public PoId As Integer
        Public PoNo As String = ""
        Public Supplier As String = ""
        Public Total As Decimal               ' billable: ordered total less credited
        Public Credited As Decimal            ' value of units the supplier credited
        Public Paid As Decimal
        Public IsPaid As Boolean
        Public Delivery As String = ""

        Public ReadOnly Property Balance As Decimal
            Get
                Return Math.Max(0D, Total - Paid)
            End Get
        End Property

        Public ReadOnly Property Status As String
            Get
                Return StatusOf(IsPaid, Paid)
            End Get
        End Property
    End Class

    ''' <summary>
    ''' SQL (one value): the value of units the supplier credited on a PO
    ''' (credited qty x PO unit cost), or "0" before the delivery-issue tables
    ''' exist. poAlias is the purchase_orders alias.
    ''' </summary>
    Public Function CreditedValueSql(conn As MySqlConnection, poAlias As String,
                                     Optional tx As MySqlTransaction = Nothing) As String
        If Not DeliveryIssues.HasTable(conn, tx) OrElse Not DeliveryIssues.HasStatus(conn, tx) Then Return "0"
        Return "(SELECT COALESCE(SUM(cgi.qty * cpi.unit_cost), 0) FROM goods_receipt_issues cgi " &
               "JOIN po_items cpi ON cpi.po_item_id = cgi.po_item_id " &
               "WHERE cpi.po_id = " & poAlias & ".po_id AND cgi.status = '" & DeliveryIssues.STATUS_CREDITED & "')"
    End Function

    ''' <summary>What the store can be billed for one PO: total less credited (read inside tx).</summary>
    Public Function BillableTotal(conn As MySqlConnection, tx As MySqlTransaction, poId As Integer) As Decimal
        Using cmd As New MySqlCommand(
            "SELECT po.total_cost - " & CreditedValueSql(conn, "po", tx) & " FROM purchase_orders po WHERE po.po_id = @po", conn, tx)
            cmd.Parameters.AddWithValue("@po", poId)
            Dim v = cmd.ExecuteScalar()
            Return If(v Is Nothing OrElse IsDBNull(v), 0D, Math.Max(0D, Convert.ToDecimal(v)))
        End Using
    End Function

    ''' <summary>
    ''' A credit can leave a PO fully paid: what was paid already covers what is
    ''' still billable. Stamp it Paid (paid_at) then, so it stops showing a
    ''' balance. Returns True when the PO became Paid.
    ''' </summary>
    Public Function SettleIfCovered(conn As MySqlConnection, tx As MySqlTransaction, poId As Integer) As Boolean
        If Not ColumnExists(conn, "purchase_orders", "paid_at", tx) OrElse
           Not ColumnExists(conn, "supplier_payments", "amount_paid", tx) Then Return False
        Dim billable As Decimal = BillableTotal(conn, tx, poId)
        Dim paid As Decimal
        Using cmd As New MySqlCommand(
            "SELECT COALESCE(SUM(amount_paid), 0) FROM supplier_payments WHERE po_id = @po", conn, tx)
            cmd.Parameters.AddWithValue("@po", poId)
            paid = Convert.ToDecimal(cmd.ExecuteScalar())
        End Using
        If paid <= 0D OrElse paid < billable Then Return False
        Using cmd As New MySqlCommand(
            "UPDATE purchase_orders SET paid_at = NOW() WHERE po_id = @po AND paid_at IS NULL", conn, tx)
            cmd.Parameters.AddWithValue("@po", poId)
            Return cmd.ExecuteNonQuery() > 0
        End Using
    End Function

    ''' <summary>
    ''' Orders already paid for everything still billable (typically: paid for
    ''' what arrived, the rest credited) but never stamped Paid, because the
    ''' old balance used the full ordered total. Stamps them Paid, once each,
    ''' with an audit row. Called when Payables / Payment Records load.
    ''' </summary>
    Public Sub SettleCoveredOrders(conn As MySqlConnection)
        Try
            If Not ColumnExists(conn, "purchase_orders", "paid_at") OrElse
               Not ColumnExists(conn, "supplier_payments", "amount_paid") Then Return
            Dim credited As String = CreditedValueSql(conn, "po")
            If credited = "0" Then Return          ' no credits possible: nothing to heal
            Dim ids As New List(Of (id As Integer, no As String))
            Using cmd As New MySqlCommand(
                "SELECT po.po_id, po.po_no FROM purchase_orders po " &
                "JOIN (SELECT po_id, SUM(amount_paid) AS paid FROM supplier_payments GROUP BY po_id) p ON p.po_id = po.po_id " &
                "WHERE po.paid_at IS NULL AND po.status IN ('Ordered','Partially Received','Received') " &
                "AND p.paid > 0 AND " & credited & " > 0 AND p.paid >= po.total_cost - " & credited, conn)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        ids.Add((Convert.ToInt32(rdr("po_id")), rdr("po_no").ToString()))
                    End While
                End Using
            End Using
            For Each po In ids
                Using tx = conn.BeginTransaction()
                    Dim done As Boolean = SettleIfCovered(conn, tx, po.id)
                    tx.Commit()
                    If done Then ActivityLog.Record("PO_PAID", "purchase_order", po.id,
                        po.no & " - fully paid: payments cover the total after the supplier's credit")
                End Using
            Next
        Catch ex As Exception
            ErrorLog.Write("SupplierPayments.SettleCoveredOrders", ex)
        End Try
    End Sub

    Private Function PoSelect(conn As MySqlConnection) As String
        Return "SELECT po.po_id, po.po_no, s.name AS sname, po.total_cost, po.status, " &
               CreditedValueSql(conn, "po") & " AS credited, " &
               "(po.paid_at IS NOT NULL) AS is_paid, " &
               "COALESCE((SELECT SUM(sp.amount_paid) FROM supplier_payments sp WHERE sp.po_id = po.po_id), 0) AS paid " &
               "FROM purchase_orders po JOIN suppliers s ON s.supplier_id = po.supplier_id "
    End Function

    Private Function ReadPo(rdr As MySqlDataReader) As PayablePo
        Dim credited As Decimal = Convert.ToDecimal(rdr("credited"))
        Return New PayablePo With {
            .PoId = Convert.ToInt32(rdr("po_id")),
            .PoNo = rdr("po_no").ToString(),
            .Supplier = rdr("sname").ToString(),
            .Credited = credited,
            .Total = Math.Max(0D, Convert.ToDecimal(rdr("total_cost")) - credited),
            .Paid = Convert.ToDecimal(rdr("paid")),
            .IsPaid = Convert.ToInt32(rdr("is_paid")) = 1,
            .Delivery = rdr("status").ToString()
        }
    End Function

    ''' <summary>Orders that can still take a payment: placed, not cancelled, not yet fully paid.</summary>
    Public Function LoadOpenPos() As List(Of PayablePo)
        Dim result As New List(Of PayablePo)
        Using conn = Db.GetConnection()
            conn.Open()
            Using cmd As New MySqlCommand(
                PoSelect(conn) &
                "WHERE po.status IN ('Ordered','Partially Received','Received') AND po.paid_at IS NULL " &
                "ORDER BY po.order_date, po.po_id", conn)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        result.Add(ReadPo(rdr))
                    End While
                End Using
            End Using
        End Using
        Return result
    End Function

    Public Function LoadPo(poId As Integer) As PayablePo
        Using conn = Db.GetConnection()
            conn.Open()
            Using cmd As New MySqlCommand(PoSelect(conn) & "WHERE po.po_id = @id", conn)
                cmd.Parameters.AddWithValue("@id", poId)
                Using rdr = cmd.ExecuteReader()
                    If rdr.Read() Then Return ReadPo(rdr)
                End Using
            End Using
        End Using
        Return Nothing
    End Function

End Module
