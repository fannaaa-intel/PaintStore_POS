Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

' =============================================================================
'  ProcurementIssuesPanelBuilder  —  Procurement ▸ Delivery Issues
'
'  Defective and missing units Inventory recorded at Receive Goods, for
'  Procurement to settle with the supplier (DeliveryIssues.vb has the rules):
'
'    Returned to Supplier  the defective units went back; replacements due
'    Replaced              replacements arrived (Inventory receives them
'                          against the same PO line, as a normal delivery)
'    Credited              supplier credit/refund, no replacement: the units
'                          are no longer owed and the PO can close
'    Closed                nothing more to do
'
'  A note is required for every update. "Needs action" lists Open and
'  Returned to Supplier issues; "All" shows the history too. A row click
'  opens the PO details.
' =============================================================================
Public Class ProcurementIssuesPanelBuilder

    Private Const SIDE_PAD As Integer = 24
    Private Shared ReadOnly ROW_H As Integer = Theme.Dense(64, 56)

    ' Column x positions as a share of the row width.
    Private Const X_PO As Single = 0.12F
    Private Const X_PRODUCT As Single = 0.27F
    Private Const X_ISSUE As Single = 0.44F
    Private Const X_BY As Single = 0.66F
    Private Const X_STATUS As Single = 0.77F
    Private Const X_ACTION As Single = 0.9F

    Private Shared _container As Panel
    Private Shared _scrollHost As Panel
    Private Shared _unresolvedOnly As Boolean = True
    Private Shared _rows As New List(Of DeliveryIssues.Issue)
    Private Shared _loadError As String = ""

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadIssues(container As Panel)
        _container = container
        _unresolvedOnly = True
        LoadData()
        Render()
    End Sub

    Private Shared Sub LoadData()
        _loadError = ""
        Try
            _rows = DeliveryIssues.List(_unresolvedOnly)
        Catch ex As Exception
            _rows = New List(Of DeliveryIssues.Issue)
            _loadError = ErrorLog.ForUser(ex)
        End Try
    End Sub

    Private Shared Sub Reload()
        LoadData()
        PopulateRows()
        Dim frm = TryCast(_container?.FindForm(), PROCUREMENT_STAFF)
        If frm IsNot Nothing Then frm.RefreshIssueBadge()
    End Sub

    ' =========================================================================
    '  RENDER
    ' =========================================================================
    Private Shared Sub Render()
        _container.SuspendLayout()
        _container.Controls.Clear()
        _container.BackColor = Theme.PageBg

        ' ── Top: filter + intro ─────────────────────────────────────────────
        Dim top As New Panel With {.Height = PageKit.ActionRowH, .Dock = DockStyle.Top, .BackColor = Theme.Clear}
        Dim tabs As New FilterTabs({"Needs action", "All"}, If(_unresolvedOnly, 0, 1))
        tabs.Size = New Size(tabs.NeededWidth, Theme.ButtonSmH)
        tabs.Location = New Point(SIDE_PAD, (PageKit.ActionRowH - tabs.Height) \ 2)
        AddHandler tabs.SelectedChanged,
            Sub(s, i)
                _unresolvedOnly = (i = 0)
                Reload()
            End Sub
        Dim intro As Label = PageKit.IntroLabel(
            "Problems Inventory recorded when receiving. Settle each with the supplier and note what was agreed.")
        intro.Location = New Point(tabs.Right + Theme.S4, (PageKit.ActionRowH - intro.PreferredHeight) \ 2)
        top.Controls.AddRange({tabs, intro})

        ' ── Table card ──────────────────────────────────────────────────────
        Dim wrapper As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.PageBg}
        Dim listArea As New BufferedPanel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.PageBg, .Padding = New Padding(PanelRenderer.ContentInset)
        }
        AddHandler listArea.Paint, Sub(s, e) PanelRenderer.Draw(CType(s, Panel), e, True)
        _scrollHost = New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .AutoScroll = True}
        Dim colHdr As Panel = BuildColHeader()
        colHdr.Dock = DockStyle.Top
        ' Rounded top corners that follow the card border (a square band hid them).
        PanelRenderer.RoundTopBand(colHdr)
        listArea.Controls.Add(colHdr)
        listArea.Controls.Add(_scrollHost)
        _scrollHost.BringToFront()

        wrapper.Controls.Add(listArea)
        wrapper.Controls.Add(New Panel With {.Dock = DockStyle.Bottom, .Height = 16, .BackColor = Theme.PageBg})
        wrapper.Controls.Add(New Panel With {.Dock = DockStyle.Left, .Width = SIDE_PAD, .BackColor = Theme.PageBg})
        wrapper.Controls.Add(New Panel With {.Dock = DockStyle.Right, .Width = SIDE_PAD, .BackColor = Theme.PageBg})

        _container.Controls.Add(wrapper)
        _container.Controls.Add(top)
        _container.ResumeLayout()

        AddHandler _scrollHost.Resize,
            Sub()
                Dim w As Integer = _scrollHost.ClientSize.Width - 4
                For Each c As Control In _scrollHost.Controls
                    c.Width = w
                Next
            End Sub
        PopulateRows()
    End Sub

    Private Shared Function BuildColHeader() As Panel
        Dim hdr As New Panel With {.Height = Theme.HeaderRowH, .BackColor = Theme.N100}
        Dim labels As Label() = {
            PageKit.ColLabel("DATE"), PageKit.ColLabel("PO / SUPPLIER"), PageKit.ColLabel("PRODUCT"),
            PageKit.ColLabel("PROBLEM"), PageKit.ColLabel("RECORDED BY"), PageKit.ColLabel("STATUS"),
            PageKit.ColLabel("ACTION")}
        hdr.Controls.AddRange(labels)
        AddHandler hdr.Resize,
            Sub()
                Dim w = hdr.Width
                labels(0).Left = 24
                labels(1).Left = CInt(w * X_PO)
                labels(2).Left = CInt(w * X_PRODUCT)
                labels(3).Left = CInt(w * X_ISSUE)
                labels(4).Left = CInt(w * X_BY)
                labels(5).Left = CInt(w * X_STATUS)
                labels(6).Left = CInt(w * X_ACTION)
            End Sub
        Return hdr
    End Function

    Private Shared Sub PopulateRows()
        If _scrollHost Is Nothing OrElse _scrollHost.IsDisposed Then Return
        _scrollHost.SuspendLayout()
        For Each c As Control In _scrollHost.Controls.Cast(Of Control).ToList()
            c.Dispose()
        Next
        _scrollHost.Controls.Clear()

        If _rows.Count = 0 Then
            _scrollHost.Controls.Add(PageKit.EmptyHost(
                If(_loadError <> "", "Could not load delivery issues: " & _loadError,
                   If(_unresolvedOnly, "No delivery problems need action.", "No delivery problems recorded yet.")),
                Icons.Truck))
        Else
            Dim y As Integer = 4
            For Each iss In _rows
                Dim row As Panel = BuildRow(iss)
                row.Location = New Point(0, y)
                row.Width = _scrollHost.ClientSize.Width - 4
                row.Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
                _scrollHost.Controls.Add(row)
                y += ROW_H
            Next
        End If
        _scrollHost.ResumeLayout()
        _scrollHost.Invalidate(True)
    End Sub

    Private Shared Function BuildRow(iss As DeliveryIssues.Issue) As Panel
        Dim p As New BufferedPanel With {.Height = ROW_H, .BackColor = Theme.Clear, .Cursor = Cursors.Hand}
        AddHandler p.Paint,
            Sub(s, e)
                Using pen As New Pen(Theme.RowDivider, 1)
                    e.Graphics.DrawLine(pen, 20, p.Height - 1, p.Width - 20, p.Height - 1)
                End Using
            End Sub

        Dim mk = Function(text As String, fnt As Font, clr As Color) As Label
                     Return New Label With {
                         .Text = text, .Font = fnt, .ForeColor = clr, .AutoSize = False, .AutoEllipsis = True,
                         .Height = 20, .BackColor = Theme.Clear, .UseMnemonic = False
                     }
                 End Function

        Dim lblDate = mk(iss.RecordedAt.ToString("MMM d, yyyy"), Theme.Regular(10.5F), Theme.TextDark)
        Dim lblTime = mk(iss.RecordedAt.ToString("h:mm tt"), Theme.Regular(9), Theme.FaintText)
        Dim lblPo = mk(iss.PoNo, Theme.Semibold(10.5F), Theme.Primary)
        Dim lblSup = mk(iss.SupplierName, Theme.Regular(9), Theme.FaintText)
        Dim lblProd = mk(iss.ProductName, Theme.Semibold(10), Theme.Dark)
        Dim isDanger As Boolean = (iss.IssueType = DeliveryIssues.TYPE_MISSING OrElse iss.Action = DeliveryIssues.ACTION_RETURN)
        Dim lblIssue = mk(iss.IssueType & " " & iss.Qty.ToString("N0") & "  " & ChrW(8226) & "  " & iss.Action,
                          Theme.Semibold(10), If(isDanger, Theme.DangerText, Theme.WarningText))
        Dim lblDetails = mk(If(iss.ResolutionNote <> "", "Note: " & iss.ResolutionNote, iss.Details),
                            Theme.Regular(9), Theme.FaintText)
        Dim lblBy = mk(iss.RecordedBy, Theme.Regular(10), Theme.SubText)
        Dim statusText As String = If(iss.Status = "", "Open", iss.Status)
        Dim badge As New StatusBadge With {.Text = statusText, .BadgeTone = ToneFor(statusText)}
        badge.Pulse = (statusText = DeliveryIssues.STATUS_OPEN)
        p.Controls.AddRange({lblDate, lblTime, lblPo, lblSup, lblProd, lblIssue, lblDetails, lblBy, badge})

        Dim lnkUpdate As Label = Nothing
        If iss.Status <> "" AndAlso DeliveryIssues.IsUnresolved(iss.Status) Then
            lnkUpdate = New Label With {
                .Text = "Update", .Font = Theme.Semibold(10), .ForeColor = Theme.Primary,
                .AutoSize = True, .Cursor = Cursors.Hand, .BackColor = Theme.Clear
            }
            AddHandler lnkUpdate.Click, Sub() ShowUpdate(iss)
            p.Controls.Add(lnkUpdate)
        End If

        Dim tip As New ToolTip()
        tip.SetToolTip(lblIssue, iss.Summary)
        tip.SetToolTip(lblDetails, lblDetails.Text)
        AddHandler p.Disposed, Sub() tip.Dispose()

        AddHandler p.Resize,
            Sub()
                Dim w = p.Width
                Dim top1 As Integer = (ROW_H \ 2) - 20
                Dim top2 As Integer = (ROW_H \ 2) + 1
                Dim place = Sub(l As Label, x As Single, nextX As Single, yy As Integer)
                                l.Location = New Point(CInt(w * x), yy)
                                l.Width = Math.Max(30, CInt(w * nextX) - CInt(w * x) - 12)
                            End Sub
                lblDate.Location = New Point(24, top1) : lblDate.Width = CInt(w * X_PO) - 36
                lblTime.Location = New Point(24, top2) : lblTime.Width = CInt(w * X_PO) - 36
                place(lblPo, X_PO, X_PRODUCT, top1)
                place(lblSup, X_PO, X_PRODUCT, top2)
                place(lblProd, X_PRODUCT, X_ISSUE, (ROW_H - 20) \ 2)
                place(lblIssue, X_ISSUE, X_BY, top1)
                place(lblDetails, X_ISSUE, X_BY, top2)
                place(lblBy, X_BY, X_STATUS, (ROW_H - 20) \ 2)
                badge.Location = New Point(CInt(w * X_STATUS), (ROW_H - badge.Height) \ 2)
                If lnkUpdate IsNot Nothing Then lnkUpdate.Location = New Point(CInt(w * X_ACTION), (ROW_H - lnkUpdate.Height) \ 2)
            End Sub

        ' Row click: the PO in full, with every issue on it.
        Dim open As Action = Sub() PoDetailsModal.Show(iss.PoId)
        AddHandler p.Click, Sub() open()
        For Each ctrl As Control In p.Controls
            If ctrl Is lnkUpdate Then Continue For
            AddHandler ctrl.Click, Sub() open()
            ctrl.Cursor = Cursors.Hand
        Next
        Return p
    End Function

    Private Shared Function ToneFor(status As String) As Tone
        Select Case status
            Case DeliveryIssues.STATUS_OPEN : Return Tone.Danger
            Case DeliveryIssues.STATUS_RETURNED : Return Tone.Warning
            Case DeliveryIssues.STATUS_REPLACED, DeliveryIssues.STATUS_CREDITED : Return Tone.Success
            Case Else : Return Tone.Neutral
        End Select
    End Function

    ' =========================================================================
    '  UPDATE — what happened with the supplier, plus a required note.
    ' =========================================================================
    Private Shared Sub ShowUpdate(iss As DeliveryIssues.Issue)
        If Not Permissions.Require(Permissions.ManagePo, "settle delivery issues") Then Return

        ' What can happen depends on the problem: only defective units go back
        ' to the supplier; accepted-as-is units are already Closed.
        Dim choices As New List(Of (status As String, hint As String))
        If iss.IssueType = DeliveryIssues.TYPE_DEFECTIVE AndAlso iss.Status = DeliveryIssues.STATUS_OPEN Then
            choices.Add((DeliveryIssues.STATUS_RETURNED, "The defective units went back; replacements are expected."))
        End If
        choices.Add((DeliveryIssues.STATUS_REPLACED, "Replacement units arrived. Inventory receives them against this PO as usual."))
        choices.Add((DeliveryIssues.STATUS_CREDITED, "The supplier credited or refunded them. No replacement: they are no longer owed on the PO."))
        choices.Add((DeliveryIssues.STATUS_CLOSED, "Nothing more to do."))

        Dim dlg As New DialogShell("Delivery Issue  " & iss.PoNo, 620, Tone.Warning, Icons.Truck,
                                   iss.ProductName & "   " & ChrW(8226) & "   " & iss.IssueType & " " & iss.Qty &
                                   If(iss.Details = "", "", "  (" & iss.Details & ")") & "   " & ChrW(8226) & "   " & iss.Action)
        Dim f As Form = dlg.Form
        Dim innerW As Integer = dlg.BodyWidth
        Dim y As Integer = 0
        dlg.Body.Controls.Add(DialogShell.FieldLabel("What happened?", 0, y))
        y += 22
        Dim radios As New List(Of AppRadio)
        For Each c In choices
            Dim rb As New AppRadio With {.Text = c.status, .Location = New Point(0, y), .Width = innerW, .Font = Theme.Semibold(10.0F)}
            dlg.Body.Controls.Add(rb)
            dlg.Body.Controls.Add(New Label With {
                .Text = c.hint, .Font = Theme.FontSmall, .ForeColor = Theme.N600, .AutoSize = False,
                .Size = New Size(innerW - 26, 18), .Location = New Point(26, y + 24), .BackColor = Theme.Clear
            })
            radios.Add(rb)
            y += 48
        Next
        Dim txtNote As New AppTextBox With {
            .Label = "Note (required)", .Location = New Point(0, y + 4), .Width = innerW, .MaxLength = 255,
            .Placeholder = "e.g. Supplier will deliver 2 replacements on Friday"}
        dlg.Body.Controls.Add(txtNote)
        Dim lblErr As New Label With {
            .Text = "", .Font = Theme.FontBody, .ForeColor = Theme.Danger, .AutoSize = False,
            .Size = New Size(innerW, 20), .Location = New Point(0, txtNote.Bottom + 2), .BackColor = Theme.Clear
        }
        dlg.Body.Controls.Add(lblErr)

        dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
        Dim btnSave As AppButton = dlg.AddButton("Save", ButtonVariant.Primary)
        Dim saved As Boolean = False
        AddHandler btnSave.Click,
            Sub()
                Dim pick As AppRadio = radios.FirstOrDefault(Function(r) r.Checked)
                If pick Is Nothing Then
                    lblErr.Text = "Choose what happened."
                    Return
                End If
                If txtNote.Text.Trim() = "" Then
                    lblErr.Text = "Write a note: what was agreed with the supplier."
                    txtNote.Focus()
                    Return
                End If
                Dim err As String = DeliveryIssues.Resolve(iss.IssueId, pick.Text, txtNote.Text.Trim())
                If err <> "" Then
                    lblErr.Text = err
                    Return
                End If
                saved = True
                f.Close()
            End Sub
        dlg.Finish(lblErr.Bottom)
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
        If saved Then Reload()
    End Sub

End Class
