Imports System.Drawing
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  MyRequestsModal — the requester's own purchase requests.
'
'  Opened from Inventory > Low Stock Alerts > My Requests. Lists every request
'  the signed-in user sent, newest first, with its status. Inventory's are
'  Stock Requests (they go to Procurement, StockRequests.vb):
'
'    Pending    waiting for Procurement. Edit (PurchaseRequestModal.Edit) and
'               Remove are offered, and ONLY then: once Procurement converts
'               or rejects it, it is locked.
'    Converted  Procurement made a PR from it; that PR's own status (waiting
'               for the admin, approved, ordered ...) is shown under the row.
'    Rejected   Procurement's reason is shown under the row.
'
'  Older requests sent before Stock Requests existed are PRs and keep their
'  PR statuses (Approved, Quoted, Ordered, Rejected by the admin).
'
'  Remove goes through the Recycle Bin (Archive.Capture) like every delete.
'  Returns True when anything was changed, so the caller can reload.
' =============================================================================
Public Module MyRequestsModal

    Private Const CARD_W As Integer = 860
    Private Const LIST_H As Integer = 440
    Private Const ROW_H As Integer = 74
    Private Const MAX_ROWS As Integer = 100

    Private Class MyRow
        Public RequestId As Integer
        Public CreatedAt As DateTime
        Public Status As String = ""
        Public RequestType As String = StockRequests.TypePr
        Public LinkedPrs As String = ""
        Public ReviewNote As String = ""
        Public ItemCount As Integer
        Public Units As Integer
        Public Summary As String = ""
    End Class

    Public Function Show() As Boolean
        Dim changed As Boolean = False
        Dim dlg As New DialogShell("My Purchase Requests", CARD_W, Tone.Brand, Icons.Checklist,
                                   "Requests you sent. While a request is still waiting you can edit it or remove it.")
        Dim f As Form = dlg.Form
        Dim innerW As Integer = dlg.BodyWidth

        Dim host As New Panel With {
            .Location = New Point(0, 0),
            .Size = New Size(innerW, LIST_H),
            .BackColor = Theme.N0, .AutoScroll = True
        }
        dlg.Body.Controls.Add(host)

        Dim render As Action = Nothing
        render =
            Sub()
                host.SuspendLayout()
                For Each c As Control In host.Controls.Cast(Of Control).ToList()
                    c.Dispose()
                Next
                host.Controls.Clear()

                Dim rows As List(Of MyRow)
                Try
                    rows = LoadMine()
                Catch ex As Exception
                    host.Controls.Add(New Label With {
                        .Text = "Could not load your requests: " & ErrorLog.ForUser(ex),
                        .Font = Theme.FontBody, .ForeColor = Theme.Danger,
                        .AutoSize = True, .Location = New Point(8, 16), .UseMnemonic = False
                    })
                    host.ResumeLayout()
                    Return
                End Try

                If rows.Count = 0 Then
                    Dim es As EmptyState = EmptyState.Create("You have not sent any purchase requests yet",
                                                             "Use + New Request on Low Stock Alerts to send one.", Icons.Checklist)
                    es.Dock = DockStyle.Fill
                    host.Controls.Add(es)
                    host.ResumeLayout()
                    Return
                End If

                Dim y As Integer = 0
                For Each r In rows
                    Dim rowH As Integer = If(ExtraLine(r) <> "", ROW_H + 18, ROW_H)
                    Dim row As Panel = BuildRow(r, innerW - 20, rowH,
                        Sub()
                            If PurchaseRequestModal.Edit(r.RequestId) Then
                                changed = True
                                render()
                            End If
                        End Sub,
                        Sub()
                            If RemoveRequest(r) Then
                                changed = True
                                render()
                            End If
                        End Sub)
                    row.Location = New Point(0, y)
                    host.Controls.Add(row)
                    y += rowH
                Next
                host.ResumeLayout()
            End Sub

        dlg.AddButton("Close", ButtonVariant.Secondary, DialogResult.Cancel)
        dlg.Finish(LIST_H)

        render()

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
        Return changed
    End Function

    ' ── One request row ──────────────────────────────────────────────────────
    Private Function BuildRow(r As MyRow, w As Integer, h As Integer,
                              onEdit As Action, onRemove As Action) As Panel
        Dim row As New Panel With {.Size = New Size(w, h), .BackColor = Theme.N0}
        TableStyle.AttachDivider(row)

        row.Controls.Add(New Label With {
            .Text = RequestReviewModal.RequestNo(r.RequestId), .Font = Theme.Semibold(11.0F),
            .ForeColor = Theme.N900, .AutoSize = True, .Location = New Point(8, 14), .BackColor = Theme.Clear
        })
        row.Controls.Add(New Label With {
            .Text = r.CreatedAt.ToString("MMM d, yyyy  h:mm tt"), .Font = Theme.FontSmall,
            .ForeColor = Theme.N500, .AutoSize = True, .Location = New Point(8, 38), .BackColor = Theme.Clear
        })

        Dim midX As Integer = 170
        Dim actionsW As Integer = If(r.Status = "Pending", 170, 0)
        Dim badgeX As Integer = w - actionsW - 120
        row.Controls.Add(New Label With {
            .Text = r.ItemCount & If(r.ItemCount = 1, " product", " products") & "   " & ChrW(8226) & "   " &
                    r.Units.ToString("N0") & If(r.Units = 1, " unit", " units"),
            .Font = Theme.Semibold(10.0F), .ForeColor = Theme.N900,
            .AutoSize = True, .Location = New Point(midX, 14), .BackColor = Theme.Clear
        })
        row.Controls.Add(New Label With {
            .Text = r.Summary, .Font = Theme.FontSmall, .ForeColor = Theme.N600,
            .AutoSize = False, .AutoEllipsis = True, .Size = New Size(badgeX - midX - 16, 18),
            .Location = New Point(midX, 38), .BackColor = Theme.Clear, .UseMnemonic = False
        })
        Dim extra As String = ExtraLine(r)
        If extra <> "" Then
            row.Controls.Add(New Label With {
                .Text = extra, .Font = Theme.GetFont("Segoe UI", 9.0F, FontStyle.Italic),
                .ForeColor = If(r.Status = "Rejected", Theme.Danger, Theme.N600), .AutoSize = False, .AutoEllipsis = True,
                .Size = New Size(w - midX - 16, 18), .Location = New Point(midX, 58),
                .BackColor = Theme.Clear, .UseMnemonic = False
            })
        End If

        Dim badge As New StatusBadge With {
            .Text = If(r.Status = "Pending" AndAlso r.RequestType <> StockRequests.TypeStock, "Waiting for approval",
                       RequestReviewModal.StatusText(r.RequestType, r.Status))}
        badge.BadgeTone = StatusBadge.ToneFor(r.Status)
        badge.Pulse = StatusBadge.IsLive(r.Status)
        row.Controls.Add(badge)
        badge.Location = New Point(Math.Max(midX + 200, Math.Min(If(r.Status = "Pending", badgeX - 50, badgeX),
                                                             w - actionsW - badge.Width - 8)), 24)

        If r.Status = "Pending" Then
            Dim btnEdit As AppButton = AppButton.Create("Edit", ButtonVariant.Ghost, Icons.Edit, Nothing, AppButtonSize.Sm)
            Dim btnRemove As AppButton = AppButton.Create("Remove", ButtonVariant.DangerGhost, Icons.Delete, Nothing, AppButtonSize.Sm)
            btnRemove.Location = New Point(w - btnRemove.Width - 4, (ROW_H - btnRemove.Height) \ 2)
            btnEdit.Location = New Point(btnRemove.Left - btnEdit.Width - 4, btnRemove.Top)
            AddHandler btnEdit.Click, Sub() onEdit()
            AddHandler btnRemove.Click, Sub() onRemove()
            row.Controls.AddRange({btnEdit, btnRemove})
        End If
        Return row
    End Function

    ' ── Data ─────────────────────────────────────────────────────────────────
    ' The line under a row: the reason for a rejection, or what became of a
    ' converted Stock Request (its PR and that PR's status).
    Private Function ExtraLine(r As MyRow) As String
        If r.Status = "Rejected" AndAlso r.ReviewNote <> "" Then Return "Reason: " & r.ReviewNote
        If r.RequestType = StockRequests.TypeStock AndAlso r.LinkedPrs <> "" Then
            Return "Procurement's purchase request: " & r.LinkedPrs.Replace(" Pending", " waiting for the admin")
        End If
        Return ""
    End Function

    ' "Paint A x5", "Paint B x3 of 5" (approved less), "Paint C x2 (removed: note)".
    Private Function LineSummarySql(conn As MySqlConnection) As String
        If Not PrLines.Has(conn) Then Return "CONCAT(p.name, ' x', pri.qty_requested)"
        Return "CASE pri.line_status " &
               "WHEN 'Removed' THEN CONCAT(p.name, ' x', pri.qty_requested, ' (removed', " &
               "     IF(COALESCE(pri.admin_note,'') = '', '', CONCAT(': ', pri.admin_note)), ')') " &
               "WHEN 'Approved' THEN IF(COALESCE(pri.approved_qty, pri.qty_requested) < pri.qty_requested, " &
               "     CONCAT(p.name, ' x', pri.approved_qty, ' of ', pri.qty_requested), CONCAT(p.name, ' x', pri.qty_requested)) " &
               "ELSE CONCAT(p.name, ' x', pri.qty_requested) END"
    End Function

    Private Function LoadMine() As List(Of MyRow)
        Dim result As New List(Of MyRow)
        Using conn = Db.GetConnection()
            conn.Open()
            Dim withNote As Boolean = RequestReviewModal.HasReviewNote(conn)
            Using cmd As New MySqlCommand(
                "SELECT pr.request_id, pr.created_at, pr.status, " &
                StockRequests.TypeSql(conn, "pr") & " AS request_type, " &
                "COALESCE(" & StockRequests.LinkedPrsSql(conn, "pr") & ", '') AS linked_prs, " &
                If(withNote, "COALESCE(pr.review_note,'')", "''") & " AS review_note, " &
                "(SELECT COUNT(*) FROM purchase_request_items pri WHERE pri.request_id = pr.request_id) AS n_items, " &
                "(SELECT COALESCE(SUM(" & PrLines.EffectiveQtySql(conn) & "),0) FROM purchase_request_items pri " &
                " WHERE pri.request_id = pr.request_id) AS n_units, " &
                "(SELECT GROUP_CONCAT(" & LineSummarySql(conn) & " " &
                "        ORDER BY pri.pr_item_id SEPARATOR ',  ') " &
                " FROM purchase_request_items pri JOIN products p ON p.product_id = pri.product_id " &
                " WHERE pri.request_id = pr.request_id) AS summary " &
                "FROM purchase_requests pr WHERE pr.requested_by = @uid " &
                "ORDER BY pr.created_at DESC, pr.request_id DESC LIMIT " & MAX_ROWS, conn)
                cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                Using rdr = cmd.ExecuteReader()
                    While rdr.Read()
                        result.Add(New MyRow With {
                            .RequestId = Convert.ToInt32(rdr("request_id")),
                            .CreatedAt = Convert.ToDateTime(rdr("created_at")),
                            .Status = rdr("status").ToString(),
                            .RequestType = rdr("request_type").ToString(),
                            .LinkedPrs = rdr("linked_prs").ToString(),
                            .ReviewNote = rdr("review_note").ToString(),
                            .ItemCount = Convert.ToInt32(rdr("n_items")),
                            .Units = Convert.ToInt32(rdr("n_units")),
                            .Summary = If(IsDBNull(rdr("summary")), "", rdr("summary").ToString())
                        })
                    End While
                End Using
            End Using
        End Using
        Return result
    End Function

    ' Removes a still-Pending request. Re-checked under a row lock, and copied
    ' to the Recycle Bin inside the same transaction as the delete.
    Private Function RemoveRequest(r As MyRow) As Boolean
        Return RemoveRequest(r.RequestId, r.ItemCount)
    End Function

    ' Also used by Procurement > Purchase Requests for the user's own requests.
    Public Function RemoveRequest(requestId As Integer, itemCount As Integer) As Boolean
        If AppModal.Show("Remove " & RequestReviewModal.RequestNo(requestId) & "?" & Environment.NewLine &
                         itemCount & If(itemCount = 1, " product", " products") &
                         " will no longer be requested." & Environment.NewLine &
                         "The admin can still restore it from the Recycle Bin.",
                         "Remove Request", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) <> DialogResult.Yes Then
            Return False
        End If
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using tx = conn.BeginTransaction()
                    Dim status As String = ""
                    Dim owner As Integer = 0
                    Using cmd As New MySqlCommand(
                        "SELECT status, requested_by FROM purchase_requests WHERE request_id = @id FOR UPDATE", conn, tx)
                        cmd.Parameters.AddWithValue("@id", requestId)
                        Using rdr = cmd.ExecuteReader()
                            If rdr.Read() Then
                                status = rdr("status").ToString()
                                owner = Convert.ToInt32(rdr("requested_by"))
                            End If
                        End Using
                    End Using
                    If status <> "Pending" OrElse owner <> Session.CurrentUserId Then
                        tx.Rollback()
                        AppModal.Show(If(status = "", "This request was already removed.",
                                         "This request is no longer waiting (it is " & status.ToLower() &
                                         ") and can no longer be removed."),
                                      "Not Removed", MessageBoxButtons.OK, MessageBoxIcon.Information)
                        Return True    ' the list is stale either way; reload it
                    End If

                    ' A PR made from Stock Requests hands them back to
                    ' Procurement's queue; its links go to the Recycle Bin with
                    ' it, so a restore converts them again.
                    Dim hasLinks As Boolean = StockRequests.HasLinkTable(conn, tx)
                    If hasLinks Then StockRequests.ReleaseSources(conn, tx, requestId)
                    Archive.Capture(conn, tx, "purchase_requests", "request_id", requestId,
                                    RequestReviewModal.RequestNo(requestId) & " (" & itemCount &
                                    If(itemCount = 1, " product)", " products)"),
                                    children:=If(hasLinks,
                                                 {("purchase_request_items", "request_id"), ("pr_source_requests", "pr_id")},
                                                 {("purchase_request_items", "request_id")}))
                    Using cmd As New MySqlCommand(
                        "DELETE FROM purchase_requests WHERE request_id = @id AND status = 'Pending'", conn, tx)
                        cmd.Parameters.AddWithValue("@id", requestId)
                        cmd.ExecuteNonQuery()
                    End Using
                    tx.Commit()
                End Using
            End Using
            ActivityLog.Record("REQUEST_REMOVE", "purchase_request", requestId,
                               RequestReviewModal.RequestNo(requestId) & ", " & itemCount &
                               If(itemCount = 1, " product", " products"))
            Return True
        Catch ex As Exception
            AppModal.Show("Could not remove the request:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return False
        End Try
    End Function

End Module
