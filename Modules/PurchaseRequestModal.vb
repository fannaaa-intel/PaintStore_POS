Imports System.Drawing
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  PurchaseRequestModal
'
'  The purchase request form: search products, add as many as needed, send the
'  whole basket to the approver as ONE request.
'
'  WHAT THIS REPLACES
'    There was no purchase request form. The only way to raise a request was
'    the "Request" pill on each Low Stock Alerts row, which asked for a
'    quantity and wrote one purchase_requests row for that single product.
'    Five products meant five unrelated requests, and the approver reviewed
'    five separate rows with nothing tying them together -- there was no way
'    to see, or approve, a basket.
'
'    Inventory raises STOCK REQUESTS from Low Stock Alerts; they go to
'    Procurement (StockRequests.vb). Procurement raises PRs from Procurement >
'    Purchase Requests, on its own or from those Stock Requests; only a PR
'    waits for the admin's approval.
'    Every request carries a purpose and an estimated unit cost per product
'    (migration 23), so the approver sees why and roughly how much.
'
'  PRODUCT SEARCH
'    The form searches the whole product catalogue by name or SKU, not only
'    the low-stock list. A request is not always triggered by an alert -- a
'    bulk job or a customer order can need stock that is not flagged yet.
'    Each result carries its current stock and reorder level so the requester
'    can see what they are asking for.
'
'  HOW IT IS STORED
'    One purchase_requests row (the request) plus one purchase_request_items
'    row per product (the lines). The first line is mirrored back into the
'    legacy purchase_requests.product_id / .qty_requested columns so the six
'    existing read sites across Procurement, Admin and Inventory keep working
'    unchanged. See migrations.sql section 14.
'
'  Returns True when a request was submitted, so the caller can refresh.
' =============================================================================
Public Module PurchaseRequestModal

    ' ── PALETTE ──────────────────────────────────────────────────────────────
    Private ReadOnly CardBg As Color = Theme.N0
    Private ReadOnly TitleClr As Color = Theme.N900
    Private ReadOnly BodyClr As Color = Theme.N600
    Private ReadOnly FaintClr As Color = Theme.N500
    Private ReadOnly SubClr As Color = Theme.SubText
    Private ReadOnly RowDivider As Color = Theme.RowDivider
    Private ReadOnly RowHover As Color = Theme.RowHover
    Private ReadOnly DangerClr As Color = Theme.Danger
    Private ReadOnly WarnClr As Color = Theme.WarningText
    Private ReadOnly Peso As String = ChrW(8369)

    Private Const MAX_RESULTS As Integer = 40

    ' ── MODELS ───────────────────────────────────────────────────────────────
    Private Class ProductHit
        Public ProductId As Integer
        Public Name As String
        Public Sku As String
        Public StockQty As Integer
        Public ReorderLevel As Integer
        Public UnitPrice As Decimal
        Public CostPrice As Decimal

        ' What one unit is expected to cost to buy: the product's cost price,
        ' or its selling price when no cost has been entered. Only a starting
        ' point -- the requester can change it on the line.
        Public ReadOnly Property EstCost As Decimal
            Get
                Return If(CostPrice > 0D, CostPrice, UnitPrice)
            End Get
        End Property

        ' Below its reorder level, so the search result can say so without the
        ' requester cross-checking the alerts screen.
        Public ReadOnly Property IsLow As Boolean
            Get
                Return ReorderLevel > 0 AndAlso StockQty <= ReorderLevel
            End Get
        End Property
    End Class

    Private Class ReqLine
        Public ProductId As Integer
        Public Name As String
        Public Sku As String
        Public StockQty As Integer
        Public ReorderLevel As Integer
        Public UnitPrice As Decimal
        Public Qty As Integer

        Public ReadOnly Property LineValue As Decimal
            Get
                Return Math.Round(UnitPrice * Qty, 2)
            End Get
        End Property
    End Class

    ' ── STATE (per dialog; reset on open) ────────────────────────────────────
    Private _lines As New List(Of ReqLine)

    ' A framed input that matches AppTextBox (DialogShell.FieldHost).
    Private Function MakeField(inner As Control, x As Integer, y As Integer,
                               w As Integer, Optional h As Integer = 0) As Panel
        Return DialogShell.FieldHost(inner, x, y, w, h)
    End Function

    Private Function MakeCaption(text As String, x As Integer, y As Integer, w As Integer) As Label
        Dim l As Label = TableStyle.HeaderLabel(text)
        l.Location = New Point(x, y)
        l.Size = New Size(w, 16)
        Return l
    End Function

    ' =========================================================================
    '  ENTRY POINT
    '
    '  seedProductId / seedQty optionally pre-load one line, so the Low Stock
    '  "Request" pill can open the form already carrying the flagged product
    '  instead of making the requester search for what they just clicked.
    ' =========================================================================
    '  Show              a PR, from Procurement: goes to the ADMIN for approval.
    '  ShowStockRequest  a Stock Request, from Inventory: goes to PROCUREMENT.
    Public Function Show(Optional seedProductId As Integer = 0,
                         Optional seedQty As Integer = 0) As Boolean
        Return ShowForm(0, seedProductId, seedQty, StockRequests.TypePr, Nothing)
    End Function

    Public Function ShowStockRequest(Optional seedProductId As Integer = 0,
                                     Optional seedQty As Integer = 0) As Boolean
        Return ShowForm(0, seedProductId, seedQty, StockRequests.TypeStock, Nothing)
    End Function

    ' =========================================================================
    '  A PR made from one or more of Inventory's Stock Requests. Their lines
    '  come pre-loaded (the same product on two requests becomes one line with
    '  the quantities added); Procurement may change quantities, remove lines
    '  or add products before sending. On save the Stock Requests are linked
    '  to the PR and marked Converted, in the same transaction.
    ' =========================================================================
    Public Function ShowFromStockRequests(sourceIds As IList(Of Integer)) As Boolean
        If sourceIds Is Nothing OrElse sourceIds.Count = 0 Then Return False
        Return ShowForm(0, 0, 0, StockRequests.TypePr, sourceIds)
    End Function

    ' =========================================================================
    '  EDIT — the requester changes a request that is still Pending (not yet
    '  approved or rejected). Same form, loaded with the saved products and
    '  note. Returns True when the changes were saved.
    ' =========================================================================
    Public Function Edit(requestId As Integer) As Boolean
        Return ShowForm(requestId, 0, 0, Nothing, Nothing)
    End Function

    Private Function ShowForm(editRequestId As Integer, seedProductId As Integer,
                              seedQty As Integer, requestType As String,
                              sourceIds As IList(Of Integer)) As Boolean

        _lines = New List(Of ReqLine)
        Dim isEdit As Boolean = (editRequestId > 0)
        Dim editing As RequestReviewModal.RequestInfo = Nothing
        Dim sources As New List(Of RequestReviewModal.RequestInfo)
        If isEdit Then
            Try
                editing = RequestReviewModal.LoadRequest(editRequestId)
            Catch ex As Exception
                AppModal.Show("Could not load the request:" & Environment.NewLine & ErrorLog.ForUser(ex),
                              "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
                Return False
            End Try
            If editing Is Nothing OrElse editing.Status <> "Pending" Then
                AppModal.Show("This request can no longer be edited." & Environment.NewLine &
                              "Only requests still waiting for approval can be changed.",
                              "Cannot Edit", MessageBoxButtons.OK, MessageBoxIcon.Information)
                Return False
            End If
            requestType = editing.RequestType
        End If

        ' Making a PR from Stock Requests: each must still be waiting.
        If sourceIds IsNot Nothing Then
            Try
                For Each sid In sourceIds.Distinct()
                    Dim src As RequestReviewModal.RequestInfo = RequestReviewModal.LoadRequest(sid)
                    If src Is Nothing OrElse Not src.IsStockRequest OrElse src.Status <> "Pending" Then
                        AppModal.Show(RequestReviewModal.RequestNo(sid) & " is no longer waiting for Procurement " &
                                      "(it was converted, rejected or removed). Reload the list and pick again.",
                                      "Cannot Create PR", MessageBoxButtons.OK, MessageBoxIcon.Information)
                        Return False
                    End If
                    sources.Add(src)
                Next
            Catch ex As Exception
                AppModal.Show("Could not load the stock requests:" & Environment.NewLine & ErrorLog.ForUser(ex),
                              "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
                Return False
            End Try
        End If

        Dim isStock As Boolean = (requestType = StockRequests.TypeStock)
        ' Who acts on it next: Procurement for a Stock Request, the admin for a PR.
        Dim approver As String = If(isStock, "Procurement", "the admin")
        If Not Permissions.Require(If(isStock, Permissions.RequestStock, Permissions.RequestPurchase),
                                   If(isStock, "send stock requests", "send purchase requests (PR) for approval")) Then
            Return False
        End If

        Const CARD_W As Integer = 760
        Const PAD As Integer = 0

        Dim kind As String = If(isStock, "Stock Request", "Purchase Request (PR)")
        Dim sourceNos As String = String.Join(", ", sources.Select(Function(x) RequestReviewModal.RequestNo(x.RequestId)))
        Dim dlg As New DialogShell(If(isEdit, "Edit " & kind & "  " & RequestReviewModal.RequestNo(editRequestId),
                                      "New " & kind),
                                   CARD_W, Tone.Brand, Icons.Checklist,
                                   If(isEdit,
                                      "Change quantities, add or remove products. It stays waiting for " & approver & ".",
                                      If(sources.Count > 0,
                                         "From Inventory's " & sourceNos & ". Adjust quantities, remove or add products, " &
                                         "then send the PR to the admin for approval.",
                                         If(isStock,
                                            "Search products, add what you need, and send the list to Procurement " &
                                            "as one stock request.",
                                            "Search products, add what you need, and send the whole list " &
                                            "to the admin for approval as one request."))))
        Dim f As Form = dlg.Form
        Dim innerW As Integer = dlg.BodyWidth

        ' ── Request facts: number, date, who ─────────────────────────────────
        ' Filled in by the system, so shown as facts rather than fields.
        Dim facts As New Panel With {
            .Location = New Point(0, 0), .Size = New Size(innerW, 52),
            .BackColor = Theme.N0
        }
        AddHandler facts.Paint,
            Sub(sender As Object, ev As PaintEventArgs)
                Surface.HighQuality(ev.Graphics)
                Dim rc As New Rectangle(0, 0, facts.Width - 1, facts.Height - 1)
                Surface.Fill(ev.Graphics, rc, Theme.RadiusMd, Theme.N50)
                Surface.Stroke(ev.Graphics, rc, Theme.RadiusMd, Theme.N150)
            End Sub
        Dim factList = {
            ("REQUEST NO.", If(isEdit, RequestReviewModal.RequestNo(editRequestId), "Assigned when sent")),
            ("REQUEST DATE", If(isEdit, editing.CreatedAt, DateTime.Now).ToString("MMMM d, yyyy")),
            ("REQUESTED BY", If(isEdit, editing.RequestedBy, Session.CurrentFullName))
        }
        Dim factW As Integer = innerW \ factList.Length
        For i As Integer = 0 To factList.Length - 1
            facts.Controls.Add(New Label With {
                .Text = factList(i).Item1, .Font = TableStyle.HeaderFont,
                .ForeColor = Theme.N600, .AutoSize = True,
                .Location = New Point(14 + i * factW, 8), .BackColor = Theme.Clear
            })
            facts.Controls.Add(New Label With {
                .Text = factList(i).Item2, .Font = Theme.Semibold(10.0F),
                .ForeColor = If(i = 0 AndAlso Not isEdit, FaintClr, TitleClr),
                .AutoSize = False, .AutoEllipsis = True, .Size = New Size(factW - 24, 20),
                .Location = New Point(14 + i * factW, 25), .BackColor = Theme.Clear
            })
        Next

        ' ── Purpose (required) ───────────────────────────────────────────────
        Const PURPOSE_MAX As Integer = 200
        Dim purposeY As Integer = facts.Bottom + 12
        Dim capPurpose As Label = DialogShell.FieldLabel("Purpose *", PAD, purposeY, innerW - 80)
        Dim lblPurposeCount As New Label With {
            .Text = "0/" & PURPOSE_MAX, .Font = Theme.FontSmall, .ForeColor = Theme.N500,
            .AutoSize = False, .Size = New Size(80, 16), .TextAlign = ContentAlignment.MiddleRight,
            .Location = New Point(PAD + innerW - 80, purposeY), .BackColor = Theme.Clear
        }
        Dim txtPurpose As New TextBox With {
            .Font = Theme.FontBody, .BorderStyle = BorderStyle.None,
            .BackColor = Theme.N0, .ForeColor = TitleClr, .Multiline = True,
            .MaxLength = PURPOSE_MAX, .Location = New Point(12, 8), .Size = New Size(innerW - 24, 40)
        }
        Dim fldPurpose As Panel = MakeField(txtPurpose, PAD, purposeY + 20, innerW, 54)
        Dim lblPurposeHint As New Label With {
            .Text = "Why is this needed?  e.g. Restock low items, or a customer's repaint order",
            .Font = Theme.FontBody, .ForeColor = Theme.N500, .AutoSize = True,
            .Location = New Point(13, 9), .BackColor = Theme.N0, .Cursor = Cursors.IBeam
        }
        fldPurpose.Controls.Add(lblPurposeHint)
        lblPurposeHint.BringToFront()
        AddHandler lblPurposeHint.Click, Sub() txtPurpose.Focus()
        AddHandler txtPurpose.TextChanged,
            Sub()
                lblPurposeHint.Visible = (txtPurpose.TextLength = 0)
                lblPurposeCount.Text = txtPurpose.TextLength & "/" & PURPOSE_MAX
                fldPurpose.Invalidate()
            End Sub

        ' ── Search field ─────────────────────────────────────────────────────
        Dim searchY As Integer = fldPurpose.Bottom + 14
        Dim txtSearch As New TextBox With {
            .Font = Theme.FontBody, .BorderStyle = BorderStyle.None,
            .BackColor = Theme.N0, .ForeColor = TitleClr,
            .Location = New Point(36, 11), .Width = innerW - 48
        }
        Dim fldSearch As Panel = MakeField(txtSearch, PAD, searchY, innerW)

        ' The magnifier that was missing. Drawn rather than loaded so it cannot
        ' go missing with a file, and sized to sit on the field's baseline.
        AddHandler fldSearch.Paint,
            Sub(sender As Object, ev As PaintEventArgs)
                Icons.Draw(ev.Graphics, Icons.Search, New Rectangle(10, 0, 20, fldSearch.Height),
                           If(txtSearch.Focused, Theme.Brand600, Theme.N500), 14)
            End Sub
        AddHandler txtSearch.GotFocus, Sub() fldSearch.Invalidate()
        AddHandler txtSearch.LostFocus, Sub() fldSearch.Invalidate()

        Dim lblPlaceholder As New Label With {
            .Text = "Search by product name or SKU", .Font = Theme.FontBody,
            .ForeColor = Theme.N500, .AutoSize = True,
            .Location = New Point(37, (Theme.ControlH - 17) \ 2), .BackColor = Theme.N0
        }
        fldSearch.Controls.Add(lblPlaceholder)
        lblPlaceholder.BringToFront()

        ' ── Results list ─────────────────────────────────────────────────────
        Dim resultsY As Integer = searchY + Theme.ControlH + 6
        Dim resultsHost As New Panel With {
            .Location = New Point(PAD, resultsY), .Size = New Size(innerW, 210),
            .BackColor = CardBg, .AutoScroll = True, .Visible = False
        }
        AddHandler resultsHost.Paint,
            Sub(sender As Object, ev As PaintEventArgs)
                Surface.HighQuality(ev.Graphics)
                Dim rc As New Rectangle(0, 0, resultsHost.Width - 1, resultsHost.Height - 1)
                Surface.Stroke(ev.Graphics, rc, Theme.RadiusMd, Theme.N300)
            End Sub

        ' ── Lines list ───────────────────────────────────────────────────────
        ' Column captions line up with the row layout in buildLineRow.
        Dim rowW As Integer = innerW - 20
        Dim xQty As Integer = rowW - 372
        Dim xCost As Integer = rowW - 268
        Dim xTotal As Integer = rowW - 142
        Dim capLines As Label = MakeCaption("PRODUCTS", PAD + 8, resultsY, xQty - 16)
        Dim capQty As Label = MakeCaption("QTY", PAD + xQty, resultsY, 90)
        Dim capCost As Label = MakeCaption("EST. UNIT COST", PAD + xCost, resultsY, 116)
        Dim capTotal As Label = MakeCaption("TOTAL", PAD + xTotal, resultsY, 104)
        capQty.TextAlign = ContentAlignment.MiddleCenter
        capTotal.TextAlign = ContentAlignment.MiddleRight
        Dim linesHost As New Panel With {
            .Location = New Point(PAD, resultsY + 20),
            .Size = New Size(innerW, 224),
            .BackColor = CardBg, .AutoScroll = True
        }
        AddHandler linesHost.Paint,
            Sub(sender As Object, ev As PaintEventArgs)
                Using pen As New Pen(Theme.N150, 1.0F)
                    ev.Graphics.DrawLine(pen, 0, 0, linesHost.Width, 0)
                End Using
            End Sub

        Dim lblTotals As New Label With {
            .Text = "", .Font = Theme.FontBody,
            .ForeColor = SubClr, .AutoSize = False,
            .Location = New Point(PAD + 2, linesHost.Bottom + 10),
            .Size = New Size(innerW - 230, 22),
            .TextAlign = ContentAlignment.MiddleLeft, .BackColor = Theme.Clear
        }
        Dim lblGrand As New Label With {
            .Text = "", .Font = Theme.Semibold(12.0F),
            .ForeColor = TitleClr, .AutoSize = False,
            .Location = New Point(PAD + innerW - 228, linesHost.Bottom + 8),
            .Size = New Size(228, 24),
            .TextAlign = ContentAlignment.MiddleRight, .BackColor = Theme.Clear
        }

        ' ── Declared ahead of the closures that use them ─────────────────────
        Dim renderLines As Action = Nothing
        Dim renderResults As Action(Of List(Of ProductHit)) = Nothing
        Dim addLine As Action(Of ProductHit, Integer) = Nothing

        ' Totals restate the basket in the approver's terms: how many products,
        ' how many units, and roughly what it is worth at current prices.
        Dim refreshTotals As Action =
            Sub()
                Dim units As Integer = 0
                Dim value As Decimal = 0D
                For Each ln In _lines
                    units += ln.Qty
                    value += ln.LineValue
                Next
                lblTotals.Text = _lines.Count & If(_lines.Count = 1, " product", " products") &
                                 "   " & ChrW(8226) & "   " & units.ToString("N0") &
                                 If(units = 1, " unit", " units")
                lblGrand.Text = "Est. total  " & Peso & value.ToString("N2")
            End Sub

        ' ── Build one line row ───────────────────────────────────────────────
        Dim buildLineRow As Func(Of ReqLine, Integer, Panel) =
            Function(ln As ReqLine, index As Integer) As Panel
                Dim row As New Panel With {
                    .Height = 56, .Top = index * 56, .Width = linesHost.Width - 20,
                    .BackColor = CardBg
                }

                Dim lblName As New Label With {
                    .Text = ln.Name, .Font = Theme.Semibold(10.0F),
                    .ForeColor = TitleClr, .AutoSize = False, .AutoEllipsis = True,
                    .Location = New Point(8, 8), .Size = New Size(xQty - 16, 20),
                    .TextAlign = ContentAlignment.MiddleLeft, .BackColor = Theme.Clear, .UseMnemonic = False
                }

                ' Stock and reorder level travel with the line so the approver
                ' can see WHY the item is on the request without opening another
                ' screen. This is the justification, not decoration.
                Dim stockNote As String = ln.Sku & "   " & ChrW(8226) & "   stock " & ln.StockQty
                If ln.ReorderLevel > 0 Then
                    stockNote &= " / restock at " & ln.ReorderLevel
                End If
                Dim lblSku As New Label With {
                    .Text = stockNote, .Font = Theme.FontSmall,
                    .ForeColor = If(ln.ReorderLevel > 0 AndAlso ln.StockQty <= ln.ReorderLevel,
                                    WarnClr, FaintClr),
                    .AutoSize = False, .AutoEllipsis = True, .Location = New Point(8, 28),
                    .Size = New Size(xQty - 16, 18),
                    .TextAlign = ContentAlignment.MiddleLeft, .BackColor = Theme.Clear
                }

                Dim numQty As New NumericUpDown With {
                    .Minimum = 1, .Maximum = 999999, .Value = Math.Max(ln.Qty, 1),
                    .Font = Theme.FontBody, .BorderStyle = BorderStyle.None,
                    .BackColor = Theme.N0, .ForeColor = TitleClr,
                    .Location = New Point(8, 8), .Width = 74, .TextAlign = HorizontalAlignment.Center
                }
                Dim fldQty As Panel = MakeField(numQty, xQty, (56 - Theme.ControlH) \ 2, 90)

                ' Estimated cost of one unit. Starts from the product's cost
                ' price; the requester can put in a better figure.
                Dim numCost As New NumericUpDown With {
                    .Minimum = 0D, .Maximum = 9999999D, .DecimalPlaces = 2,
                    .ThousandsSeparator = True, .Value = Math.Min(Math.Max(ln.UnitPrice, 0D), 9999999D),
                    .Font = Theme.FontBody, .BorderStyle = BorderStyle.None,
                    .BackColor = Theme.N0, .ForeColor = TitleClr,
                    .Location = New Point(8, 8), .Width = 100, .TextAlign = HorizontalAlignment.Right
                }
                Dim fldCost As Panel = MakeField(numCost, xCost, (56 - Theme.ControlH) \ 2, 116)

                Dim lblValue As New Label With {
                    .Text = Peso & ln.LineValue.ToString("N2"),
                    .Font = Theme.Semibold(10.0F), .ForeColor = TitleClr,
                    .AutoSize = False, .Location = New Point(xTotal, 18),
                    .Size = New Size(104, 20),
                    .TextAlign = ContentAlignment.MiddleRight, .BackColor = Theme.Clear
                }

                AddHandler numQty.ValueChanged,
                    Sub()
                        ln.Qty = CInt(numQty.Value)
                        lblValue.Text = Peso & ln.LineValue.ToString("N2")
                        refreshTotals()
                    End Sub
                AddHandler numCost.ValueChanged,
                    Sub()
                        ln.UnitPrice = numCost.Value
                        lblValue.Text = Peso & ln.LineValue.ToString("N2")
                        refreshTotals()
                    End Sub

                Dim lnkRemove As AppButton = AppButton.IconOnly(Icons.Close, "Remove from the list", ButtonVariant.DangerGhost, Nothing, 28)
                lnkRemove.Location = New Point(row.Width - 32, (56 - 28) \ 2)
                AddHandler lnkRemove.Click,
                    Sub()
                        _lines.Remove(ln)
                        renderLines()
                        refreshTotals()
                    End Sub

                Dim div As New Panel With {
                    .Height = 1, .BackColor = RowDivider, .Dock = DockStyle.Bottom
                }

                row.Controls.AddRange({lblName, lblSku, fldQty, fldCost, lblValue, lnkRemove, div})
                Return row
            End Function

        ' ── Render the basket ────────────────────────────────────────────────
        renderLines =
            Sub()
                linesHost.SuspendLayout()
                linesHost.Controls.Clear()

                If _lines.Count = 0 Then
                    Dim lblEmpty As EmptyState = EmptyState.Create("No products added yet",
                                                                   "Use the search box above to find what you need.", Icons.Box)
                    lblEmpty.Dock = DockStyle.Fill
                    linesHost.Controls.Add(lblEmpty)
                Else
                    For i As Integer = 0 To _lines.Count - 1
                        linesHost.Controls.Add(buildLineRow(_lines(i), i))
                    Next
                End If

                linesHost.ResumeLayout()
                linesHost.Refresh()
            End Sub

        ' ── Add a product to the basket ──────────────────────────────────────
        addLine =
            Sub(hit As ProductHit, qty As Integer)
                ' Adding the same product twice is a quantity change, not a
                ' duplicate line -- two lines for one product would be
                ' ambiguous to whoever fills the order.
                For Each existing In _lines
                    If existing.ProductId = hit.ProductId Then
                        existing.Qty += Math.Max(qty, 1)
                        renderLines()
                        refreshTotals()
                        Return
                    End If
                Next

                _lines.Add(New ReqLine With {
                    .ProductId = hit.ProductId, .Name = hit.Name, .Sku = hit.Sku,
                    .StockQty = hit.StockQty, .ReorderLevel = hit.ReorderLevel,
                    .UnitPrice = hit.EstCost, .Qty = Math.Max(qty, 1)
                })
                renderLines()
                refreshTotals()
            End Sub

        ' ── Render search results ────────────────────────────────────────────
        renderResults =
            Sub(hits As List(Of ProductHit))
                resultsHost.SuspendLayout()
                resultsHost.Controls.Clear()

                If hits.Count = 0 Then
                    Dim lblNone As New Label With {
                        .Text = "No products match that search.",
                        .Font = Theme.FontBody, .ForeColor = Theme.N500,
                        .AutoSize = False, .Location = New Point(14, 14),
                        .Size = New Size(resultsHost.Width - 28, 20),
                        .TextAlign = ContentAlignment.MiddleLeft, .BackColor = Theme.Clear
                    }
                    resultsHost.Controls.Add(lblNone)
                Else
                    For i As Integer = 0 To hits.Count - 1
                        Dim hit As ProductHit = hits(i)
                        Dim row As New Panel With {
                            .Height = 46, .Top = i * 46, .Left = 1,
                            .Width = resultsHost.Width - 22, .BackColor = CardBg,
                            .Cursor = Cursors.Hand
                        }

                        Dim lblName As New Label With {
                            .Text = hit.Name, .Font = Theme.Semibold(10.0F),
                            .ForeColor = TitleClr, .AutoSize = False, .UseMnemonic = False,
                            .Location = New Point(12, 5), .Size = New Size(320, 19),
                            .TextAlign = ContentAlignment.MiddleLeft,
                            .BackColor = Theme.Clear
                        }

                        Dim meta As String = hit.Sku & "   " & ChrW(8226) & "   stock " & hit.StockQty
                        If hit.ReorderLevel > 0 Then meta &= " / restock at " & hit.ReorderLevel
                        If hit.IsLow Then meta &= "   " & ChrW(8226) & "   LOW"

                        Dim lblMeta As New Label With {
                            .Text = meta, .Font = Theme.FontSmall, .UseMnemonic = False,
                            .ForeColor = If(hit.IsLow, WarnClr, FaintClr),
                            .AutoSize = False, .Location = New Point(12, 24),
                            .Size = New Size(360, 17),
                            .TextAlign = ContentAlignment.MiddleLeft,
                            .BackColor = Theme.Clear
                        }

                        ' Already in the basket: say so instead of letting the
                        ' requester add it again wondering if the click landed.
                        Dim already As Boolean = False
                        For Each ln In _lines
                            If ln.ProductId = hit.ProductId Then already = True : Exit For
                        Next

                        Dim lblAdd As New Label With {
                            .Text = If(already, "in list", "+ Add"),
                            .Font = Theme.Semibold(9.5F),
                            .ForeColor = If(already, Theme.N500, Theme.Brand700),
                            .AutoSize = False,
                            .Location = New Point(row.Width - 86, 13),
                            .Size = New Size(74, 20),
                            .TextAlign = ContentAlignment.MiddleRight,
                            .BackColor = Theme.Clear
                        }

                        Dim div As New Panel With {
                            .Height = 1, .BackColor = RowDivider, .Dock = DockStyle.Bottom
                        }

                        row.Controls.AddRange({lblName, lblMeta, lblAdd, div})

                        ' Suggest the shortfall for a low item, 1 otherwise --
                        ' the quantity is editable either way.
                        Dim suggested As Integer = 1
                        If hit.IsLow Then
                            suggested = Math.Max(hit.ReorderLevel - hit.StockQty, 1)
                        End If

                        Dim doAdd As EventHandler =
                            Sub(sn, ev)
                                addLine(hit, suggested)
                                txtSearch.Text = ""
                                txtSearch.Focus()
                            End Sub
                        AddHandler row.Click, doAdd
                        For Each c As Control In row.Controls
                            If c IsNot div Then AddHandler c.Click, doAdd
                        Next

                        Dim setBg As Action(Of Color) = Sub(clr) row.BackColor = clr
                        AddHandler row.MouseEnter, Sub() setBg(RowHover)
                        AddHandler row.MouseLeave, Sub() setBg(CardBg)
                        For Each c As Control In row.Controls
                            If c Is div Then Continue For
                            AddHandler c.MouseEnter, Sub() setBg(RowHover)
                            AddHandler c.MouseLeave, Sub() setBg(CardBg)
                        Next

                        resultsHost.Controls.Add(row)
                    Next
                End If

                resultsHost.ResumeLayout()
                resultsHost.Visible = True
                resultsHost.BringToFront()
            End Sub

        ' ── Search wiring ────────────────────────────────────────────────────
        AddHandler txtSearch.TextChanged,
            Sub()
                Dim term As String = txtSearch.Text.Trim()
                lblPlaceholder.Visible = (term.Length = 0)

                If term.Length < 2 Then
                    resultsHost.Visible = False
                    Return
                End If
                renderResults(SearchProducts(term))
            End Sub

        ' Clicking away from the results puts the basket back in view.
        AddHandler linesHost.Click, Sub() resultsHost.Visible = False
        AddHandler f.Click, Sub() resultsHost.Visible = False

        ' ── Buttons ──────────────────────────────────────────────────────────
        Dim submitted As Boolean = False

        ' Cancel keeps its own handler (it may ask before dropping a basket),
        ' so it carries no DialogResult; Escape is handled in KeyDown below.
        Dim btnCancel As AppButton = dlg.AddButton("Cancel", ButtonVariant.Secondary)
        Dim btnSend As AppButton = dlg.AddButton(If(isEdit, "Save Changes",
                                                    If(isStock, "Send to Procurement", "Send for Approval")),
                                                 ButtonVariant.Primary)

        AddHandler btnCancel.Click,
            Sub()
                ' A basket represents real typing, so losing it is confirmed.
                ' (Editing: cancelling simply keeps the request as it was.)
                If _lines.Count > 0 AndAlso Not isEdit Then
                    If AppModal.Show(
                        "Discard this request?" & Environment.NewLine &
                        _lines.Count & If(_lines.Count = 1, " product", " products") &
                        " will be lost.",
                        "Discard Request", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning) <> DialogResult.Yes Then
                        Return
                    End If
                End If
                f.DialogResult = DialogResult.Cancel
                f.Close()
            End Sub

        AddHandler btnSend.Click,
            Sub()
                If _lines.Count = 0 Then
                    AppModal.Show(If(isEdit,
                                     "A request needs at least one product." & Environment.NewLine &
                                     "To drop the whole request, remove it from the request list.",
                                     "Add at least one product before sending the request."),
                                  "Nothing to Request", MessageBoxButtons.OK,
                                  MessageBoxIcon.Warning)
                    txtSearch.Focus()
                    Return
                End If

                If txtPurpose.Text.Trim().Length = 0 Then
                    AppModal.Show("Write the purpose of this request, so " & approver & " knows why it is needed.",
                                  "Purpose Required", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                    txtPurpose.Focus()
                    Return
                End If

                Dim units As Integer = 0
                For Each ln In _lines
                    units += ln.Qty
                Next

                If AppModal.Show(
                    If(isEdit, "Save the changes to this request?",
                       If(isStock, "Send this stock request to Procurement?",
                          If(sources.Count > 0, "Send this PR (from " & sourceNos & ") for approval?",
                             "Send this request for approval?"))) &
                    Environment.NewLine & Environment.NewLine &
                    _lines.Count & If(_lines.Count = 1, " product", " products") &
                    ", " & units.ToString("N0") & If(units = 1, " unit", " units") & ".",
                    If(isEdit, "Save Changes", "Send Request"), MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) <> DialogResult.Yes Then
                    Return
                End If

                Dim ok As Boolean = If(isEdit,
                                       UpdateRequest(editRequestId, requestType, _lines, txtPurpose.Text.Trim()),
                                       SaveRequest(_lines, txtPurpose.Text.Trim(), requestType,
                                                   sources.Select(Function(src) src.RequestId).ToList()))
                If ok Then
                    submitted = True
                    f.DialogResult = DialogResult.OK
                    f.Close()
                End If
            End Sub

        dlg.Body.Controls.AddRange({facts,
                             capPurpose, lblPurposeCount, fldPurpose, fldSearch,
                             capLines, capQty, capCost, capTotal, linesHost, lblTotals, lblGrand,
                             resultsHost})
        resultsHost.BringToFront()
        AddHandler dlg.Body.Click, Sub() resultsHost.Visible = False
        dlg.Finish(lblGrand.Bottom)
        ' Enter in the search box must not send the request.
        f.AcceptButton = Nothing

        AddHandler f.KeyDown,
            Sub(s As Object, e As KeyEventArgs)
                If e.KeyCode = Keys.Escape Then
                    If resultsHost.Visible Then
                        resultsHost.Visible = False
                    Else
                        f.DialogResult = DialogResult.Cancel
                        f.Close()
                    End If
                End If
            End Sub

        ' Editing: the saved basket and purpose come back exactly as sent.
        If isEdit Then
            For Each ln In editing.Lines
                _lines.Add(New ReqLine With {
                    .ProductId = ln.ProductId, .Name = ln.Name, .Sku = ln.Sku,
                    .StockQty = ln.StockQty, .ReorderLevel = ln.ReorderLevel,
                    .UnitPrice = ln.UnitPrice, .Qty = Math.Max(ln.Qty, 1)
                })
            Next
            txtPurpose.Text = If(editing.Purpose <> "", editing.Purpose,
                                 RequestReviewModal.TypedNote(editing.Note))
        End If

        ' From Stock Requests: every line, one line per product (quantities of
        ' the same product added up; the first request's est. cost is kept).
        If sources.Count > 0 Then
            For Each src In sources
                For Each ln In src.Lines
                    Dim same As ReqLine = _lines.FirstOrDefault(Function(x) x.ProductId = ln.ProductId)
                    If same IsNot Nothing Then
                        same.Qty += Math.Max(ln.Qty, 1)
                    Else
                        _lines.Add(New ReqLine With {
                            .ProductId = ln.ProductId, .Name = ln.Name, .Sku = ln.Sku,
                            .StockQty = ln.StockQty, .ReorderLevel = ln.ReorderLevel,
                            .UnitPrice = ln.UnitPrice, .Qty = Math.Max(ln.Qty, 1)
                        })
                    End If
                Next
            Next
            Dim why As String = RequestReviewModal.PurposeText(sources(0))
            Dim lead As String = "Stock requests " & sourceNos
            If sources.Count = 1 Then lead = "Stock request " & sourceNos
            txtPurpose.Text = Left(If(why = "", lead, lead & ": " & why), PURPOSE_MAX)
        End If

        ' Seed the product the requester came in with, if any.
        If seedProductId > 0 Then
            Dim seed As ProductHit = LoadProduct(seedProductId)
            If seed IsNot Nothing Then addLine(seed, Math.Max(seedQty, 1))
            ' Opened from a low-stock row: the reason is already known.
            If seed IsNot Nothing AndAlso seed.IsLow Then txtPurpose.Text = "Restock: below the restock level."
        End If

        renderLines()
        refreshTotals()

        AddHandler f.Shown,
            Sub()
                If txtPurpose.TextLength = 0 Then txtPurpose.Focus() Else txtSearch.Focus()
            End Sub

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

        Return submitted
    End Function

    ' =========================================================================
    '  DATA
    ' =========================================================================

    ' Searches the whole catalogue, not just flagged items: a request can be
    ' raised for stock that is not low yet. Low items sort first because that
    ' is still the most common reason to be here. Discontinued products are
    ' excluded -- they must not be reorderable.
    Private Function SearchProducts(term As String) As List(Of ProductHit)
        Dim result As New List(Of ProductHit)
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT p.product_id, p.name, p.sku, p.stock_qty, " &
                    "COALESCE(p.reorder_level, 0) AS reorder_level, " &
                    "COALESCE(p.unit_price, 0) AS unit_price, COALESCE(p.cost_price, 0) AS cost_price " &
                    "FROM products p " &
                    "WHERE p.is_active = 1 AND (p.name LIKE @q OR p.sku LIKE @q) " &
                    "ORDER BY " &
                    "  CASE WHEN COALESCE(p.reorder_level,0) > 0 " &
                    "       AND p.stock_qty <= p.reorder_level THEN 0 ELSE 1 END, " &
                    "  p.name " &
                    "LIMIT " & MAX_RESULTS, conn)
                    cmd.Parameters.AddWithValue("@q", "%" & term & "%")
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            result.Add(ReadHit(rdr))
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            AppModal.Show("Could not search products:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
        Return result
    End Function

    Private Function LoadProduct(productId As Integer) As ProductHit
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT p.product_id, p.name, p.sku, p.stock_qty, " &
                    "COALESCE(p.reorder_level, 0) AS reorder_level, " &
                    "COALESCE(p.unit_price, 0) AS unit_price, COALESCE(p.cost_price, 0) AS cost_price " &
                    "FROM products p WHERE p.product_id = @id LIMIT 1", conn)
                    cmd.Parameters.AddWithValue("@id", productId)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then Return ReadHit(rdr)
                    End Using
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("PurchaseRequestModal.LoadProduct", swallowed)
            ' Seeding is a convenience; the form still opens empty.
        End Try
        Return Nothing
    End Function

    Private Function ReadHit(rdr As MySqlDataReader) As ProductHit
        Return New ProductHit With {
            .ProductId = Convert.ToInt32(rdr("product_id")),
            .Name = rdr("name").ToString(),
            .Sku = rdr("sku").ToString(),
            .StockQty = Convert.ToInt32(rdr("stock_qty")),
            .ReorderLevel = Convert.ToInt32(rdr("reorder_level")),
            .UnitPrice = Convert.ToDecimal(rdr("unit_price")),
            .CostPrice = Convert.ToDecimal(rdr("cost_price"))
        }
    End Function

    ' =========================================================================
    '  SAVE
    '
    '  One request row plus one line per product, in a single transaction: a
    '  request with no lines, or lines with no request, would both be wrong.
    '
    '  The first line is mirrored into purchase_requests.product_id and
    '  .qty_requested because six existing read sites still join on those
    '  columns. A single-product request therefore reads identically under the
    '  old and new queries; a multi-product one shows old queries its first
    '  line and new queries the whole list.
    ' =========================================================================
    Private Function SaveRequest(lines As List(Of ReqLine), note As String, requestType As String,
                                 sourceIds As List(Of Integer)) As Boolean
        ' Checked here, where the row is written, not only when the form opened:
        ' a Stock Request needs procurement.stock_request, a PR procurement.request.
        Dim isStock As Boolean = (requestType = StockRequests.TypeStock)
        If isStock Then
            If Not Permissions.Require(Permissions.RequestStock, "send stock requests") Then Return False
        Else
            If Not Permissions.Require(Permissions.RequestPurchase, "send purchase requests (PR) for approval") Then Return False
        End If
        If lines.Count = 0 Then Return False
        If sourceIds Is Nothing Then sourceIds = New List(Of Integer)

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Dim hasType As Boolean = StockRequests.HasRequestType(conn)
                ' Without migration 28 a Stock Request would land in the admin's
                ' queue as a PR, so it is refused instead.
                If Not hasType AndAlso (isStock OrElse sourceIds.Count > 0) Then
                    AppModal.Show(StockRequests.NotMigrated(), "Database Update Needed",
                                  MessageBoxButtons.OK, MessageBoxIcon.Warning)
                    Return False
                End If
                Using tx = conn.BeginTransaction()

                    Dim head As ReqLine = lines(0)

                    ' The note describes the basket. When several products are
                    ' on it, the count goes in too, so an approver reading the
                    ' legacy single-product view can still tell there is more.
                    Dim fullNote As String = note
                    If lines.Count > 1 Then
                        Dim prefix As String =
                            "Request for " & lines.Count & " products (" &
                            head.Name & " + " & (lines.Count - 1) & " more)"
                        fullNote = If(note.Length = 0, prefix, prefix & " — " & note)
                    End If
                    If fullNote.Length > 150 Then fullNote = fullNote.Substring(0, 150)

                    Dim requestId As Integer
                    Using cmd As New MySqlCommand(
                        "INSERT INTO purchase_requests " &
                        "(product_id, requested_by, qty_requested, status, note, created_at" &
                        If(hasType, ", request_type", "") & ") " &
                        "VALUES (@pid, @uid, @qty, 'Pending', @note, NOW()" & If(hasType, ", @rt", "") & ")", conn, tx)
                        If hasType Then cmd.Parameters.AddWithValue("@rt", If(isStock, StockRequests.TypeStock, StockRequests.TypePr))
                        cmd.Parameters.AddWithValue("@pid", head.ProductId)
                        cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                        cmd.Parameters.AddWithValue("@qty", head.Qty)
                        cmd.Parameters.AddWithValue("@note",
                            If(fullNote.Length = 0, CObj(DBNull.Value), fullNote))
                        cmd.ExecuteNonQuery()
                        requestId = CInt(cmd.LastInsertedId)
                    End Using

                    InsertLines(conn, tx, requestId, lines)
                    SavePurpose(conn, tx, requestId, note)

                    ' A PR made from Stock Requests: link them and mark them
                    ' Converted. If one changed meanwhile, nothing is saved.
                    If sourceIds.Count > 0 Then
                        Try
                            StockRequests.LinkSources(conn, tx, requestId, sourceIds)
                        Catch chg As StockRequests.ChangedException
                            tx.Rollback()
                            AppModal.Show(chg.Message & Environment.NewLine &
                                          "The PR was not sent. Reload the list and pick again.",
                                          "Not Sent", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                            Return False
                        End Try
                    End If

                    tx.Commit()

                    Dim units As Integer = 0
                    For Each ln In lines
                        units += ln.Qty
                    Next

                    ' A purchase request opens the spend approval chain, so its
                    ' size goes in the trail, not just that one was raised.
                    ActivityLog.Record(If(isStock, "STOCKREQ_RAISE", "REQUEST_RAISE"), "purchase_request", requestId,
                                       lines.Count & If(lines.Count = 1, " product, ", " products, ") &
                                       units.ToString("N0") & If(units = 1, " unit", " units"))

                    Dim prNo As String = RequestReviewModal.RequestNo(requestId)
                    For Each sid In sourceIds.Distinct()
                        ActivityLog.Record("STOCKREQ_CONVERT", "purchase_request", sid,
                                           RequestReviewModal.RequestNo(sid) & " -> PR " & prNo)
                        StockRequests.NotifyRequester(sid, "converted into purchase request " & prNo,
                            "Procurement made a purchase request (PR) from it. It now waits for the admin's approval.")
                    Next

                    AppModal.Show(
                        If(isStock, "Stock request " & prNo & " sent to Procurement.",
                           "Request " & prNo & " sent for approval.") & Environment.NewLine &
                        lines.Count & If(lines.Count = 1, " product", " products") &
                        ", " & units.ToString("N0") & If(units = 1, " unit", " units") & ".",
                        "Request Sent", MessageBoxButtons.OK, MessageBoxIcon.Information)

                    Return True
                End Using
            End Using

        Catch ex As Exception
            AppModal.Show("Could not send the request:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return False
        End Try
    End Function

    ' One purchase_request_items row per product, with its estimated unit
    ' cost once migration 23 has added the column.
    Private Sub InsertLines(conn As MySqlConnection, tx As MySqlTransaction,
                            requestId As Integer, lines As List(Of ReqLine))
        Dim hasPrice As Boolean = SupplierPayments.ColumnExists(conn, "purchase_request_items", "unit_price", tx)
        For Each ln In lines
            Using cmd As New MySqlCommand(
                "INSERT INTO purchase_request_items " &
                "(request_id, product_id, qty_requested, note" & If(hasPrice, ", unit_price", "") & ") " &
                "VALUES (@rid, @pid, @qty, @note" & If(hasPrice, ", @price", "") & ")", conn, tx)
                cmd.Parameters.AddWithValue("@rid", requestId)
                cmd.Parameters.AddWithValue("@pid", ln.ProductId)
                cmd.Parameters.AddWithValue("@qty", ln.Qty)
                cmd.Parameters.AddWithValue("@note",
                    If(ln.ReorderLevel > 0 AndAlso ln.StockQty <= ln.ReorderLevel,
                       "Stock " & ln.StockQty & ", restock level " & ln.ReorderLevel,
                       CObj(DBNull.Value)))
                If hasPrice Then cmd.Parameters.AddWithValue("@price", ln.UnitPrice)
                cmd.ExecuteNonQuery()
            End Using
        Next
    End Sub

    ' The purpose in full (the note above keeps a 150-character copy, so
    ' screens that only read the note still show why).
    Private Sub SavePurpose(conn As MySqlConnection, tx As MySqlTransaction,
                            requestId As Integer, purpose As String)
        If Not SupplierPayments.ColumnExists(conn, "purchase_requests", "purpose", tx) Then Return
        Using cmd As New MySqlCommand(
            "UPDATE purchase_requests SET purpose = @p WHERE request_id = @id", conn, tx)
            cmd.Parameters.AddWithValue("@p", If(purpose.Length = 0, CObj(DBNull.Value), purpose))
            cmd.Parameters.AddWithValue("@id", requestId)
            cmd.ExecuteNonQuery()
        End Using
    End Sub

    ' =========================================================================
    '  UPDATE — rewrite a Pending request's basket and note.
    '
    '  Locked and re-checked inside the transaction: if the admin approved or
    '  rejected it while the form was open, nothing is changed and the
    '  requester is told why.
    ' =========================================================================
    Private Function UpdateRequest(requestId As Integer, requestType As String,
                                   lines As List(Of ReqLine), note As String) As Boolean
        Dim isStock As Boolean = (requestType = StockRequests.TypeStock)
        If isStock Then
            If Not Permissions.Require(Permissions.RequestStock, "change stock requests") Then Return False
        Else
            If Not Permissions.Require(Permissions.RequestPurchase, "change purchase requests (PR)") Then Return False
        End If
        If lines.Count = 0 Then Return False
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using tx = conn.BeginTransaction()
                    Dim status As String = ""
                    Dim owner As Integer = 0
                    Using cmd As New MySqlCommand(
                        "SELECT status, requested_by FROM purchase_requests " &
                        "WHERE request_id = @id FOR UPDATE", conn, tx)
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
                        AppModal.Show(If(status = "", "This request no longer exists.",
                                         If(status <> "Pending",
                                            "This request was " & RequestReviewModal.StatusText(requestType, status).ToLower() & " while you were editing it." &
                                            Environment.NewLine & "Your changes were not saved.",
                                            "Only the person who sent this request can change it.")),
                                      "Not Saved", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                        Return False
                    End If

                    Dim head As ReqLine = lines(0)
                    Dim fullNote As String = note
                    If lines.Count > 1 Then
                        Dim prefix As String =
                            "Request for " & lines.Count & " products (" &
                            head.Name & " + " & (lines.Count - 1) & " more)"
                        fullNote = If(note.Length = 0, prefix, prefix & " — " & note)
                    End If
                    If fullNote.Length > 150 Then fullNote = fullNote.Substring(0, 150)

                    ' updated_at arrived with review_note in migration 22.
                    Dim hasUpdatedAt As Boolean = RequestReviewModal.HasReviewNote(conn, tx)
                    Using cmd As New MySqlCommand(
                        "UPDATE purchase_requests SET product_id = @pid, qty_requested = @qty, note = @note" &
                        If(hasUpdatedAt, ", updated_at = NOW()", "") & " WHERE request_id = @id", conn, tx)
                        cmd.Parameters.AddWithValue("@pid", head.ProductId)
                        cmd.Parameters.AddWithValue("@qty", head.Qty)
                        cmd.Parameters.AddWithValue("@note", If(fullNote.Length = 0, CObj(DBNull.Value), fullNote))
                        cmd.Parameters.AddWithValue("@id", requestId)
                        cmd.ExecuteNonQuery()
                    End Using

                    Using cmd As New MySqlCommand(
                        "DELETE FROM purchase_request_items WHERE request_id = @id", conn, tx)
                        cmd.Parameters.AddWithValue("@id", requestId)
                        cmd.ExecuteNonQuery()
                    End Using
                    InsertLines(conn, tx, requestId, lines)
                    SavePurpose(conn, tx, requestId, note)

                    tx.Commit()
                End Using
            End Using

            Dim units As Integer = lines.Sum(Function(l) l.Qty)
            ActivityLog.Record("REQUEST_EDIT", "purchase_request", requestId,
                               RequestReviewModal.RequestNo(requestId) & ": " &
                               lines.Count & If(lines.Count = 1, " product, ", " products, ") &
                               units.ToString("N0") & If(units = 1, " unit", " units"))
            AppModal.Show("Request updated." & Environment.NewLine &
                          If(isStock, "It is still waiting for Procurement.", "It is still waiting for the admin's approval."),
                          "Changes Saved", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return True
        Catch ex As Exception
            AppModal.Show("Could not save the changes:" & Environment.NewLine & ErrorLog.ForUser(ex),
                          "Database Error", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return False
        End Try
    End Function

End Module
