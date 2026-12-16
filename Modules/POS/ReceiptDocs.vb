Imports MySql.Data.MySqlClient

' =============================================================================
'  ReceiptDocs - the ONE sales receipt layout and the ONE refund slip layout.
'
'  The receipt is built from what the database holds, right after the sale
'  (TransactionPanelBuilder): the "Promo: <occasion> <pct>%" line, and
'  Tendered/Change only when the payment method's TYPE is Cash (never by
'  matching "cash" in the name, which caught GCash).
'
'  Also holds the "net sales today" SQL the cashier's Home and Sales History
'  screens share, so their figures cannot drift apart.
' =============================================================================
Public Module ReceiptDocs

    ' ── Net sales ────────────────────────────────────────────────────────────
    ' A partially refunded sale counts at what was kept: total minus every
    ' refund recorded against it. Expects the sales table aliased as "s".
    Public Const NetSaleSql As String =
        "(s.total - COALESCE((SELECT SUM(r.total_refund) FROM returns r WHERE r.sale_id = s.sale_id), 0))"

    ' This cashier's sales today that still carry money. Expects alias "s" and
    ' a @uid parameter.
    Public Const MySalesTodayWhere As String =
        "DATE(s.sale_datetime) = CURDATE() AND s.status IN ('Completed','Partially Refunded') AND s.user_id = @uid"

    ' =========================================================================
    '  SALES RECEIPT
    ' =========================================================================
    Public Class SaleReceipt
        Public SaleNo As String = ""
        Public At As DateTime
        Public Cashier As String = ""
        Public PayName As String = ""
        Public IsCash As Boolean
        Public Subtotal As Decimal
        Public Discount As Decimal
        Public DiscType As String = "None"
        Public Occasion As String = ""
        Public Pct As Decimal
        Public VatExempt As Boolean
        Public NetSales As Decimal
        Public Vat As Decimal
        Public Total As Decimal
        Public Tendered As Decimal
        Public Change As Decimal
        Public RefNo As String = ""
        Public ChequeAcct As String = ""
        Public ExemptName As String = ""
        Public ExemptId As String = ""
        Public Lines As New List(Of (name As String, qty As Integer, price As Decimal, line As Decimal))
    End Class

    ' Loads and previews the receipt for any sale. Returns False (after telling
    ' the user) when it could not be loaded.
    Public Function ShowSaleReceipt(saleId As Long) As Boolean
        Dim r As SaleReceipt
        Try
            r = LoadSaleReceipt(saleId)
        Catch ex As Exception
            AppModal.Show("Could not load the receipt:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Receipt", Windows.Forms.MessageBoxButtons.OK, Windows.Forms.MessageBoxIcon.Error)
            Return False
        End Try
        If r Is Nothing Then
            AppModal.Show("That sale could not be found.", "Receipt",
                          Windows.Forms.MessageBoxButtons.OK, Windows.Forms.MessageBoxIcon.Warning)
            Return False
        End If
        ' No receiptNo: the printer adds a barcode of it to any slip that has
        ' none, and the sales receipt carries no barcode (the number itself is
        ' on the Receipt No line).
        ReceiptPrinter.Preview("Sales Receipt", BuildSaleReceiptLines(r))
        Return True
    End Function

    ' sales + sale_items (+ the method's type and the cashier's name). Optional
    ' columns (cheque, Senior/PWD holder, promo occasion) are read when the
    ' database has them, so an un-migrated database still prints.
    Public Function LoadSaleReceipt(saleId As Long) As SaleReceipt
        Dim r As SaleReceipt = Nothing
        Dim methodId As Integer = 0
        Using conn As MySqlConnection = Db.GetConnection()
            conn.Open()
            Using cmd As New MySqlCommand(
                "SELECT s.*, u.full_name AS cashier_name, pm.name AS method_name " &
                "FROM sales s " &
                "LEFT JOIN users u ON u.user_id = s.user_id " &
                "LEFT JOIN payment_methods pm ON pm.method_id = s.method_id " &
                "WHERE s.sale_id = @sid", conn)
                cmd.Parameters.AddWithValue("@sid", saleId)
                Using rdr = cmd.ExecuteReader()
                    If Not rdr.Read() Then Return Nothing
                    r = New SaleReceipt With {
                        .SaleNo = Str(rdr, "sale_no"),
                        .At = CDate(rdr("sale_datetime")),
                        .Cashier = Str(rdr, "cashier_name"),
                        .PayName = Str(rdr, "method_name"),
                        .Subtotal = Dec(rdr, "subtotal"),
                        .Discount = Dec(rdr, "discount_amount"),
                        .DiscType = If(Str(rdr, "discount_type") = "", "None", Str(rdr, "discount_type")),
                        .Occasion = Str(rdr, "discount_occasion"),
                        .Pct = Dec(rdr, "discount_pct"),
                        .Vat = Dec(rdr, "vat_amount"),
                        .Total = Dec(rdr, "total"),
                        .Tendered = Dec(rdr, "amount_tendered"),
                        .Change = Dec(rdr, "change_due"),
                        .RefNo = Str(rdr, "reference_no"),
                        .ChequeAcct = Str(rdr, "cheque_account_name"),
                        .ExemptName = Str(rdr, "exempt_holder_name"),
                        .ExemptId = Str(rdr, "exempt_id_no")}
                    If HasCol(rdr, "method_id") AndAlso Not IsDBNull(rdr("method_id")) Then methodId = CInt(rdr("method_id"))
                End Using
            End Using

            Using cmd As New MySqlCommand(
                "SELECT COALESCE(NULLIF(si.description, ''), p.name) AS item_name, si.qty, si.unit_price, si.line_total " &
                "FROM sale_items si LEFT JOIN products p ON p.product_id = si.product_id " &
                "WHERE si.sale_id = @sid ORDER BY si.sale_item_id", conn)
                cmd.Parameters.AddWithValue("@sid", saleId)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        r.Lines.Add((Str(rdr, "item_name"), CInt(rdr("qty")), Dec(rdr, "unit_price"), Dec(rdr, "line_total")))
                    End While
                End Using
            End Using
        End Using

        ' Same rules the till used when the sale was rung up.
        r.VatExempt = StoreSettings.IsVatExemptDiscount(r.DiscType)
        ' Exempt: the net is the total and there is no VAT. Otherwise the
        ' pre-VAT figure is total less VAT under both inclusive and exclusive
        ' pricing (see StoreSettings.ComputeSaleTotals).
        r.NetSales = If(r.VatExempt, r.Total, r.Total - r.Vat)
        ' Cash or not comes from the method's TYPE, like the payment prompt.
        For Each m In PaymentMethods.LoadAll(activeOnly:=False)
            If m.MethodId = methodId Then
                r.IsCash = m.IsCash
                If r.PayName = "" Then r.PayName = m.Name
                Exit For
            End If
        Next
        Return r
    End Function

    ' Laid out like a real 80mm thermal receipt: store header, receipt
    ' details, itemised lines, a large TOTAL, payment and change, the VAT
    ' breakdown, then "sold to" lines. The Returns screen looks a sale up by
    ' the Receipt No printed near the top.
    Public Function BuildSaleReceiptLines(r As SaleReceipt) As List(Of ReceiptPrinter.RLine)
        Dim peso As String = ChrW(8369)
        Dim money = Function(v As Decimal) v.ToString("N2")
        Dim lines As New List(Of ReceiptPrinter.RLine)

        ' ── Store header ─────────────────────────────────────────────────────
        lines.Add(New ReceiptPrinter.RLine(StoreSettings.StoreName, , ReceiptPrinter.LineStyle.Title))
        If StoreSettings.StoreAddress <> "" Then
            lines.Add(New ReceiptPrinter.RLine(StoreSettings.StoreAddress, , ReceiptPrinter.LineStyle.Muted))
        End If
        If StoreSettings.StoreContact <> "" Then
            lines.Add(New ReceiptPrinter.RLine(StoreSettings.StoreContact, , ReceiptPrinter.LineStyle.Muted))
        End If
        If StoreSettings.StoreTin <> "" Then
            lines.Add(New ReceiptPrinter.RLine("VAT REG TIN: " & StoreSettings.StoreTin, , ReceiptPrinter.LineStyle.Muted))
        End If
        ' Solid rules frame the document title (Dec 2026 refresh).
        lines.Add(ReceiptPrinter.Spacer())
        lines.Add(ReceiptPrinter.DoubleDivider())
        lines.Add(ReceiptPrinter.Center(StoreSettings.StoreTagline.ToUpperInvariant()))
        lines.Add(ReceiptPrinter.DoubleDivider())

        ' ── Receipt details ──────────────────────────────────────────────────
        ' Date and time on one line; the receipt number in bold, since the
        ' Returns screen looks a sale up by it.
        lines.Add(New ReceiptPrinter.RLine("Receipt No.", r.SaleNo, ReceiptPrinter.LineStyle.Bold))
        lines.Add(New ReceiptPrinter.RLine("Date", r.At.ToString("MMM d, yyyy  h:mm tt")))
        lines.Add(New ReceiptPrinter.RLine("Cashier", r.Cashier))
        lines.Add(New ReceiptPrinter.RLine("Register", "01"))
        lines.Add(ReceiptPrinter.Divider())

        ' ── Items ────────────────────────────────────────────────────────────
        ' Name on its own line, then "qty x price" small with the line amount.
        lines.Add(New ReceiptPrinter.RLine("ITEM", "AMOUNT", ReceiptPrinter.LineStyle.Bold))
        lines.Add(ReceiptPrinter.Divider())
        Dim units As Integer = 0
        For Each it In r.Lines
            lines.Add(New ReceiptPrinter.RLine(it.name))
            lines.Add(New ReceiptPrinter.RLine(it.qty.ToString() & " x " & money(it.price), money(it.line),
                                               ReceiptPrinter.LineStyle.Detail))
            units += it.qty
        Next
        lines.Add(ReceiptPrinter.Divider())
        lines.Add(New ReceiptPrinter.RLine(r.Lines.Count & If(r.Lines.Count = 1, " item", " items") &
                                           "  ·  " & units & If(units = 1, " unit", " units"), ,
                                           ReceiptPrinter.LineStyle.Detail))
        lines.Add(New ReceiptPrinter.RLine("Subtotal", money(r.Subtotal)))
        If r.Discount > 0 Then
            ' Senior/PWD keeps its statutory line, so older exempt sales still
            ' print as they did. A Promo with an occasion prints it, e.g.
            ' "Promo: Anniversary Sale 10%".
            Dim promoLabel As String = "Promo Discount"
            If r.DiscType = "Promo" AndAlso r.Occasion <> "" Then
                promoLabel = "Promo: " & r.Occasion & If(r.Pct > 0, " " & r.Pct.ToString("0.##") & "%", "")
            End If
            Dim discLabel As String = If(r.VatExempt, r.DiscType & " Discount (20%)",
                                         If(r.DiscType = "Promo", promoLabel, "Discount"))
            lines.Add(New ReceiptPrinter.RLine(discLabel, "-" & money(r.Discount)))
        End If

        ' ── VAT inside the price ─────────────────────────────────────────────
        ' Prices already include VAT, so the receipt reads top-down as
        ' Subtotal / VATable Sales / VAT / TOTAL, with VATable + VAT = TOTAL.
        lines.Add(New ReceiptPrinter.RLine("VATable Sales", money(If(r.VatExempt, 0D, r.NetSales))))
        lines.Add(New ReceiptPrinter.RLine(StoreSettings.VatLabel, money(If(r.VatExempt, 0D, r.Vat))))

        ' ── Total ────────────────────────────────────────────────────────────
        lines.Add(ReceiptPrinter.DoubleDivider())
        lines.Add(ReceiptPrinter.Total("TOTAL", peso & " " & money(r.Total)))
        lines.Add(ReceiptPrinter.DoubleDivider())

        ' ── Payment ──────────────────────────────────────────────────────────
        ' Tendered/Change only for a Cash-TYPE method.
        Dim payName As String = If(String.IsNullOrEmpty(r.PayName), "Payment", r.PayName)
        If r.IsCash Then
            lines.Add(New ReceiptPrinter.RLine(payName & " Tendered", money(r.Tendered)))
            lines.Add(New ReceiptPrinter.RLine("Change", money(r.Change), ReceiptPrinter.LineStyle.Bold))
        Else
            lines.Add(New ReceiptPrinter.RLine("Paid by " & payName, money(r.Total)))
        End If
        If Not String.IsNullOrEmpty(r.ChequeAcct) Then
            lines.Add(New ReceiptPrinter.RLine("Account Name", r.ChequeAcct, ReceiptPrinter.LineStyle.Detail))
            lines.Add(New ReceiptPrinter.RLine("Check No.", r.RefNo, ReceiptPrinter.LineStyle.Detail))
        ElseIf Not String.IsNullOrEmpty(r.RefNo) Then
            lines.Add(New ReceiptPrinter.RLine("Ref No.", r.RefNo, ReceiptPrinter.LineStyle.Detail))
        End If
        lines.Add(ReceiptPrinter.Divider())

        ' ── Rest of the BIR breakdown ────────────────────────────────────────
        ' VATable Sales and VAT print above TOTAL; BIR also wants the exempt
        ' and zero-rated figures shown, so they stay here, in small type.
        lines.Add(New ReceiptPrinter.RLine("VAT-Exempt Sales", money(If(r.VatExempt, r.NetSales, 0D)), ReceiptPrinter.LineStyle.Detail))
        lines.Add(New ReceiptPrinter.RLine("Zero-Rated Sales", money(0D), ReceiptPrinter.LineStyle.Detail))
        lines.Add(ReceiptPrinter.Divider())

        ' ── Customer ─────────────────────────────────────────────────────────
        ' The cardholder name and ID must appear for the discount to be
        ' claimable, so they print on every exempt sale.
        If r.VatExempt Then
            lines.Add(New ReceiptPrinter.RLine(r.DiscType & " Name", r.ExemptName))
            lines.Add(New ReceiptPrinter.RLine(r.DiscType & " ID No.", r.ExemptId))
            lines.Add(New ReceiptPrinter.RLine("Signature", "______________________"))
        Else
            lines.Add(New ReceiptPrinter.RLine("Sold to", "______________________"))
            lines.Add(New ReceiptPrinter.RLine("Address", "______________________"))
            lines.Add(New ReceiptPrinter.RLine("TIN", "______________________"))
        End If

        ' ── Footer ───────────────────────────────────────────────────────────
        lines.Add(ReceiptPrinter.Spacer())
        lines.Add(ReceiptPrinter.Center("Thank you for shopping!"))
        lines.Add(New ReceiptPrinter.RLine("Please keep this receipt for returns and exchanges.", ,
                                           ReceiptPrinter.LineStyle.Muted))
        Return lines
    End Function

    ' =========================================================================
    '  REFUND SLIP
    ' =========================================================================
    Public Class RefundSlip
        Public ReturnNo As String = ""
        Public SaleNo As String = ""
        Public At As DateTime
        Public ProcessedBy As String = ""
        Public Reason As String = ""
        Public Method As String = ""          ' as stored: Cash, CardReversal, EWallet, StoreCredit
        ' E-Wallet transfer reference (returns.refund_reference, migration
        ' 26). Blank for cash, for refunds made before it, and on a database
        ' without the column; the slip then simply has no Reference line.
        Public Reference As String = ""
        ' Restocking fee: no longer charged (Dec 2026). Kept so refunds made
        ' with a fee before then still reprint with their fee line.
        Public FeePct As Decimal
        Public Subtotal As Decimal
        Public Fee As Decimal
        Public Total As Decimal
        Public Lines As New List(Of (name As String, qty As Integer, amt As Decimal))
    End Class

    Public Function RefundMethodDisplay(stored As String) As String
        Select Case stored
            Case "CardReversal" : Return "Card Reversal"
            Case "EWallet" : Return "E-Wallet"
            Case "StoreCredit" : Return "Store Credit"
            Case Else : Return stored
        End Select
    End Function

    ' The processed-refund part of the Returns "Print Slip" layout. The caller
    ' adds the header and footer with SlipHeader / SlipFooter.
    Public Sub AddRefundSlipBody(lines As List(Of ReceiptPrinter.RLine), s As RefundSlip)
        lines.Add(New ReceiptPrinter.RLine("Return No:", s.ReturnNo))
        lines.Add(New ReceiptPrinter.RLine("Orig. Receipt:", s.SaleNo))
        lines.Add(New ReceiptPrinter.RLine("Date:", s.At.ToString("MMM d, yyyy h:mm tt")))
        lines.Add(New ReceiptPrinter.RLine("Processed by:", s.ProcessedBy))
        lines.Add(New ReceiptPrinter.RLine("Reason:", s.Reason))
        lines.Add(New ReceiptPrinter.RLine("Method:", RefundMethodDisplay(s.Method)))
        If Not String.IsNullOrEmpty(s.Reference) Then
            lines.Add(New ReceiptPrinter.RLine("Reference:", s.Reference))
        End If
        lines.Add(ReceiptPrinter.Divider())
        For Each it In s.Lines
            lines.Add(New ReceiptPrinter.RLine(it.name, "", ReceiptPrinter.LineStyle.Bold))
            lines.Add(New ReceiptPrinter.RLine("  qty " & it.qty.ToString(), "₱ " & it.amt.ToString("N2")))
        Next
        ' Subtotal and fee only for an old refund that carried a restocking
        ' fee; without one the subtotal is just the refund again.
        If s.Fee > 0 Then
            lines.Add(ReceiptPrinter.Divider())
            lines.Add(New ReceiptPrinter.RLine("Subtotal", "₱ " & s.Subtotal.ToString("N2")))
            lines.Add(New ReceiptPrinter.RLine("Restocking fee (" & s.FeePct.ToString("0.##") & "%)",
                                               "− ₱ " & s.Fee.ToString("N2")))
        End If
        lines.Add(ReceiptPrinter.DoubleDivider())
        lines.Add(ReceiptPrinter.Total("REFUND", "₱ " & s.Total.ToString("N2")))
        lines.Add(ReceiptPrinter.DoubleDivider())
        lines.Add(ReceiptPrinter.Barcode(s.ReturnNo))
    End Sub

    Public Sub AddSlipHeader(lines As List(Of ReceiptPrinter.RLine))
        ' Store identity comes from settings, exactly as the sales receipt does.
        lines.Add(New ReceiptPrinter.RLine(StoreSettings.StoreName, , ReceiptPrinter.LineStyle.Title))
        lines.Add(New ReceiptPrinter.RLine("Return / Refund Slip", , ReceiptPrinter.LineStyle.Muted))
        lines.Add(ReceiptPrinter.Divider())
    End Sub

    Public Sub AddSlipFooter(lines As List(Of ReceiptPrinter.RLine))
        lines.Add(ReceiptPrinter.Spacer())
        lines.Add(New ReceiptPrinter.RLine("Keep this slip for your records.", , ReceiptPrinter.LineStyle.Muted))
    End Sub

    ' ── Reader helpers: a missing or NULL column reads as empty / zero ──────
    Private Function HasCol(rdr As MySqlDataReader, name As String) As Boolean
        For i = 0 To rdr.FieldCount - 1
            If String.Equals(rdr.GetName(i), name, StringComparison.OrdinalIgnoreCase) Then Return True
        Next
        Return False
    End Function

    Private Function Str(rdr As MySqlDataReader, name As String) As String
        If Not HasCol(rdr, name) OrElse IsDBNull(rdr(name)) Then Return ""
        Return rdr(name).ToString()
    End Function

    Private Function Dec(rdr As MySqlDataReader, name As String) As Decimal
        If Not HasCol(rdr, name) OrElse IsDBNull(rdr(name)) Then Return 0D
        Return Convert.ToDecimal(rdr(name))
    End Function

End Module
