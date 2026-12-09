Imports System.Drawing
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  RequestReviewModal — the admin approves or rejects a purchase request.
'
'  THE FLOW (owner's decision, Sept 2026; Stock Requests added Dec 2026)
'    Only a PR reaches the admin. Inventory's Stock Requests go to Procurement
'    (StockRequests.vb), which turns them into a PR; this dialog shows a Stock
'    Request read-only, to anyone.
'    Procurement sends a PR            -> 'Pending'
'    Admin approves                    -> 'Approved'  (Procurement can now
'                                                      quote and order it)
'    Admin rejects, with a reason      -> 'Rejected'  (the reason is shown to
'                                                      the requester)
'    While 'Pending', the requester may edit or remove it (MyRequestsModal).
'
'  Opened from Admin > Procurement Overview > Purchase Requests. Every write is
'  guarded with "AND status = 'Pending'", so a request the requester edited or
'  removed a moment ago cannot be approved in its old form.
'
'  Also used read-only (no buttons but Close) for requests already decided.
' =============================================================================
Public Module RequestReviewModal

    Private ReadOnly Peso As String = ChrW(8369)

    Private Const CARD_W As Integer = 760

    Public Class RequestInfo
        Public RequestId As Integer
        Public RequestedBy As String = ""
        Public RequestedById As Integer
        Public CreatedAt As DateTime
        Public Status As String = ""
        Public Note As String = ""
        Public Purpose As String = ""
        Public ReviewNote As String = ""
        Public ReviewedBy As String = ""
        Public ReviewedAt As DateTime?
        ' 'PR' (Procurement -> Admin) or 'Stock Request' (Inventory -> Procurement).
        Public RequestType As String = StockRequests.TypePr
        ' PR: the Stock Requests it was made from ("REQ-0003, REQ-0004").
        Public SourceNos As String = ""
        ' Stock Request: the PRs it became ("REQ-0009 Approved").
        Public LinkedPrs As String = ""
        Public Lines As New List(Of RequestLine)

        Public ReadOnly Property IsStockRequest As Boolean
            Get
                Return RequestType = StockRequests.TypeStock
            End Get
        End Property

        ' Units still on the request: approved quantities once decided,
        ' removed lines left out.
        Public ReadOnly Property TotalUnits As Integer
            Get
                Return Lines.Sum(Function(l) l.EffectiveQty)
            End Get
        End Property

        Public ReadOnly Property EstValue As Decimal
            Get
                Return Lines.Sum(Function(l) l.UnitPrice * l.EffectiveQty)
            End Get
        End Property

        ' The admin removed a line or approved less than was asked.
        Public ReadOnly Property IsPartial As Boolean
            Get
                Return Lines.Any(Function(l) l.IsRemoved OrElse (l.LineStatus = "Approved" AndAlso l.ApprovedQty < l.Qty))
            End Get
        End Property
    End Class

    Public Class RequestLine
        Public PrItemId As Integer
        Public ProductId As Integer
        Public Name As String = ""
        Public Sku As String = ""
        Public Qty As Integer                 ' quantity requested
        Public StockQty As Integer
        Public ReorderLevel As Integer
        Public UnitPrice As Decimal
        ' The admin's decision (migration 28b): Pending / Approved / Removed.
        Public LineStatus As String = "Pending"
        Public ApprovedQty As Integer
        Public AdminNote As String = ""

        Public ReadOnly Property IsRemoved As Boolean
            Get
                Return LineStatus = "Removed"
            End Get
        End Property

        Public ReadOnly Property EffectiveQty As Integer
            Get
                If IsRemoved Then Return 0
                If LineStatus = "Approved" AndAlso ApprovedQty > 0 Then Return ApprovedQty
                Return Qty
            End Get
        End Property
    End Class

    ''' <summary>"REQ-0007" — the one way a request number is written.</summary>
    Public Function RequestNo(requestId As Integer) As String
        Return "REQ-" & requestId.ToString("0000")
    End Function

    ''' <summary>True when migration 22 added purchase_requests.review_note.</summary>
    Public Function HasReviewNote(conn As MySqlConnection, Optional tx As MySqlTransaction = Nothing) As Boolean
        Try
            Using cmd As New MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() " &
                "AND table_name = 'purchase_requests' AND column_name = 'review_note'", conn, tx)
                Return Convert.ToInt32(cmd.ExecuteScalar()) > 0
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("RequestReviewModal.HasReviewNote", swallowed)
            Return False
        End Try
    End Function

    ''' <summary>
    ''' SQL for a request line's estimated unit cost (aliases pri, p): what the
    ''' requester entered, else the product's cost price, else its selling price.
    ''' The same rule the request form uses to suggest a price.
    ''' </summary>
    Public Function EstPriceSql(hasLinePrice As Boolean) As String
        Dim fallback As String = "IF(COALESCE(p.cost_price,0) > 0, p.cost_price, COALESCE(p.unit_price,0))"
        Return If(hasLinePrice, "COALESCE(pri.unit_price, " & fallback & ")", fallback)
    End Function

    ''' <summary>The reason shown for a request: its purpose, or the typed part of the older note.</summary>
    Public Function PurposeText(info As RequestInfo) As String
        Return If(info.Purpose <> "", info.Purpose, TypedNote(info.Note))
    End Function

    ''' <summary>Loads a request and its product lines. Nothing when not found.</summary>
    Public Function LoadRequest(requestId As Integer) As RequestInfo
        Using conn = Db.GetConnection()
            conn.Open()
            Dim withNote As Boolean = HasReviewNote(conn)
            Dim withPurpose As Boolean = SupplierPayments.ColumnExists(conn, "purchase_requests", "purpose")
            Dim withPrice As Boolean = SupplierPayments.ColumnExists(conn, "purchase_request_items", "unit_price")
            Dim info As RequestInfo = Nothing
            Using cmd As New MySqlCommand(
                "SELECT pr.request_id, pr.requested_by, COALESCE(u.full_name,'Unknown') AS reqby, " &
                "pr.created_at, pr.status, COALESCE(pr.note,'') AS note, pr.reviewed_at, " &
                If(withPurpose, "COALESCE(pr.purpose,'')", "''") & " AS purpose, " &
                "COALESCE(v.full_name,'') AS revby, " &
                StockRequests.TypeSql(conn, "pr") & " AS request_type, " &
                "COALESCE(" & StockRequests.SourcesSql(conn, "pr") & ", '') AS source_nos, " &
                "COALESCE(" & StockRequests.LinkedPrsSql(conn, "pr") & ", '') AS linked_prs, " &
                If(withNote, "COALESCE(pr.review_note,'')", "''") & " AS review_note " &
                "FROM purchase_requests pr " &
                "LEFT JOIN users u ON u.user_id = pr.requested_by " &
                "LEFT JOIN users v ON v.user_id = pr.reviewed_by " &
                "WHERE pr.request_id = @id", conn)
                cmd.Parameters.AddWithValue("@id", requestId)
                Using rdr = cmd.ExecuteReader()
                    If rdr.Read() Then
                        info = New RequestInfo With {
                            .RequestId = Convert.ToInt32(rdr("request_id")),
                            .RequestedById = Convert.ToInt32(rdr("requested_by")),
                            .RequestedBy = rdr("reqby").ToString(),
                            .CreatedAt = Convert.ToDateTime(rdr("created_at")),
                            .Status = rdr("status").ToString(),
                            .Note = rdr("note").ToString(),
                            .Purpose = rdr("purpose").ToString(),
                            .ReviewedBy = rdr("revby").ToString(),
                            .ReviewedAt = If(IsDBNull(rdr("reviewed_at")), CType(Nothing, DateTime?),
                                             Convert.ToDateTime(rdr("reviewed_at"))),
                            .ReviewNote = rdr("review_note").ToString(),
                            .RequestType = rdr("request_type").ToString(),
                            .SourceNos = rdr("source_nos").ToString(),
                            .LinkedPrs = rdr("linked_prs").ToString()
                        }
                    End If
                End Using
            End Using
            If info Is Nothing Then Return Nothing

            Dim withLines As Boolean = PrLines.Has(conn)
            Using cmd As New MySqlCommand(
                "SELECT pri.pr_item_id, pri.product_id, p.name, p.sku, pri.qty_requested, p.stock_qty, " &
                If(withLines, "pri.line_status, COALESCE(pri.approved_qty, 0) AS approved_qty, COALESCE(pri.admin_note, '') AS admin_note, ",
                              "'Pending' AS line_status, 0 AS approved_qty, '' AS admin_note, ") &
                "COALESCE(p.reorder_level,0) AS reorder_level, " & EstPriceSql(withPrice) & " AS unit_price " &
                "FROM purchase_request_items pri JOIN products p ON p.product_id = pri.product_id " &
                "WHERE pri.request_id = @id ORDER BY pri.pr_item_id", conn)
                cmd.Parameters.AddWithValue("@id", requestId)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        info.Lines.Add(New RequestLine With {
                            .PrItemId = Convert.ToInt32(rdr("pr_item_id")),
                            .LineStatus = rdr("line_status").ToString(),
                            .ApprovedQty = Convert.ToInt32(rdr("approved_qty")),
                            .AdminNote = rdr("admin_note").ToString(),
                            .ProductId = Convert.ToInt32(rdr("product_id")),
                            .Name = rdr("name").ToString(),
                            .Sku = rdr("sku").ToString(),
                            .Qty = Convert.ToInt32(rdr("qty_requested")),
                            .StockQty = Convert.ToInt32(rdr("stock_qty")),
                            .ReorderLevel = Convert.ToInt32(rdr("reorder_level")),
                            .UnitPrice = Convert.ToDecimal(rdr("unit_price"))
                        })
                    End While
                End Using
            End Using
            Return info
        End Using
    End Function

    ' The note stored on a multi-product request starts with a generated
    ' "Request for N products (...)" prefix; the part the requester typed
    ' follows " — ". Shown without the prefix, since the table already says it.
    Public Function TypedNote(note As String) As String
        If String.IsNullOrEmpty(note) Then Return ""
        If note.StartsWith("Request for ", StringComparison.Ordinal) Then
            Dim i As Integer = note.IndexOf(" " & ChrW(8212) & " ", StringComparison.Ordinal)
            Return If(i >= 0, note.Substring(i + 3).Trim(), "")
        End If
        Return note
    End Function

    ' =========================================================================
    '  ENTRY POINT — returns "Approved", "Rejected" or Nothing (no change).
    ' =========================================================================
    Public Function Show(requestId As Integer) As String
        Dim info As RequestInfo
        Try
            info = LoadRequest(requestId)
        Catch ex As Exception
            AppModal.Show("Could not load the request:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return Nothing
        End Try
        If info Is Nothing Then
            AppModal.Show("This request no longer exists. The requester may have removed it.",
                          "Not Found", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return Nothing
        End If
        Return ShowInfo(info)
    End Function

    ''' <summary>Shows an already loaded request (the dialog itself).</summary>
    Public Function ShowInfo(info As RequestInfo) As String
        ' Only the admin decides; anyone else opening a request just reads it.
        ' A Stock Request is Procurement's to handle, never the admin's.
        Dim canDecide As Boolean = (info.Status = "Pending") AndAlso Not info.IsStockRequest AndAlso
            String.Equals(Session.CurrentRole, "Admin", StringComparison.OrdinalIgnoreCase)
        Dim outcome As String = Nothing

        Dim kindTitle As String = If(info.IsStockRequest, "Stock Request", "Purchase Request (PR)")
        Dim dlg As New DialogShell(If(canDecide, "Review " & kindTitle, kindTitle) & "  " & RequestNo(info.RequestId),
                                   CARD_W, Tone.Brand, Icons.Checklist,
                                   "Requested by " & info.RequestedBy & "   " & ChrW(8226) & "   " &
                                   info.CreatedAt.ToString("MMM d, yyyy  h:mm tt"))
        Dim f As Form = dlg.Form
        Dim innerW As Integer = dlg.BodyWidth

        ' Status badge at the top right of the header.
        Dim badge As New StatusBadge With {.Text = StatusText(info.RequestType, info.Status)}
        badge.BadgeTone = StatusBadge.ToneFor(info.Status)
        badge.Location = New Point(CARD_W - ModalFrame.Pad - badge.Width, ModalFrame.Pad + 7)
        f.Controls.Add(badge)
        badge.BringToFront()
        ' The admin removed a line or approved less than was asked.
        If info.Status <> "Pending" AndAlso info.Status <> "Rejected" AndAlso info.IsPartial Then
            Dim partialBadge As New StatusBadge With {.Text = "Partially approved", .BadgeTone = Tone.Warning}
            partialBadge.Location = New Point(badge.Left - Theme.S2 - partialBadge.Width, badge.Top)
            f.Controls.Add(partialBadge)
            partialBadge.BringToFront()
        End If

        Dim y As Integer = 0

        ' Why it is needed: the purpose (or, on older requests, the note).
        Dim typed As String = PurposeText(info)
        If typed <> "" Then
            Dim capPurpose As Label = DialogShell.FieldLabel("Purpose", 0, y)
            dlg.Body.Controls.Add(capPurpose)
            Dim noteBox As New Label With {
                .Text = typed, .Font = Theme.FontBody,
                .ForeColor = Theme.N900, .BackColor = Theme.N50, .AutoSize = False,
                .Size = New Size(innerW, 46), .Padding = New Padding(12, 4, 12, 4),
                .TextAlign = ContentAlignment.MiddleLeft, .AutoEllipsis = True,
                .Location = New Point(0, capPurpose.Bottom + 4), .UseMnemonic = False
            }
            dlg.Body.Controls.Add(noteBox)
            y = noteBox.Bottom + Theme.S3
        End If

        ' Where it came from / what it became.
        Dim origin As String = ""
        If info.IsStockRequest Then
            origin = If(info.LinkedPrs <> "", "Converted into " & info.LinkedPrs,
                        If(info.Status = "Pending", "Sent by Inventory, waiting for Procurement.", ""))
        ElseIf info.SourceNos <> "" Then
            origin = "Made from Inventory's stock requests " & info.SourceNos
        End If
        If origin <> "" Then
            Dim lblOrigin As New Label With {
                .Text = origin, .Font = Theme.FontBody, .ForeColor = Theme.N600,
                .AutoSize = False, .AutoEllipsis = True, .Size = New Size(innerW, 20),
                .Location = New Point(0, y), .BackColor = Theme.Clear, .UseMnemonic = False
            }
            dlg.Body.Controls.Add(lblOrigin)
            y = lblOrigin.Bottom + Theme.S2
        End If

        ' ── Items table ─────────────────────────────────────────────────────
        ' Deciding (admin, Pending PR): each line has an approve quantity
        ' (1 .. requested) and a Remove box. Otherwise the decision is shown:
        ' removed lines struck through with the admin's note, and the approved
        ' quantity beside the requested one.
        Dim decided As Boolean = info.Lines.Any(Function(l) l.LineStatus <> "Pending")
        Dim decisions As New Dictionary(Of Integer, LineDecision)
        For Each ln In info.Lines
            decisions(ln.PrItemId) = New LineDecision With {.Keep = True, .Qty = Math.Max(1, ln.Qty)}
        Next

        Const NUM_W As Integer = 96
        Dim xStock As Integer = CInt(innerW * If(canDecide, 0.42, 0.46))
        Dim xReq As Integer = CInt(innerW * If(canDecide, 0.53, 0.6))
        Dim xAppr As Integer = CInt(innerW * If(canDecide, 0.67, 0.74))
        Dim xVal As Integer = If(canDecide, CInt(innerW * 0.83), innerW - 30)
        Dim rowH As Integer = If(canDecide, Math.Max(48, Theme.ControlH + 14), 48)

        Dim head As New Panel With {.Location = New Point(0, y), .Size = New Size(innerW, Theme.HeaderRowH)}
        TableStyle.StyleHeader(head)
        Dim addHead As Action(Of String, Integer, Boolean) =
            Sub(text As String, x As Integer, rightAlign As Boolean)
                Dim l As Label = TableStyle.HeaderLabel(text, If(rightAlign, ContentAlignment.MiddleRight, ContentAlignment.MiddleLeft))
                l.Size = New Size(If(rightAlign, NUM_W + 30, 300), Theme.HeaderRowH)
                l.Location = New Point(If(rightAlign, x - NUM_W - 30, x), 0)
                head.Controls.Add(l)
            End Sub
        addHead("Product  (" & info.Lines.Count & ")", 12, False)
        addHead("Stock / Restock", xStock, True)
        addHead("Requested", xReq, True)
        If canDecide OrElse decided Then addHead(If(canDecide, "Approve Qty", "Approved"), xAppr, True)
        addHead("Est. Total", xVal, True)
        If canDecide Then addHead("Remove", innerW - 14, True)
        dlg.Body.Controls.Add(head)

        Dim lblTotals As New Label With {
            .Font = Theme.Semibold(10.0F), .ForeColor = Theme.N900,
            .AutoSize = False, .Size = New Size(innerW, 22), .TextAlign = ContentAlignment.MiddleRight,
            .BackColor = Theme.Clear
        }
        ' Totals follow the decision being made (or the one already made).
        Dim refreshTotals As Action =
            Sub()
                Dim nKept As Integer = 0, units As Integer = 0
                Dim value As Decimal = 0D
                For Each ln In info.Lines
                    Dim q As Integer
                    If canDecide Then
                        Dim d As LineDecision = decisions(ln.PrItemId)
                        q = If(d.Keep, d.Qty, 0)
                    Else
                        q = ln.EffectiveQty
                    End If
                    If q > 0 Then nKept += 1
                    units += q
                    value += ln.UnitPrice * q
                Next
                Dim removedN As Integer = info.Lines.Count - nKept
                lblTotals.Text = nKept & If(nKept = 1, " product", " products") &
                                 If(removedN > 0 AndAlso (canDecide OrElse decided), " (" & removedN & " removed)", "") &
                                 "   " & ChrW(8226) & "   " & units.ToString("N0") & If(units = 1, " unit   ", " units   ") &
                                 ChrW(8226) & "   est. total " & Peso & value.ToString("N2")
            End Sub

        Dim body As New Panel With {.Location = New Point(0, head.Bottom), .Width = innerW, .BackColor = Theme.N0, .AutoScroll = True}
        Dim ry As Integer = 0
        For Each lnIt In info.Lines
            Dim ln As RequestLine = lnIt
            Dim dec As LineDecision = decisions(ln.PrItemId)
            Dim row As New Panel With {.Location = New Point(0, ry), .Size = New Size(innerW - 18, rowH), .BackColor = Theme.N0}
            TableStyle.AttachDivider(row)
            Dim struck As Boolean = (Not canDecide) AndAlso ln.IsRemoved
            Dim lblName As New Label With {
                .Text = ln.Name, .ForeColor = If(struck, Theme.N500, Theme.N900),
                .Font = If(struck, Theme.GetFont("Segoe UI Semibold", 10.0F, FontStyle.Strikeout), Theme.Semibold(10.0F)),
                .AutoSize = False, .AutoEllipsis = True, .Size = New Size(xStock - NUM_W - 20, 20),
                .Location = New Point(12, rowH \ 2 - 19), .BackColor = Theme.Clear, .UseMnemonic = False
            }
            Dim lblSub As New Label With {
                .Text = If(struck, "Removed by the admin" & If(ln.AdminNote = "", "", ":  " & ln.AdminNote), ln.Sku),
                .Font = Theme.FontSmall, .ForeColor = If(struck, Theme.Danger, Theme.N500),
                .AutoSize = False, .AutoEllipsis = True, .Size = New Size(xStock - NUM_W - 20, 18),
                .Location = New Point(12, rowH \ 2 + 2), .BackColor = Theme.Clear, .UseMnemonic = False
            }
            row.Controls.AddRange({lblName, lblSub})
            Dim low As Boolean = ln.ReorderLevel > 0 AndAlso ln.StockQty <= ln.ReorderLevel
            Dim addNum As Func(Of String, Integer, Color, Boolean, Label) =
                Function(text As String, rightEdge As Integer, clr As Color, bold As Boolean) As Label
                    Dim l As New Label With {
                        .Text = text, .Font = If(bold, Theme.Semibold(10.0F), Theme.FontBody),
                        .ForeColor = clr, .AutoSize = False, .Size = New Size(NUM_W, 20),
                        .TextAlign = ContentAlignment.MiddleRight,
                        .Location = New Point(rightEdge - NUM_W, (rowH - 20) \ 2), .BackColor = Theme.Clear
                    }
                    row.Controls.Add(l)
                    Return l
                End Function
            addNum(ln.StockQty.ToString("N0") & " / " & ln.ReorderLevel.ToString("N0"), xStock,
                   If(low, Theme.WarningText, Theme.N600), low)
            addNum(ln.Qty.ToString("N0"), xReq, If(struck, Theme.N500, Theme.N900), Not canDecide AndAlso Not decided)
            Dim lblVal As Label = addNum(Peso & (ln.UnitPrice * If(canDecide, dec.Qty, ln.EffectiveQty)).ToString("N2"),
                                         xVal, Theme.N600, False)

            If canDecide Then
                Dim numAppr As New NumericUpDown With {
                    .Minimum = 1, .Maximum = Math.Max(1, ln.Qty), .Value = Math.Max(1, ln.Qty),
                    .Font = Theme.FontBody, .BorderStyle = BorderStyle.None,
                    .BackColor = Theme.N0, .ForeColor = Theme.N900,
                    .Location = New Point(8, 8), .Width = 60, .TextAlign = HorizontalAlignment.Center
                }
                Dim fldAppr As Panel = DialogShell.FieldHost(numAppr, xAppr - 80, (rowH - Theme.ControlH) \ 2, 80)
                row.Controls.Add(fldAppr)
                Dim chkRemove As New AppCheckBox With {.Size = New Size(22, 24), .TabStop = False}
                chkRemove.Location = New Point(row.Width - 50, (rowH - 24) \ 2)
                row.Controls.Add(chkRemove)
                AddHandler numAppr.ValueChanged,
                    Sub()
                        dec.Qty = CInt(numAppr.Value)
                        lblVal.Text = Peso & (ln.UnitPrice * dec.Qty).ToString("N2")
                        refreshTotals()
                    End Sub
                AddHandler chkRemove.CheckedChanged,
                    Sub()
                        If chkRemove.Checked AndAlso dec.Keep Then
                            ' Optional note, shown to Procurement on the PR.
                            Dim note As String = AppModal.Prompt(
                                "Remove " & ln.Name & " from this PR?" & Environment.NewLine &
                                "Add a note for Procurement (optional).",
                                "Remove Line", "", "e.g. Enough stock on hand", "Remove")
                            If note Is Nothing Then
                                chkRemove.Checked = False
                                Return
                            End If
                            dec.Keep = False
                            dec.Note = note.Trim()
                        ElseIf Not chkRemove.Checked Then
                            dec.Keep = True
                            dec.Note = ""
                        End If
                        lblName.Font = If(dec.Keep, Theme.Semibold(10.0F), Theme.GetFont("Segoe UI Semibold", 10.0F, FontStyle.Strikeout))
                        lblName.ForeColor = If(dec.Keep, Theme.N900, Theme.N500)
                        lblSub.Text = If(dec.Keep, ln.Sku, "Removed" & If(dec.Note = "", "", ":  " & dec.Note))
                        lblSub.ForeColor = If(dec.Keep, Theme.N500, Theme.Danger)
                        numAppr.Enabled = dec.Keep
                        lblVal.Text = Peso & (ln.UnitPrice * If(dec.Keep, dec.Qty, 0)).ToString("N2")
                        refreshTotals()
                    End Sub
            ElseIf decided Then
                addNum(If(ln.IsRemoved, "removed",
                          If(ln.LineStatus = "Approved", ln.ApprovedQty.ToString("N0"), "-")),
                       xAppr,
                       If(ln.IsRemoved, Theme.Danger,
                          If(ln.LineStatus = "Approved" AndAlso ln.ApprovedQty < ln.Qty, Theme.WarningText, Theme.N900)),
                       True)
            End If
            body.Controls.Add(row)
            ry += rowH
        Next
        body.Height = Math.Min(If(canDecide, 300, 260), Math.Max(48, ry + 2))
        dlg.Body.Controls.Add(body)

        lblTotals.Location = New Point(0, body.Bottom + 8)
        refreshTotals()
        dlg.Body.Controls.Add(lblTotals)
        y = lblTotals.Bottom + Theme.S3

        ' ── Decision area ───────────────────────────────────────────────────
        Dim txtReason As AppTextBox = Nothing
        Dim lblErr As Label = Nothing
        If canDecide Then
            txtReason = New AppTextBox With {
                .Label = "Reason (required to reject, optional to approve)",
                .Location = New Point(0, y), .Width = innerW, .MaxLength = 255}
            dlg.Body.Controls.Add(txtReason)
            lblErr = New Label With {
                .Text = "", .Font = Theme.FontBody, .ForeColor = Theme.Danger,
                .AutoSize = False, .Size = New Size(innerW, 20),
                .Location = New Point(0, txtReason.Bottom + 2), .BackColor = Theme.Clear, .UseMnemonic = False
            }
            dlg.Body.Controls.Add(lblErr)
            y = lblErr.Bottom
        ElseIf info.Status = "Rejected" OrElse info.ReviewNote <> "" Then
            Dim decidedText As String = info.Status &
                If(info.ReviewedBy = "", "", " by " & info.ReviewedBy) &
                If(info.ReviewedAt.HasValue, " on " & info.ReviewedAt.Value.ToString("MMM d, yyyy"), "") &
                If(info.ReviewNote = "", "", ":  " & info.ReviewNote)
            Dim lblDecided As New Label With {
                .Text = decidedText, .Font = Theme.FontBody,
                .ForeColor = If(info.Status = "Rejected", Theme.Danger, Theme.N600),
                .AutoSize = False, .Size = New Size(innerW, 40),
                .Location = New Point(0, y), .BackColor = Theme.Clear, .UseMnemonic = False
            }
            dlg.Body.Controls.Add(lblDecided)
            y = lblDecided.Bottom
        Else
            y = lblTotals.Bottom
        End If

        ' ── Buttons ─────────────────────────────────────────────────────────
        dlg.AddButton(If(canDecide, "Cancel", "Close"), ButtonVariant.Secondary, DialogResult.Cancel)

        If canDecide Then
            Dim btnReject As AppButton = dlg.AddButton("Reject", ButtonVariant.Danger)
            Dim btnApprove As AppButton = dlg.AddButton("Approve", ButtonVariant.Primary)
            AddHandler btnApprove.Click,
                Sub()
                    Dim kept As Integer = decisions.Values.Where(Function(d) d.Keep).Count()
                    If kept = 0 Then
                        lblErr.Text = "Every line is removed. Use Reject (with a reason) to refuse the whole PR."
                        Return
                    End If
                    Dim isPart As Boolean = info.Lines.Any(Function(l) Not decisions(l.PrItemId).Keep OrElse decisions(l.PrItemId).Qty < l.Qty)
                    If AppModal.Show(If(isPart, "Approve part of ", "Approve ") & RequestNo(info.RequestId) & "?" & Environment.NewLine &
                                     If(isPart, kept & " of " & info.Lines.Count & " lines kept; removed lines stay on record." & Environment.NewLine, "") &
                                     "Procurement will then be able to quote and order it.",
                                     "Approve Request", MessageBoxButtons.YesNo,
                                     MessageBoxIcon.Question) <> DialogResult.Yes Then Return
                    If Decide(info, "Approved", txtReason.Text.Trim(), lblErr, decisions) Then
                        outcome = "Approved"
                        f.Close()
                    End If
                End Sub
            AddHandler btnReject.Click,
                Sub()
                    If txtReason.Text.Trim() = "" Then
                        lblErr.Text = "Say why it is rejected, so the requester knows what to change."
                        txtReason.Focus()
                        Return
                    End If
                    If AppModal.Show("Reject " & RequestNo(info.RequestId) & "?", "Reject Request",
                                     MessageBoxButtons.YesNo, MessageBoxIcon.Warning) <> DialogResult.Yes Then Return
                    If Decide(info, "Rejected", txtReason.Text.Trim(), lblErr, Nothing) Then
                        outcome = "Rejected"
                        f.Close()
                    End If
                End Sub
        End If

        dlg.Finish(y)
        ' Enter does not approve: a decision is always a click.
        f.AcceptButton = Nothing

        If txtReason IsNot Nothing Then
            Dim capReasonBox As AppTextBox = txtReason
            AddHandler f.Shown, Sub() capReasonBox.Focus()
        End If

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
        Return outcome
    End Function

    ' The admin's choice for one line while reviewing.
    Private Class LineDecision
        Public Keep As Boolean = True
        Public Qty As Integer
        Public Note As String = ""
    End Class

    ' Writes the decision in ONE transaction. Guarded on 'Pending' so an edit or
    ' removal by the requester in the meantime is never overwritten by a stale
    ' review; the lines are re-checked too (an edit replaces them).
    '   Approved: kept lines -> Approved with their approved_qty, removed
    '             lines -> Removed with the admin's note (rows are kept).
    '   Rejected: the whole PR; lines stay as they were.
    Private Function Decide(info As RequestInfo, newStatus As String, reason As String, lblErr As Label,
                            decisions As Dictionary(Of Integer, LineDecision)) As Boolean
        If Not Permissions.Require(Permissions.ApproveRequests, "approve or reject purchase requests") Then Return False
        Dim isApprove As Boolean = (newStatus = "Approved")
        Dim keptN As Integer = info.Lines.Count
        Dim partialApproval As Boolean = False
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Dim withNote As Boolean = HasReviewNote(conn)
                Dim withLines As Boolean = PrLines.Has(conn)
                Using tx = conn.BeginTransaction()
                    Dim n As Integer
                    Using cmd As New MySqlCommand(
                        "UPDATE purchase_requests SET status = @st, reviewed_by = @uid, reviewed_at = NOW()" &
                        If(withNote, ", review_note = @note", "") & " " &
                        "WHERE request_id = @id AND status = 'Pending'" & StockRequests.PrOnly(conn, "purchase_requests", tx), conn, tx)
                        cmd.Parameters.AddWithValue("@st", newStatus)
                        cmd.Parameters.AddWithValue("@uid", If(Session.CurrentUserId = 0, CObj(DBNull.Value), CObj(Session.CurrentUserId)))
                        cmd.Parameters.AddWithValue("@id", info.RequestId)
                        If withNote Then cmd.Parameters.AddWithValue("@note", If(reason = "", CObj(DBNull.Value), CObj(reason)))
                        n = cmd.ExecuteNonQuery()
                    End Using
                    If n = 0 Then
                        tx.Rollback()
                        lblErr.Text = "This request was changed or removed a moment ago. Close and open it again."
                        Return False
                    End If

                    If isApprove AndAlso withLines AndAlso decisions IsNot Nothing Then
                        keptN = decisions.Values.Where(Function(d) d.Keep).Count()
                        If keptN = 0 Then
                            tx.Rollback()
                            lblErr.Text = "Every line is removed. Use Reject (with a reason) to refuse the whole PR."
                            Return False
                        End If
                        Dim onFile As Integer
                        Using cmd As New MySqlCommand(
                            "SELECT COUNT(*) FROM purchase_request_items WHERE request_id = @id", conn, tx)
                            cmd.Parameters.AddWithValue("@id", info.RequestId)
                            onFile = Convert.ToInt32(cmd.ExecuteScalar())
                        End Using
                        Dim written As Integer = 0
                        For Each ln In info.Lines
                            Dim d As LineDecision = decisions(ln.PrItemId)
                            Dim q As Integer = Math.Max(1, Math.Min(d.Qty, ln.Qty))
                            If Not d.Keep OrElse q < ln.Qty Then partialApproval = True
                            Using cmd As New MySqlCommand(
                                "UPDATE purchase_request_items SET line_status = @ls, approved_qty = @aq, admin_note = @an " &
                                "WHERE pr_item_id = @pid AND request_id = @rid", conn, tx)
                                cmd.Parameters.AddWithValue("@ls", If(d.Keep, "Approved", "Removed"))
                                cmd.Parameters.AddWithValue("@aq", If(d.Keep, CObj(q), CObj(DBNull.Value)))
                                cmd.Parameters.AddWithValue("@an", If(d.Note = "", CObj(DBNull.Value), CObj(Left(d.Note, 255))))
                                cmd.Parameters.AddWithValue("@pid", ln.PrItemId)
                                cmd.Parameters.AddWithValue("@rid", info.RequestId)
                                written += cmd.ExecuteNonQuery()
                            End Using
                        Next
                        If written <> info.Lines.Count OrElse onFile <> info.Lines.Count Then
                            tx.Rollback()
                            lblErr.Text = "The requester changed this PR a moment ago. Close and open it again."
                            Return False
                        End If
                    ElseIf isApprove AndAlso withLines Then
                        ' No per-line choice made (should not happen): approve every line in full.
                        Using cmd As New MySqlCommand(
                            "UPDATE purchase_request_items SET line_status = 'Approved', approved_qty = qty_requested " &
                            "WHERE request_id = @rid", conn, tx)
                            cmd.Parameters.AddWithValue("@rid", info.RequestId)
                            cmd.ExecuteNonQuery()
                        End Using
                    End If
                    tx.Commit()
                End Using
            End Using
            ActivityLog.Record(If(isApprove, "REQUEST_APPROVE", "REQUEST_REJECT"),
                               "purchase_request", info.RequestId,
                               Left(RequestNo(info.RequestId) & ", " &
                               If(isApprove AndAlso partialApproval,
                                  "partially: " & keptN & " of " & info.Lines.Count & " lines",
                                  info.Lines.Count & If(info.Lines.Count = 1, " product", " products")) &
                               If(reason = "", "", " - " & reason), 255))
            StockRequests.NotifyRequester(info.RequestId,
                If(Not isApprove, "rejected by the admin", If(partialApproval, "partially approved by the admin", "approved by the admin")),
                If(Not isApprove, "Reason: " & reason,
                   If(partialApproval, keptN & " of " & info.Lines.Count & " lines were approved; open the PR to see what changed. ", "") &
                   "It can now be quoted and ordered." & If(reason = "", "", " Note: " & reason)),
                "Procurement > Purchase Requests")
            Return True
        Catch ex As Exception
            lblErr.Text = "Could not save: " & ErrorLog.ForUser(ex)
            Return False
        End Try
    End Function

    ' =========================================================================
    '  CHROME
    ' =========================================================================
    ''' <summary>A request's status in words for its kind.</summary>
    Public Function StatusText(requestType As String, status As String) As String
        If requestType = StockRequests.TypeStock Then
            Select Case status
                Case "Pending" : Return "Waiting for Procurement"
                Case "Converted" : Return "Converted to PR"
            End Select
            Return status
        End If
        Return If(status = "Converted", "Ordered", status)
    End Function

    Public Function BadgeColors(status As String) As (fore As Color, back As Color)
        Select Case status
            Case "Approved", "Converted" : Return (Theme.Forest, Theme.Brand100)
            Case "Pending" : Return (Theme.WarningText, Theme.WarningBg)
            Case "Quoted" : Return (Theme.InfoText, Theme.InfoBg)
            Case "Rejected" : Return (Theme.DangerText, Theme.DangerBg)
            Case Else : Return (Theme.SubText, Theme.N100)
        End Select
    End Function

End Module
