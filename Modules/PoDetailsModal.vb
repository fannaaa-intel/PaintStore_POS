Imports System.Drawing
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  PoDetailsModal — one purchase order at a glance, with the items bought.
'
'  Opened by clicking a P.O. number in Accountant > Payables (the payment list)
'  and in Procurement > Reports. Before this, Payables showed a plain text box
'  with the supplier and total only; nobody could see WHAT the money was for.
'
'  Shows:
'    * header facts   supplier, dates, delivery status, payment status
'    * items table    product, qty ordered, qty received, unit cost, line total
'    * problems       any defective / missing units found at receiving, under
'                     the product they belong to (see DeliveryIssues)
'
'  An optional primary button (e.g. "Record Payment") lets the caller put its
'  own action on the window. Show returns True only when that button was used.
' =============================================================================
Public Module PoDetailsModal

    Private ReadOnly TitleClr As Color = Theme.N900
    Private ReadOnly Peso As String = ChrW(8369)

    Private Const CARD_W As Integer = 820
    Private Const MAX_TABLE_H As Integer = 300

    Private Class Header
        Public PoNo As String = ""
        Public Supplier As String = ""
        Public OrderDate As DateTime
        Public ExpectedDate As DateTime?
        Public Status As String = ""
        Public TotalCost As Decimal
        Public PaidAt As DateTime?
        Public AmountPaid As Decimal?
        Public PayMethod As String = ""
        Public CreatedBy As String = ""
    End Class

    Private Class Line
        Public ProductId As Integer
        Public Name As String = ""
        Public Sku As String = ""
        Public Qty As Integer
        Public Received As Integer
        Public UnitCost As Decimal
        Public LineCost As Decimal
    End Class

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Function Show(poId As Integer,
                         Optional actionText As String = Nothing,
                         Optional footNote As String = Nothing) As Boolean
        Dim hdr As Header = Nothing
        Dim lines As New List(Of Line)
        Try
            hdr = LoadHeader(poId)
            If hdr IsNot Nothing Then lines = LoadLines(poId)
        Catch ex As Exception
            AppModal.Show("Could not load the purchase order:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return False
        End Try
        If hdr Is Nothing Then
            AppModal.Show("That purchase order could not be found.", "Not Found",
                          MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return False
        End If

        Dim issues As List(Of DeliveryIssues.Issue) = DeliveryIssues.ForPo(poId)
        Dim acted As Boolean = False

        Dim dlg As New DialogShell(hdr.PoNo, CARD_W, Tone.Brand, Icons.Document,
                                   hdr.Supplier & If(hdr.CreatedBy = "", "", "   " & ChrW(8226) & "   prepared by " & hdr.CreatedBy))
        Dim f As Form = dlg.Form
        Dim innerW As Integer = dlg.BodyWidth

        Dim stBadge As New StatusBadge With {.Text = hdr.Status}
        stBadge.Location = New Point(CARD_W - ModalFrame.Pad - stBadge.Width, ModalFrame.Pad + 7)
        f.Controls.Add(stBadge)
        stBadge.BringToFront()

        ' ── Facts tile ──────────────────────────────────────────────────────
        Dim facts As New Panel With {
            .Location = New Point(0, 0), .Size = New Size(innerW, 64),
            .BackColor = Theme.N0
        }
        AddHandler facts.Paint,
            Sub(s As Object, e As PaintEventArgs)
                Surface.HighQuality(e.Graphics)
                Dim rc As New Rectangle(0, 0, facts.Width - 1, facts.Height - 1)
                Surface.Fill(e.Graphics, rc, Theme.RadiusMd, Theme.N50)
                Surface.Stroke(e.Graphics, rc, Theme.RadiusMd, Theme.N150)
            End Sub

        Dim payText As String
        Dim payClr As Color
        Dim paidSum As Decimal = If(hdr.AmountPaid, 0D)
        Dim payStatus As String = SupplierPayments.StatusOf(hdr.PaidAt.HasValue, paidSum)
        payClr = SupplierPayments.StatusColors(payStatus).fore
        If hdr.PaidAt.HasValue Then
            payText = "Paid " & hdr.PaidAt.Value.ToString("MMM d, yyyy")
            If hdr.AmountPaid.HasValue Then payText &= "  (" & Peso & paidSum.ToString("N2") & ")"
        ElseIf payStatus = SupplierPayments.STATUS_PARTIAL Then
            payText = "Partial: " & Peso & paidSum.ToString("N2") & " paid"
        Else
            payText = "Unpaid"
        End If

        Dim factList As New List(Of (cap As String, val As String, clr As Color)) From {
            ("ORDERED", hdr.OrderDate.ToString("MMM d, yyyy"), TitleClr),
            ("EXPECTED", If(hdr.ExpectedDate.HasValue, hdr.ExpectedDate.Value.ToString("MMM d, yyyy"), ChrW(8212)), TitleClr),
            ("PAYMENT", payText, payClr),
            ("TOTAL COST", Peso & hdr.TotalCost.ToString("N2"), Theme.N900)
        }
        Dim colW As Integer = innerW \ factList.Count
        For i As Integer = 0 To factList.Count - 1
            facts.Controls.Add(New Label With {
                .Text = factList(i).cap, .Font = TableStyle.HeaderFont,
                .ForeColor = Theme.N600, .AutoSize = True,
                .Location = New Point(16 + i * colW, 12), .BackColor = Theme.Clear
            })
            facts.Controls.Add(New Label With {
                .Text = factList(i).val, .Font = Theme.Semibold(10.5F),
                .ForeColor = factList(i).clr, .AutoSize = False, .AutoEllipsis = True,
                .Size = New Size(colW - 20, 22),
                .Location = New Point(16 + i * colW, 30), .BackColor = Theme.Clear
            })
        Next
        dlg.Body.Controls.Add(facts)

        ' ── Items table ─────────────────────────────────────────────────────
        Dim capItems As Label = DialogShell.FieldLabel("Items bought  (" & lines.Count & ")", 0, facts.Bottom + Theme.S4)
        dlg.Body.Controls.Add(capItems)

        ' Column x positions inside the table (relative to innerW).
        Dim xQty As Integer = CInt(innerW * 0.5)
        Dim xRcv As Integer = CInt(innerW * 0.61)
        Dim xUnit As Integer = CInt(innerW * 0.72)
        Dim xTotal As Integer = innerW - 12
        Const NUM_W As Integer = 90

        Dim head As New Panel With {.Location = New Point(0, capItems.Bottom + 6), .Size = New Size(innerW, Theme.HeaderRowH)}
        TableStyle.StyleHeader(head)
        Dim addHead As Action(Of String, Integer, Boolean) =
            Sub(text As String, x As Integer, rightAlign As Boolean)
                Dim l As Label = TableStyle.HeaderLabel(text, If(rightAlign, ContentAlignment.MiddleRight, ContentAlignment.MiddleLeft))
                l.Size = New Size(If(rightAlign, NUM_W, 300), Theme.HeaderRowH)
                l.Location = New Point(If(rightAlign, x - NUM_W, x), 0)
                head.Controls.Add(l)
            End Sub
        addHead("PRODUCT", 12, False)
        addHead("ORDERED", xQty + NUM_W \ 2, True)
        addHead("RECEIVED", xRcv + NUM_W \ 2, True)
        addHead("UNIT COST", xUnit + NUM_W \ 2 + 10, True)
        addHead("LINE TOTAL", xTotal, True)
        dlg.Body.Controls.Add(head)

        Dim body As New Panel With {
            .Location = New Point(0, head.Bottom), .Width = innerW,
            .BackColor = Theme.N0, .AutoScroll = True
        }
        Dim y As Integer = 0
        If lines.Count = 0 Then
            body.Controls.Add(New Label With {
                .Text = "This purchase order has no items.", .Font = Theme.FontBody,
                .ForeColor = Theme.N500, .AutoSize = True, .Location = New Point(12, 14),
                .BackColor = Theme.Clear
            })
            y = 48
        Else
            For Each ln In lines
                Dim lnIssues = issues.Where(Function(i) i.ProductId = ln.ProductId).ToList()
                Dim rowH As Integer = 50 + lnIssues.Count * 20
                Dim row As New Panel With {
                    .Location = New Point(0, y), .Size = New Size(innerW - 18, rowH),
                    .BackColor = Theme.N0
                }
                TableStyle.AttachDivider(row)
                row.Controls.Add(New Label With {
                    .Text = ln.Name, .Font = Theme.Semibold(10.0F),
                    .ForeColor = Theme.N900, .AutoSize = False, .AutoEllipsis = True,
                    .Size = New Size(xQty - NUM_W \ 2 - 20, 20), .Location = New Point(12, 7),
                    .BackColor = Theme.Clear, .UseMnemonic = False
                })
                row.Controls.Add(New Label With {
                    .Text = ln.Sku, .Font = Theme.FontSmall,
                    .ForeColor = Theme.N500, .AutoSize = True, .Location = New Point(12, 27),
                    .BackColor = Theme.Clear, .UseMnemonic = False
                })
                Dim addNum As Action(Of String, Integer, Color, Boolean) =
                    Sub(text As String, rightEdge As Integer, clr As Color, bold As Boolean)
                        row.Controls.Add(New Label With {
                            .Text = text,
                            .Font = If(bold, Theme.Semibold(10.0F), Theme.FontBody),
                            .ForeColor = clr, .AutoSize = False, .Size = New Size(NUM_W, 20),
                            .TextAlign = ContentAlignment.MiddleRight,
                            .Location = New Point(rightEdge - NUM_W, 14), .BackColor = Theme.Clear
                        })
                    End Sub
                addNum(ln.Qty.ToString("N0"), xQty + NUM_W \ 2, TitleClr, False)
                addNum(ln.Received.ToString("N0"), xRcv + NUM_W \ 2,
                       If(ln.Received >= ln.Qty, Theme.Brand700, If(ln.Received > 0, Theme.WarningText, Theme.N500)), False)
                addNum(Peso & ln.UnitCost.ToString("N2"), xUnit + NUM_W \ 2 + 10, Theme.N600, False)
                addNum(Peso & ln.LineCost.ToString("N2"), xTotal - 18, Theme.N900, True)

                Dim iy As Integer = 46
                For Each iss In lnIssues
                    row.Controls.Add(New Label With {
                        .Text = ChrW(9888) & "  " & iss.Summary,
                        .Font = Theme.FontSmall,
                        .ForeColor = If(iss.Action = DeliveryIssues.ACTION_ACCEPT, Theme.WarningText, Theme.DangerText),
                        .AutoSize = False, .AutoEllipsis = True,
                        .Size = New Size(innerW - 60, 18), .Location = New Point(12, iy - 2),
                        .BackColor = Theme.Clear, .UseMnemonic = False
                    })
                    iy += 20
                Next
                body.Controls.Add(row)
                y += rowH
            Next
        End If
        body.Height = Math.Min(MAX_TABLE_H, Math.Max(48, y + 2))
        dlg.Body.Controls.Add(body)

        ' ── Total line ──────────────────────────────────────────────────────
        Dim lblTotal As New Label With {
            .Text = "TOTAL   " & Peso & hdr.TotalCost.ToString("N2"),
            .Font = Theme.Bold(12.0F), .ForeColor = Theme.N900,
            .AutoSize = False, .Size = New Size(innerW, 26),
            .TextAlign = ContentAlignment.MiddleRight,
            .Location = New Point(0, body.Bottom + 10), .BackColor = Theme.Clear
        }
        dlg.Body.Controls.Add(lblTotal)

        Dim nextY As Integer = lblTotal.Bottom + 6
        If Not String.IsNullOrWhiteSpace(footNote) Then
            Dim lblNote As New Label With {
                .Text = footNote, .Font = Theme.FontBody, .ForeColor = Theme.N600,
                .AutoSize = False, .Size = New Size(innerW, 38),
                .Location = New Point(0, nextY), .BackColor = Theme.Clear, .UseMnemonic = False
            }
            dlg.Body.Controls.Add(lblNote)
            nextY = lblNote.Bottom
        End If

        ' ── Buttons ─────────────────────────────────────────────────────────
        Dim hasAction As Boolean = Not String.IsNullOrWhiteSpace(actionText)
        dlg.AddButton("Close", ButtonVariant.Secondary, DialogResult.Cancel)
        If hasAction Then
            Dim btnAct As AppButton = dlg.AddButton(actionText, ButtonVariant.Primary)
            AddHandler btnAct.Click,
                Sub()
                    acted = True
                    f.Close()
                End Sub
        End If
        dlg.Finish(nextY)
        f.AcceptButton = Nothing

        Try
            Dim owner As Form = Form.ActiveForm
            If owner Is Nothing OrElse owner Is f Then
                f.StartPosition = FormStartPosition.CenterScreen
                f.ShowDialog()
            Else
                f.ShowDialog(owner)
            End If
        Finally
            f.Dispose()
        End Try
        Return acted
    End Function

    ' =========================================================================
    '  DATA
    ' =========================================================================
    Private Function LoadHeader(poId As Integer) As Header
        Using conn = Db.GetConnection()
            conn.Open()
            Dim hasPaidAt As Boolean = ColumnExists(conn, "purchase_orders", "paid_at")
            Dim hasPayments As Boolean = TableExists(conn, "supplier_payments")

            Dim hdr As Header = Nothing
            Using cmd As New MySqlCommand(
                "SELECT po.po_no, s.name AS sname, po.order_date, po.expected_date, po.status, " &
                "po.total_cost, " & If(hasPaidAt, "po.paid_at", "NULL AS paid_at") & ", " &
                "COALESCE(u.full_name, '') AS uname " &
                "FROM purchase_orders po JOIN suppliers s ON s.supplier_id = po.supplier_id " &
                "LEFT JOIN users u ON u.user_id = po.created_by WHERE po.po_id = @id", conn)
                cmd.Parameters.AddWithValue("@id", poId)
                Using rdr = cmd.ExecuteReader()
                    If rdr.Read() Then
                        hdr = New Header With {
                            .PoNo = rdr("po_no").ToString(),
                            .Supplier = rdr("sname").ToString(),
                            .OrderDate = Convert.ToDateTime(rdr("order_date")),
                            .ExpectedDate = If(IsDBNull(rdr("expected_date")), CType(Nothing, DateTime?),
                                               Convert.ToDateTime(rdr("expected_date"))),
                            .Status = rdr("status").ToString(),
                            .TotalCost = Convert.ToDecimal(rdr("total_cost")),
                            .PaidAt = If(IsDBNull(rdr("paid_at")), CType(Nothing, DateTime?),
                                         Convert.ToDateTime(rdr("paid_at"))),
                            .CreatedBy = rdr("uname").ToString()
                        }
                    End If
                End Using
            End Using
            If hdr Is Nothing Then Return Nothing

            If hasPayments Then
                Using cmd As New MySqlCommand(
                    "SELECT SUM(amount_paid) AS amount_paid, " &
                    "(SELECT method FROM supplier_payments WHERE po_id = @id ORDER BY payment_id DESC LIMIT 1) AS method " &
                    "FROM supplier_payments WHERE po_id = @id", conn)
                    cmd.Parameters.AddWithValue("@id", poId)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() AndAlso Not IsDBNull(rdr("amount_paid")) Then
                            hdr.AmountPaid = Convert.ToDecimal(rdr("amount_paid"))
                            hdr.PayMethod = rdr("method").ToString()
                        End If
                    End Using
                End Using
            End If
            Return hdr
        End Using
    End Function

    Private Function LoadLines(poId As Integer) As List(Of Line)
        Dim result As New List(Of Line)
        Using conn = Db.GetConnection()
            conn.Open()
            Using cmd As New MySqlCommand(
                "SELECT pi.product_id, p.name AS pname, p.sku, pi.qty, pi.unit_cost, pi.line_cost, " &
                "COALESCE((SELECT SUM(sm.qty_change) FROM stock_movements sm " &
                " WHERE sm.reference_type = 'receive' AND sm.reference_id = pi.po_id " &
                "   AND sm.product_id = pi.product_id), 0) AS received " &
                "FROM po_items pi JOIN products p ON p.product_id = pi.product_id " &
                "WHERE pi.po_id = @id ORDER BY p.name", conn)
                cmd.Parameters.AddWithValue("@id", poId)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        result.Add(New Line With {
                            .ProductId = Convert.ToInt32(rdr("product_id")),
                            .Name = rdr("pname").ToString(),
                            .Sku = rdr("sku").ToString(),
                            .Qty = Convert.ToInt32(rdr("qty")),
                            .Received = Convert.ToInt32(rdr("received")),
                            .UnitCost = Convert.ToDecimal(rdr("unit_cost")),
                            .LineCost = Convert.ToDecimal(rdr("line_cost"))
                        })
                    End While
                End Using
            End Using
        End Using
        Return result
    End Function

    Private Function ColumnExists(conn As MySqlConnection, table As String, column As String) As Boolean
        Try
            Using cmd As New MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() " &
                "AND table_name = @t AND column_name = @c", conn)
                cmd.Parameters.AddWithValue("@t", table)
                cmd.Parameters.AddWithValue("@c", column)
                Return Convert.ToInt32(cmd.ExecuteScalar()) > 0
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("PoDetailsModal.ColumnExists", swallowed)
            Return False
        End Try
    End Function

    Private Function TableExists(conn As MySqlConnection, table As String) As Boolean
        Try
            Using cmd As New MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() " &
                "AND table_name = @t", conn)
                cmd.Parameters.AddWithValue("@t", table)
                Return Convert.ToInt32(cmd.ExecuteScalar()) > 0
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("PoDetailsModal.TableExists", swallowed)
            Return False
        End Try
    End Function

End Module
