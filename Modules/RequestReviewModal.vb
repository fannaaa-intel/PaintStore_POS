Imports System.Drawing
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  RequestReviewModal — the admin approves or rejects a purchase request.
'
'  THE FLOW (owner's decision, Sept 2026)
'    Inventory sends a request         -> 'Pending'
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
        Public Lines As New List(Of RequestLine)

        Public ReadOnly Property TotalUnits As Integer
            Get
                Return Lines.Sum(Function(l) l.Qty)
            End Get
        End Property

        Public ReadOnly Property EstValue As Decimal
            Get
                Return Lines.Sum(Function(l) l.UnitPrice * l.Qty)
            End Get
        End Property
    End Class

    Public Class RequestLine
        Public ProductId As Integer
        Public Name As String = ""
        Public Sku As String = ""
        Public Qty As Integer
        Public StockQty As Integer
        Public ReorderLevel As Integer
        Public UnitPrice As Decimal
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
                            .ReviewNote = rdr("review_note").ToString()
                        }
                    End If
                End Using
            End Using
            If info Is Nothing Then Return Nothing

            Using cmd As New MySqlCommand(
                "SELECT pri.product_id, p.name, p.sku, pri.qty_requested, p.stock_qty, " &
                "COALESCE(p.reorder_level,0) AS reorder_level, " & EstPriceSql(withPrice) & " AS unit_price " &
                "FROM purchase_request_items pri JOIN products p ON p.product_id = pri.product_id " &
                "WHERE pri.request_id = @id ORDER BY pri.pr_item_id", conn)
                cmd.Parameters.AddWithValue("@id", requestId)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        info.Lines.Add(New RequestLine With {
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
        Dim canDecide As Boolean = (info.Status = "Pending") AndAlso
            String.Equals(Session.CurrentRole, "Admin", StringComparison.OrdinalIgnoreCase)
        Dim outcome As String = Nothing

        Dim dlg As New DialogShell(If(canDecide, "Review Purchase Request", "Purchase Request") & "  " & RequestNo(info.RequestId),
                                   CARD_W, Tone.Brand, Icons.Checklist,
                                   "Requested by " & info.RequestedBy & "   " & ChrW(8226) & "   " &
                                   info.CreatedAt.ToString("MMM d, yyyy  h:mm tt"))
        Dim f As Form = dlg.Form
        Dim innerW As Integer = dlg.BodyWidth

        ' Status badge at the top right of the header.
        Dim badge As New StatusBadge With {.Text = info.Status}
        badge.Location = New Point(CARD_W - ModalFrame.Pad - badge.Width, ModalFrame.Pad + 7)
        f.Controls.Add(badge)
        badge.BringToFront()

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

        ' ── Items table ─────────────────────────────────────────────────────
        Dim xStock As Integer = CInt(innerW * 0.5)
        Dim xQty As Integer = CInt(innerW * 0.68)
        Dim xVal As Integer = innerW - 12
        Const NUM_W As Integer = 110

        Dim head As New Panel With {.Location = New Point(0, y), .Size = New Size(innerW, Theme.HeaderRowH)}
        TableStyle.StyleHeader(head)
        Dim addHead As Action(Of String, Integer, Boolean) =
            Sub(text As String, x As Integer, rightAlign As Boolean)
                Dim l As Label = TableStyle.HeaderLabel(text, If(rightAlign, ContentAlignment.MiddleRight, ContentAlignment.MiddleLeft))
                l.Size = New Size(If(rightAlign, NUM_W + 40, 300), Theme.HeaderRowH)
                l.Location = New Point(If(rightAlign, x - NUM_W - 40, x), 0)
                head.Controls.Add(l)
            End Sub
        addHead("Product  (" & info.Lines.Count & ")", 12, False)
        addHead("Stock / Restock", xStock + NUM_W \ 2, True)
        addHead("Qty Requested", xQty + NUM_W \ 2, True)
        addHead("Est. Total", xVal, True)
        dlg.Body.Controls.Add(head)

        Dim body As New Panel With {.Location = New Point(0, head.Bottom), .Width = innerW, .BackColor = Theme.N0, .AutoScroll = True}
        Dim ry As Integer = 0
        For Each ln In info.Lines
            Dim row As New Panel With {.Location = New Point(0, ry), .Size = New Size(innerW - 18, 48), .BackColor = Theme.N0}
            TableStyle.AttachDivider(row)
            row.Controls.Add(New Label With {
                .Text = ln.Name, .Font = Theme.Semibold(10.0F), .ForeColor = Theme.N900,
                .AutoSize = False, .AutoEllipsis = True, .Size = New Size(xStock - NUM_W \ 2 - 20, 20),
                .Location = New Point(12, 5), .BackColor = Theme.Clear, .UseMnemonic = False
            })
            row.Controls.Add(New Label With {
                .Text = ln.Sku, .Font = Theme.FontSmall, .ForeColor = Theme.N500,
                .AutoSize = True, .Location = New Point(12, 26), .BackColor = Theme.Clear, .UseMnemonic = False
            })
            Dim low As Boolean = ln.ReorderLevel > 0 AndAlso ln.StockQty <= ln.ReorderLevel
            Dim addNum As Action(Of String, Integer, Color, Boolean) =
                Sub(text As String, rightEdge As Integer, clr As Color, bold As Boolean)
                    row.Controls.Add(New Label With {
                        .Text = text, .Font = If(bold, Theme.Semibold(10.0F), Theme.FontBody),
                        .ForeColor = clr, .AutoSize = False, .Size = New Size(NUM_W, 20),
                        .TextAlign = ContentAlignment.MiddleRight,
                        .Location = New Point(rightEdge - NUM_W, 14), .BackColor = Theme.Clear
                    })
                End Sub
            addNum(ln.StockQty.ToString("N0") & " / " & ln.ReorderLevel.ToString("N0"), xStock + NUM_W \ 2,
                   If(low, Theme.WarningText, Theme.N600), low)
            addNum(ln.Qty.ToString("N0"), xQty + NUM_W \ 2, Theme.N900, True)
            addNum(Peso & (ln.UnitPrice * ln.Qty).ToString("N2"), xVal - 18, Theme.N600, False)
            body.Controls.Add(row)
            ry += 48
        Next
        body.Height = Math.Min(260, Math.Max(48, ry + 2))
        dlg.Body.Controls.Add(body)

        Dim lblTotals As New Label With {
            .Text = info.Lines.Count & If(info.Lines.Count = 1, " product", " products") & "   " & ChrW(8226) & "   " &
                    info.TotalUnits.ToString("N0") & If(info.TotalUnits = 1, " unit   ", " units   ") & ChrW(8226) & "   est. total " & Peso & info.EstValue.ToString("N2"),
            .Font = Theme.Semibold(10.0F), .ForeColor = Theme.N900,
            .AutoSize = False, .Size = New Size(innerW, 22), .TextAlign = ContentAlignment.MiddleRight,
            .Location = New Point(0, body.Bottom + 8), .BackColor = Theme.Clear
        }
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
            Dim decided As String = info.Status &
                If(info.ReviewedBy = "", "", " by " & info.ReviewedBy) &
                If(info.ReviewedAt.HasValue, " on " & info.ReviewedAt.Value.ToString("MMM d, yyyy"), "") &
                If(info.ReviewNote = "", "", ":  " & info.ReviewNote)
            Dim lblDecided As New Label With {
                .Text = decided, .Font = Theme.FontBody,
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
                    If AppModal.Show("Approve " & RequestNo(info.RequestId) & "?" & Environment.NewLine &
                                     "Procurement will then be able to quote and order it.",
                                     "Approve Request", MessageBoxButtons.YesNo,
                                     MessageBoxIcon.Question) <> DialogResult.Yes Then Return
                    If Decide(info, "Approved", txtReason.Text.Trim(), lblErr) Then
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
                    If Decide(info, "Rejected", txtReason.Text.Trim(), lblErr) Then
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

    ' Writes the decision. Guarded on 'Pending' so an edit or removal by the
    ' requester in the meantime is never overwritten by a stale review.
    Private Function Decide(info As RequestInfo, newStatus As String, reason As String, lblErr As Label) As Boolean
        If Not Permissions.Require(Permissions.ApproveRequests, "approve or reject purchase requests") Then Return False
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Dim withNote As Boolean = HasReviewNote(conn)
                Dim n As Integer
                Using cmd As New MySqlCommand(
                    "UPDATE purchase_requests SET status = @st, reviewed_by = @uid, reviewed_at = NOW()" &
                    If(withNote, ", review_note = @note", "") & " " &
                    "WHERE request_id = @id AND status = 'Pending'", conn)
                    cmd.Parameters.AddWithValue("@st", newStatus)
                    cmd.Parameters.AddWithValue("@uid", If(Session.CurrentUserId = 0, CObj(DBNull.Value), CObj(Session.CurrentUserId)))
                    cmd.Parameters.AddWithValue("@id", info.RequestId)
                    If withNote Then cmd.Parameters.AddWithValue("@note", If(reason = "", CObj(DBNull.Value), CObj(reason)))
                    n = cmd.ExecuteNonQuery()
                End Using
                If n = 0 Then
                    lblErr.Text = "This request was changed or removed a moment ago. Close and open it again."
                    Return False
                End If
            End Using
            ActivityLog.Record(If(newStatus = "Approved", "REQUEST_APPROVE", "REQUEST_REJECT"),
                               "purchase_request", info.RequestId,
                               RequestNo(info.RequestId) & ", " & info.Lines.Count &
                               If(info.Lines.Count = 1, " product", " products") &
                               If(reason = "", "", " - " & reason))
            Return True
        Catch ex As Exception
            lblErr.Text = "Could not save: " & ErrorLog.ForUser(ex)
            Return False
        End Try
    End Function

    ' =========================================================================
    '  CHROME
    ' =========================================================================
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
