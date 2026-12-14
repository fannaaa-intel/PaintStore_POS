Imports MySql.Data.MySqlClient

' =============================================================================
'  PaymentTotals - this cashier's net sales today, split into Cash / E-Wallet /
'  Cheque (owner request, Dec 2026).
'
'  Uses the same rows and the same net rule as "Sales today" (ReceiptDocs.
'  NetSaleSql + MySalesTodayWhere), so the three figures always add up to it.
'  A method is put in a bucket by its payment_methods TYPE, never its name:
'  Cash -> Cash, Cheque -> Cheque, Reference (any e-wallet) -> E-Wallet.
'  All three buckets are always returned, at zero when nothing was taken.
' =============================================================================
Public Module PaymentTotals

    Public Class Bucket
        Public Label As String = ""
        Public Amount As Decimal
        Public Count As Integer
    End Class

    Public ReadOnly Labels As String() = {"Cash", "E-Wallet", "Cheque"}

    ' Which bucket a method's type goes in.
    Public Function BucketIndex(type As String) As Integer
        Select Case If(type, "").Trim().ToLowerInvariant()
            Case "cash" : Return 0
            Case "cheque" : Return 2
            Case Else : Return 1
        End Select
    End Function

    ''' <summary>Net sales today for the signed-in cashier, one bucket per label.</summary>
    Public Function MyToday() As List(Of Bucket)
        Dim buckets As New List(Of Bucket)
        For Each l In Labels
            buckets.Add(New Bucket With {.Label = l})
        Next

        ' method_id -> type (inferred from the name on an un-migrated database).
        Dim types As New Dictionary(Of Integer, String)
        For Each m In PaymentMethods.LoadAll(False)
            types(m.MethodId) = m.Type
        Next

        Using conn = Db.GetConnection()
            conn.Open()
            Using cmd As New MySqlCommand(
                "SELECT s.method_id, MAX(pm.name) AS method_name, " &
                "COALESCE(SUM(" & ReceiptDocs.NetSaleSql & "),0) AS amt, COUNT(*) AS n " &
                "FROM sales s LEFT JOIN payment_methods pm ON pm.method_id = s.method_id " &
                "WHERE " & ReceiptDocs.MySalesTodayWhere & " GROUP BY s.method_id", conn)
                cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        Dim type As String = Nothing
                        If Not IsDBNull(rdr("method_id")) Then
                            Dim id As Integer = Convert.ToInt32(rdr("method_id"))
                            If types.ContainsKey(id) Then type = types(id)
                        End If
                        If type Is Nothing Then
                            ' Types could not be read: judge by the name, as
                            ' PaymentMethods does on an un-migrated database.
                            Dim nm As String = If(IsDBNull(rdr("method_name")), "", rdr("method_name").ToString())
                            type = If(nm.IndexOf("cheque", StringComparison.OrdinalIgnoreCase) >= 0, "Cheque",
                                   If(PaymentMethods.NameLooksLikeCash(nm), "Cash", "Reference"))
                        End If
                        Dim b = buckets(BucketIndex(type))
                        b.Amount += CDec(rdr("amt"))
                        b.Count += Convert.ToInt32(rdr("n"))
                    End While
                End Using
            End Using
        End Using
        Return buckets
    End Function

End Module
