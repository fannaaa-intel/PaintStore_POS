Imports MySql.Data.MySqlClient

' =============================================================================
'  PurchaseCost - what purchases cost, counted only when goods ARRIVE.
'
'  THE RULE (owner's decision, Dec 2026)
'    A purchase becomes an expense when Inventory receives the goods
'    (Inventory > Receive Goods), not when the PO is raised or ordered:
'
'        value = accepted units received x the PO line's unit cost
'        date  = when they were received (the receive stock movement)
'
'    Accepted = Good + Defective "Accept as-is". Those are exactly the units
'    Receive Goods books in as receive movements; Missing and Defective
'    "Return to Supplier" units are never booked in, so they are never
'    expensed. A Draft or Ordered PO has no receipts, so it costs nothing yet.
'    Partial deliveries count as they arrive.
'
'    unit_cost on a PO line is VAT-inclusive (the supplier's invoice price),
'    so every value here is gross. Split(...) gives the net cost and the
'    Input VAT exactly the way the Ledger always posted them.
'
'  Every Accountant / Admin figure about purchase cost reads from here:
'  Dashboard (Expenses, Net Profit), Income & Expenses, Income Statement,
'  Ledger + Trial Balance, Reports, Admin Financial Reports, Payables.
'
'  OPEN PURCHASE ORDERS (committed, not yet received) is a separate figure:
'  what Ordered / Partially Received POs will still cost when the rest
'  arrives. It is never an expense and never in Net Profit.
' =============================================================================
Public Module PurchaseCost

    ' One row per receive movement (aliases rc.*): po_id, product_id, qty,
    ' received_at, value (gross). The PO line's unit cost is the weighted
    ' average of that product's lines on the PO (normally exactly one line).
    Public Const ReceiptRowsSql As String =
        "(SELECT sm.movement_id, sm.reference_id AS po_id, sm.product_id, sm.qty_change AS qty, " &
        "        sm.created_at AS received_at, ROUND(sm.qty_change * uc.unit_cost, 2) AS value " &
        " FROM stock_movements sm " &
        " JOIN purchase_orders rpo ON rpo.po_id = sm.reference_id " &
        " JOIN (SELECT po_id, product_id, SUM(unit_cost * qty) / NULLIF(SUM(qty), 0) AS unit_cost " &
        "       FROM po_items GROUP BY po_id, product_id) uc " &
        "   ON uc.po_id = sm.reference_id AND uc.product_id = sm.product_id " &
        " WHERE sm.reference_type = 'receive' AND sm.movement_type = 'Purchase' AND sm.qty_change > 0 " &
        "   AND rpo.status IN ('Partially Received','Received'))"

    ''' <summary>
    ''' ReceiptRowsSql, or with booksOnly the same rows less the deliveries the
    ''' accountant deleted from the ledger (LedgerExclusions). booksOnly is for
    ''' the Accountant's books only; operational screens pass False.
    ''' </summary>
    Public Function ReceiptRowsFor(conn As MySqlConnection, booksOnly As Boolean) As String
        If Not booksOnly Then Return ReceiptRowsSql
        Dim keep As String = LedgerExclusions.ReceiptNotExcluded(conn, "bx")
        If keep = "" Then Return ReceiptRowsSql
        Return "(SELECT bx.* FROM " & ReceiptRowsSql & " bx WHERE " & keep & ")"
    End Function

    ''' <summary>Received purchase cost (gross, VAT-inclusive) for calendar days fromDay..toDay.</summary>
    Public Function ReceivedCost(conn As MySqlConnection, fromDay As Date, toDay As Date,
                                 Optional booksOnly As Boolean = False) As Decimal
        Using cmd As New MySqlCommand(
            "SELECT COALESCE(SUM(rc.value), 0) FROM " & ReceiptRowsFor(conn, booksOnly) & " rc " &
            "WHERE rc.received_at >= @from AND rc.received_at < @to", conn)
            cmd.Parameters.AddWithValue("@from", fromDay.Date)
            cmd.Parameters.AddWithValue("@to", toDay.Date.AddDays(1))
            Return Convert.ToDecimal(cmd.ExecuteScalar())
        End Using
    End Function

    ''' <summary>Gross -> (net cost, Input VAT), the Ledger's split at the store's VAT rate.</summary>
    Public Function Split(gross As Decimal) As (Net As Decimal, Vat As Decimal)
        Dim vat As Decimal = StoreSettings.ExtractInclusiveVat(gross)
        Return (gross - vat, vat)
    End Function

    ''' <summary>One delivery: everything booked in on one PO by one Receive Goods save.</summary>
    Public Class Receipt
        Public PoId As Integer
        Public PoNo As String = ""
        Public SupplierName As String = ""
        Public PoStatus As String = ""
        Public ReceivedAt As DateTime
        Public Units As Integer
        Public Value As Decimal                  ' gross
        Public FirstMovementId As Integer        ' identifies the delivery (LedgerExclusions)
    End Class

    ''' <summary>
    ''' Deliveries in the period, oldest first. One Receive Goods save writes
    ''' all its movements with the same timestamp, so grouping by PO and time
    ''' gives one row per delivery (partial deliveries are separate rows).
    ''' </summary>
    Public Function Receipts(conn As MySqlConnection, fromDay As Date, toDay As Date,
                             Optional booksOnly As Boolean = False) As List(Of Receipt)
        Dim result As New List(Of Receipt)
        Using cmd As New MySqlCommand(
            "SELECT rc.po_id, po.po_no, COALESCE(s.name, '') AS sname, po.status, rc.received_at, " &
            "SUM(rc.qty) AS units, SUM(rc.value) AS value, MIN(rc.movement_id) AS first_mv " &
            "FROM " & ReceiptRowsFor(conn, booksOnly) & " rc " &
            "JOIN purchase_orders po ON po.po_id = rc.po_id " &
            "LEFT JOIN suppliers s ON s.supplier_id = po.supplier_id " &
            "WHERE rc.received_at >= @from AND rc.received_at < @to " &
            "GROUP BY rc.po_id, po.po_no, s.name, po.status, rc.received_at " &
            "ORDER BY rc.received_at, rc.po_id", conn)
            cmd.Parameters.AddWithValue("@from", fromDay.Date)
            cmd.Parameters.AddWithValue("@to", toDay.Date.AddDays(1))
            Using rdr = cmd.ExecuteReader()
                While rdr.Read()
                    result.Add(New Receipt With {
                        .PoId = Convert.ToInt32(rdr("po_id")),
                        .PoNo = rdr("po_no").ToString(),
                        .SupplierName = rdr("sname").ToString(),
                        .PoStatus = rdr("status").ToString(),
                        .ReceivedAt = Convert.ToDateTime(rdr("received_at")),
                        .Units = Convert.ToInt32(rdr("units")),
                        .Value = Convert.ToDecimal(rdr("value")),
                        .FirstMovementId = Convert.ToInt32(rdr("first_mv"))
                    })
                End While
            End Using
        End Using
        Return result
    End Function

    ''' <summary>
    ''' SQL (one value): everything received so far on a PO (alias), gross -
    ''' what the store owes the supplier for goods it actually has.
    ''' </summary>
    Public Function ReceivedValueSql(poAlias As String) As String
        Return "(SELECT COALESCE(SUM(rv.value), 0) FROM " & ReceiptRowsSql & " rv WHERE rv.po_id = " & poAlias & ".po_id)"
    End Function

    ''' <summary>
    ''' Accounts Payable and Advances to Suppliers as of the end of asOfDay.
    '''   Payable  = goods received but not yet paid for: received value less
    '''              payments, per PO, never below zero; nothing once the PO is
    '''              settled (paid_at - it may have been settled for less).
    '''   Advance  = paid before the goods came: payments above the received
    '''              value. Paying before delivery is allowed; it is an asset
    '''              (money the supplier holds), not an expense.
    ''' Payments come from supplier_payments (paid_on); on a database without
    ''' it, a PO with paid_at counts as paid in full on that date.
    ''' </summary>
    Public Function PayablesAsOf(conn As MySqlConnection, asOfDay As Date,
                                 Optional booksOnly As Boolean = False) As (Payable As Decimal, Advance As Decimal)
        Dim hasPayments As Boolean = SupplierPayments.ColumnExists(conn, "supplier_payments", "amount_paid")
        Dim hasPaidAt As Boolean = SupplierPayments.ColumnExists(conn, "purchase_orders", "paid_at")
        Dim payable As Decimal = 0D, advance As Decimal = 0D
        Using cmd As New MySqlCommand(
            "SELECT po.po_id, " &
            "(SELECT COALESCE(SUM(rv.value), 0) FROM " & ReceiptRowsFor(conn, booksOnly) & " rv " &
            "  WHERE rv.po_id = po.po_id AND rv.received_at < @end) AS received, " &
            If(hasPayments,
               "(SELECT COALESCE(SUM(sp.amount_paid), 0) FROM supplier_payments sp WHERE sp.po_id = po.po_id AND sp.paid_on < @end)",
               If(hasPaidAt, "IF(po.paid_at IS NOT NULL AND po.paid_at < @end, po.total_cost, 0)", "0")) & " AS paid, " &
            If(hasPaidAt, "(po.paid_at IS NOT NULL AND po.paid_at < @end)", "0") & " AS settled " &
            "FROM purchase_orders po WHERE po.status <> 'Draft' AND po.order_date < @end", conn)
            cmd.Parameters.AddWithValue("@end", asOfDay.Date.AddDays(1))
            Using rdr = cmd.ExecuteReader()
                While rdr.Read()
                    Dim received As Decimal = Convert.ToDecimal(rdr("received"))
                    Dim paid As Decimal = Convert.ToDecimal(rdr("paid"))
                    Dim settled As Boolean = Convert.ToInt32(rdr("settled")) <> 0
                    If Not settled Then payable += Math.Max(0D, received - paid)
                    advance += Math.Max(0D, paid - received)
                End While
            End Using
        End Using
        Return (payable, advance)
    End Function

    ''' <summary>
    ''' Open Purchase Orders (committed, not yet received): for every Ordered
    ''' or Partially Received PO, the units still owed (ordered less received
    ''' less supplier-credited) at their PO unit cost. Gross. NOT an expense.
    ''' A Draft is not committed yet; a Received or Cancelled PO owes nothing.
    ''' </summary>
    Public Function OpenCommitted(conn As MySqlConnection) As Decimal
        Using cmd As New MySqlCommand(
            "SELECT COALESCE(SUM(GREATEST(0, pi.qty - COALESCE(rcv.q, 0) - " & DeliveryIssues.CreditedSql(conn, "pi") & ") " &
            "                    * pi.unit_cost), 0) " &
            "FROM po_items pi JOIN purchase_orders po ON po.po_id = pi.po_id " &
            "LEFT JOIN (SELECT reference_id AS po_id, product_id, SUM(qty_change) AS q FROM stock_movements " &
            "           WHERE reference_type = 'receive' AND movement_type = 'Purchase' " &
            "           GROUP BY reference_id, product_id) rcv " &
            "  ON rcv.po_id = pi.po_id AND rcv.product_id = pi.product_id " &
            "WHERE po.status IN ('Ordered','Partially Received')", conn)
            Return Convert.ToDecimal(cmd.ExecuteScalar())
        End Using
    End Function

End Module
