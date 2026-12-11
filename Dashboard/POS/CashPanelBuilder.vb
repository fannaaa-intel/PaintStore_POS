Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports System.Linq
Imports MySql.Data.MySqlClient

Public Class CashPanelBuilder

    ' ── SESSION FIGURES — loaded from DB ──────────────────────────────────────
    Private Shared _shiftId As Integer = 0
    Private Shared _openingFloat As Decimal = 0D
    Private Shared _cashSales As Decimal = 0D
    Private Shared _cashPaidOut As Decimal = 0D
    Private Shared _cashRefunds As Decimal = 0D
    Private Shared _cashPaidIn As Decimal = 0D
    Private Shared _cashDropped As Decimal = 0D
    Private Shared _shiftStarted As DateTime = DateTime.MinValue
    Private Shared _mainContainer As Panel
    ' Reset on every panel load so the "no shift" warning appears once per visit
    ' rather than on every single +/- tap.
    Private Shared _warnedNoShift As Boolean = False

    Public Class Denom
        Public Property Value As Decimal
        Public Property Count As Integer
        Public Property IsBill As Boolean
    End Class

    Private Shared _denoms As List(Of Denom)
    Private Shared _lblCountFooter As Label
    Private Shared _lblExpected As Label
    Private Shared _lblCounted As Label
    Private Shared _lblVariance As Label
    Private Shared _lblVarianceHint As Label
    Private Shared _lblVarIcon As Label

    ''' <summary>
    ''' Drop this till's state when the cashier signs out.
    ''' </summary>
    ''' <remarks>
    ''' Every field here is Shared, so it outlives the form. Transaction and
    ''' Returns are cleared on logout for exactly this reason; Cash was not,
    ''' which left the previous cashier's shift id, counted denominations and
    ''' reconciliation figures in memory, plus label references pointing at
    ''' controls that had already been disposed with their form. LoadCash
    ''' re-queries the shift, so the panel itself recovered -- but anything
    ''' touching this state before the next build was reading one cashier's
    ''' drawer while another was signed in.
    ''' </remarks>
    Public Shared Sub ResetForNewSession()
        _shiftId = 0
        _openingFloat = 0D
        _cashSales = 0D
        _cashPaidOut = 0D
        _cashRefunds = 0D
        _cashPaidIn = 0D
        _cashDropped = 0D
        _shiftStarted = DateTime.MinValue
        _warnedNoShift = False
        _denoms = Nothing
        _mainContainer = Nothing
        ' These point at controls owned by the outgoing cashier's form. Once it
        ' is disposed, writing to them from Recalc touches dead controls.
        _lblCountFooter = Nothing
        _lblExpected = Nothing
        _lblCounted = Nothing
        _lblVariance = Nothing
        _lblVarianceHint = Nothing
        _lblVarIcon = Nothing
    End Sub

    ' =========================================================================
    '  ENTRY POINT
    ' =========================================================================
    Public Shared Sub LoadCash(mainContainer As Panel)
        _mainContainer = mainContainer
        _warnedNoShift = False
        ' ScreenHost, not Controls.Clear(): this screen rebuilds itself after
        ' every pay-in, pay-out and drop, and Clear() alone leaked the old one.
        ScreenHost.Clear(mainContainer)
        mainContainer.BackColor = Theme.PageBg

        Dim root As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = Theme.PageBg}
        mainContainer.Controls.Add(root)
        root.BringToFront()

        BuildLayout(root)
        AddHandler root.Resize, Sub() root.Invalidate(True)
    End Sub

    Private Shared Sub BuildLayout(host As Panel)
        ' Load shift data and denomination counts from DB FIRST
        LoadShiftData()
        _denoms = GetDrawer()

        Dim outer As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear,
            .ColumnCount = 1, .RowCount = 4,
            .Padding = New Padding(Theme.PagePad, Theme.S3, Theme.PagePad, Theme.S3), .Margin = New Padding(0)
        }
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.ControlH + Theme.S2))   ' info strip
        outer.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))                       ' count + reconcile
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.PosPayH + Theme.S3))   ' cash out / drop
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.PosActionH + Theme.S2)) ' reset / print / close
        outer.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        host.Controls.Add(outer)

        Dim topBar As Control = BuildTopBar()
        Dim content As Control = BuildContentArea()
        Dim opsBar As Control = BuildOpsBar()
        Dim actionBar As Control = BuildActionBar()

        topBar.Dock = DockStyle.Fill
        content.Dock = DockStyle.Fill
        opsBar.Dock = DockStyle.Fill
        actionBar.Dock = DockStyle.Fill

        outer.Controls.Add(topBar, 0, 0)
        outer.Controls.Add(content, 0, 1)
        outer.Controls.Add(opsBar, 0, 2)
        outer.Controls.Add(actionBar, 0, 3)

        ' With no open shift there is nothing to save counts against: every
        ' SaveDenomCount returns at its first line. The screen still let the
        ' cashier tap counts up and showed a running total, so the drawer looked
        ' counted right up until a refresh wiped it -- the work was never
        ' anywhere but on screen. Say so, loudly, instead of failing silently.
        If _shiftId <= 0 Then
            Dim warnText As String = "No open shift: counts on this screen are not being saved." &
                                     "  Go to POS and press Continue on the Start Shift screen first."
            Dim warn As New BufferedPanel With {
                .Dock = DockStyle.Top, .Height = Theme.ControlH + Theme.S3, .BackColor = Theme.PageBg
            }
            AddHandler warn.Paint,
                Sub(s As Object, e As PaintEventArgs)
                    Dim g = e.Graphics
                    Dim r As New Rectangle(Theme.PagePad, Theme.S3, warn.Width - Theme.PagePad * 2 - 1, warn.Height - Theme.S3 - 1)
                    If r.Width <= 0 OrElse r.Height <= 0 Then Return
                    Surface.HighQuality(g)
                    Surface.Fill(g, r, Theme.RadiusMd, Theme.WarningBg)
                    Surface.Stroke(g, r, Theme.RadiusMd, Theme.WarningBorder)
                    Icons.Draw(g, Icons.Warning, New Rectangle(r.X + Theme.S3, r.Y, 16, r.Height), Theme.WarningText, 14)
                    TextRenderer.DrawText(g, warnText, Theme.FontBodyStrong,
                        New Rectangle(r.X + Theme.S3 + 24, r.Y, r.Width - Theme.S3 - 24 - Theme.S3, r.Height), Theme.WarningText,
                        TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or TextFormatFlags.SingleLine Or
                        TextFormatFlags.EndEllipsis Or TextFormatFlags.NoPrefix)
                End Sub
            AddHandler warn.Resize, Sub() warn.Invalidate()
            ' Docked before the Fill layout (sent to the back of the z-order), so
            ' it pushes the screen down instead of covering the info strip.
            host.Controls.Add(warn)
            warn.SendToBack()
        End If

        Recalc()
    End Sub

    ' =========================================================================
    '  LOAD SHIFT DATA FROM DB
    ' =========================================================================
    Private Shared Sub LoadShiftData()
        _shiftId = 0
        _openingFloat = 0D
        _cashSales = 0D
        _cashPaidOut = 0D
        _cashRefunds = 0D
        _cashPaidIn = 0D
        _cashDropped = 0D
        _shiftStarted = DateTime.MinValue

        Try
            Using conn = Db.GetConnection()
                conn.Open()

                ' Find the user's current active shift
                Using cmd As New MySqlCommand(
                    "SELECT shift_id, opening_float, started_at FROM shifts " &
                    "WHERE user_id=@uid AND ended_at IS NULL ORDER BY started_at DESC LIMIT 1", conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            _shiftId = CInt(rdr("shift_id"))
                            _openingFloat = CDec(rdr("opening_float"))
                            _shiftStarted = CDate(rdr("started_at"))
                        End If
                    End Using
                End Using

                If _shiftId <= 0 Then Return

                ' Find the Cash payment method ID. Prefer the real type column
                ' (added by migrations.sql section 8) so 'GCash' is never counted
                ' as drawer cash; fall back to the old name match when the column
                ' is absent, keeping an un-migrated database working.
                Dim cashMethodId As Integer = 0
                Dim cashSql As String = If(PaymentMethods.HasBehaviourColumns(),
                    "SELECT method_id FROM payment_methods WHERE type = 'Cash' ORDER BY method_id LIMIT 1",
                    "SELECT method_id FROM payment_methods WHERE LOWER(name) LIKE '%cash%' AND LOWER(name) NOT LIKE '%gcash%' LIMIT 1")
                Using cmd As New MySqlCommand(cashSql, conn)
                    Dim result = cmd.ExecuteScalar()
                    If result IsNot Nothing Then cashMethodId = CInt(result)
                End Using

                ' Total cash sales for this shift.
                ' 'Partially Refunded' and 'Refunded' are both included: that cash
                ' really did enter the drawer, and the refund is subtracted
                ' separately below. Leaving either out removed the takings but kept
                ' the refund, showing the cashier a shortfall that was not real.
                If cashMethodId > 0 Then
                    Using cmd As New MySqlCommand(
                        "SELECT COALESCE(SUM(total),0) FROM sales " &
                        "WHERE shift_id=@sid AND method_id=@mid " &
                        "AND status IN ('Completed','Partially Refunded','Refunded')", conn)
                        cmd.Parameters.AddWithValue("@sid", _shiftId)
                        cmd.Parameters.AddWithValue("@mid", cashMethodId)
                        _cashSales = CDec(cmd.ExecuteScalar())
                    End Using
                End If

                ' Cash refunds PROCESSED during this shift. These remove cash from
                ' THIS drawer, regardless of which shift the original sale was in,
                ' so we match on who processed it and when — not the sale's shift.
                Using cmd As New MySqlCommand(
                    "SELECT COALESCE(SUM(r.total_refund),0) FROM returns r " &
                    "WHERE LOWER(r.refund_method) LIKE '%cash%' " &
                    "  AND r.processed_by=@uid " &
                    "  AND r.return_datetime >= @start", conn)
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    cmd.Parameters.AddWithValue("@start", _shiftStarted)
                    _cashRefunds = CDec(cmd.ExecuteScalar())
                End Using

                ' Pay-ins / pay-outs / drops recorded for this shift
                Using cmd As New MySqlCommand(
                    "SELECT " &
                    "  COALESCE(SUM(CASE WHEN movement_type='PayIn'  THEN amount END),0) AS pin, " &
                    "  COALESCE(SUM(CASE WHEN movement_type='PayOut' THEN amount END),0) AS pout, " &
                    "  COALESCE(SUM(CASE WHEN movement_type='Drop'   THEN amount END),0) AS pdrop " &
                    "FROM cash_movements WHERE shift_id=@sid", conn)
                    cmd.Parameters.AddWithValue("@sid", _shiftId)
                    Using rdr = cmd.ExecuteReader()
                        If rdr.Read() Then
                            _cashPaidIn = CDec(rdr("pin"))
                            _cashPaidOut = CDec(rdr("pout"))
                            _cashDropped = CDec(rdr("pdrop"))
                        End If
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("LoadShiftData DB error", ex)
        End Try
    End Sub

    ' ── Save a single denomination count to DB ────────────────────────────────
    Private Shared Sub SaveDenomCount(d As Denom)
        ' No shift means nothing to attach the count to. This used to return in
        ' silence, so the cashier counted a whole drawer that was only ever on
        ' screen and lost it at the next refresh. Warn once per panel load --
        ' every tap would be unusable, but saying nothing is worse.
        If _shiftId <= 0 Then
            If Not _warnedNoShift Then
                _warnedNoShift = True
                AppModal.Show("There is no open shift, so this count cannot be saved." & Environment.NewLine & Environment.NewLine &
                              "Open the POS screen and press Continue on the Start Shift screen, " &
                              "then come back and count the drawer.",
                              "No Open Shift", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            End If
            Return
        End If
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                ' Single statement instead of UPDATE-then-INSERT: the uq_count
                ' unique key (shift_id, denomination, is_bill) already exists, so
                ' the database resolves the conflict atomically. The old two-step
                ' form could have two saves both see "no row" and race to insert.
                Using cmd As New MySqlCommand(
                    "INSERT INTO cash_counts (shift_id, denomination, is_bill, qty) " &
                    "VALUES (@sid, @denom, @bill, @qty) " &
                    "ON DUPLICATE KEY UPDATE qty = VALUES(qty)", conn)
                    cmd.Parameters.AddWithValue("@sid", _shiftId)
                    cmd.Parameters.AddWithValue("@denom", d.Value)
                    cmd.Parameters.AddWithValue("@bill", d.IsBill)
                    cmd.Parameters.AddWithValue("@qty", d.Count)
                    cmd.ExecuteNonQuery()
                End Using
            End Using
        Catch ex As Exception
            ' This is a WRITE on the cash-reconciliation path. Swallowing it left
            ' the counted amount on screen while the database never received it,
            ' so the drawer silently reconciled against stale numbers. Tell the
            ' cashier instead -- a failed count they know about can be retyped.
            ErrorLog.Write("SaveDenomCount error", ex)
            AppModal.Show("That denomination count could not be saved:" & Environment.NewLine & Environment.NewLine & ErrorLog.ForUser(ex) & Environment.NewLine & Environment.NewLine &
                          "Re-enter the count before closing the drawer.",
                          "Count Not Saved", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        End Try
    End Sub

    ' =========================================================================
    '  1. TOP BAR
    ' =========================================================================
    Private Shared Function BuildTopBar() As Control
        ' A slim info strip: the shell's top bar already carries the page title
        ' and the live clock, so this only says which shift is being counted.
        Dim bar As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0, 0, 0, Theme.S2)
        }
        Dim isOpen As Boolean = _shiftId > 0
        Dim badge As New StatusBadge With {.Text = If(isOpen, "Open shift", "No shift")}
        If Not isOpen Then badge.BadgeTone = Tone.Warning

        Dim parts As New List(Of String)
        If isOpen Then parts.Add("Session DR-" & _shiftId.ToString("D4"))
        parts.Add("Cashier " & Session.CurrentFullName)
        If _shiftStarted <> DateTime.MinValue Then
            parts.Add("Opened " & If(_shiftStarted.Date = DateTime.Today, Fmt.Time(_shiftStarted), Fmt.DateTime(_shiftStarted)))
        End If
        Dim lblInfo As New Label With {
            .Text = String.Join("  ·  ", parts), .Font = Theme.FontBody, .ForeColor = Theme.N600,
            .AutoSize = True, .BackColor = Theme.Clear, .UseMnemonic = False
        }

        bar.Controls.AddRange({badge, lblInfo})
        AddHandler bar.Resize,
            Sub()
                badge.Location = New Point(0, (bar.Height - badge.Height) \ 2)
                lblInfo.Location = New Point(badge.Right + Theme.S3, (bar.Height - lblInfo.Height) \ 2)
            End Sub
        Return bar
    End Function

    ' =========================================================================
    '  2. CONTENT
    ' =========================================================================
    Private Shared Function BuildContentArea() As Control
        Dim split As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1,
            .BackColor = Theme.Clear, .Margin = New Padding(0), .Padding = New Padding(0)
        }
        split.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 60.0F))
        split.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 40.0F))
        split.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        Dim left As Control = BuildCountCard()
        Dim right As Control = BuildReconcileCard()
        left.Dock = DockStyle.Fill
        right.Dock = DockStyle.Fill

        split.Controls.Add(left, 0, 0)
        split.Controls.Add(right, 1, 0)
        Return split
    End Function

    ' =========================================================================
    '  LEFT — CASH COUNT CARD
    ' =========================================================================
    Private Shared ReadOnly DenomColW As Integer = 124
    Private Shared ReadOnly SubtotalColW As Integer = 132

    Private Shared Function BuildCountCard() As Control
        Dim card As New BufferedPanel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.PageBg, .Margin = New Padding(0, 0, Theme.S2, 0)
        }
        AddHandler card.Paint,
            Sub(s As Object, e As PaintEventArgs) PanelRenderer.Draw(CType(s, Panel), e, True)

        Dim header = CardHeader.Create("Cash Count", Icons.Calculator, "Type each count, or use − and + for one more or less")
        card.Controls.Add(header)
        card.Controls.SetChildIndex(header, 0)

        Dim bandTop As Integer = CardHeader.Height
        Dim colHeader As New Panel With {
            .Top = bandTop, .Left = 2,
            .Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top
        }
        AddHandler card.Resize, Sub() colHeader.Width = card.Width - 4

        Dim colGrid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 3, .RowCount = 1,
            .BackColor = Theme.Clear, .Padding = New Padding(Theme.S4, 0, Theme.S4, 0)
        }
        colGrid.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        colGrid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, DenomColW))
        colGrid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        colGrid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, SubtotalColW))

        Dim hdrTxt() As String = {"Denomination", "Count", "Subtotal"}
        Dim hdrAl() As ContentAlignment = {ContentAlignment.MiddleLeft, ContentAlignment.MiddleCenter, ContentAlignment.MiddleRight}
        For i = 0 To 2
            Dim h = TableStyle.HeaderLabel(hdrTxt(i), hdrAl(i))
            h.Dock = DockStyle.Fill
            h.Margin = New Padding(0)
            colGrid.Controls.Add(h, i, 0)
        Next
        colHeader.Controls.Add(colGrid)
        TableStyle.StyleHeader(colHeader)
        card.Controls.Add(colHeader)

        Dim listTop As Integer = bandTop + Theme.HeaderRowH
        Dim footerH As Integer = Theme.Dense(56, 48)
        Dim rowList As New CardTableBody With {
            .Top = listTop, .Left = 2, .EmptyText = "",
            .Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Top Or AnchorStyles.Bottom
        }
        AddHandler card.Resize,
            Sub()
                rowList.Width = card.Width - 4
                rowList.Height = card.Height - listTop - footerH - 1
            End Sub

        Dim SyncGutter As Action =
            Sub()
                Dim sbw As Integer = If(rowList.VerticalScroll.Visible, SystemInformation.VerticalScrollBarWidth, 0)
                colGrid.Padding = New Padding(Theme.S4, 0, Theme.S4 + sbw, 0)
            End Sub
        AddHandler rowList.Layout, Sub() SyncGutter()
        AddHandler card.Resize, Sub() SyncGutter()

        ' Build the strip in the order it should read top-to-bottom, then add in
        ' reverse: with Dock=Top the control added last sits highest, so adding
        ' the reversed sequence yields the intended order. The previous version
        ' added forwards and then reversed the whole child list, which detached
        ' each header from its group -- COINS ended up labelling the bills.
        Dim ordered As New List(Of Control)
        ordered.Add(MakeSectionHeader("Bills"))
        For Each d In _denoms.Where(Function(x) x.IsBill)
            ordered.Add(BuildDenomRow(d))
        Next
        ordered.Add(MakeSectionHeader("Coins"))
        For Each d In _denoms.Where(Function(x) Not x.IsBill)
            ordered.Add(BuildDenomRow(d))
        Next
        ' Adding in reverse would also reverse the Tab order, so Enter (which
        ' moves to the next count) walked the drawer from the coins upward.
        ' TabIndex follows the reading order instead.
        For i = 0 To ordered.Count - 1
            ordered(i).TabIndex = i
        Next
        For i = ordered.Count - 1 To 0 Step -1
            rowList.Controls.Add(ordered(i))
        Next
        card.Controls.Add(rowList)

        ' Inset 1px with a rounded bottom so the card's corner + border survive.
        Dim footer As New CardFooterPanel With {
            .Height = footerH, .Left = 2, .BackColor = Theme.N25,
            .Padding = New Padding(Theme.S4, 0, Theme.S4, 0),
            .Anchor = AnchorStyles.Left Or AnchorStyles.Right Or AnchorStyles.Bottom
        }
        AddHandler card.Resize,
            Sub()
                footer.Width = card.Width - 4
                footer.Top = card.Height - footer.Height - 1
            End Sub

        Dim lblCaption As New Label With {
            .Text = "CASH COUNTED", .Font = Theme.FontH3,
            .ForeColor = Theme.N600, .AutoSize = False,
            .Dock = DockStyle.Left, .Width = 140,
            .TextAlign = ContentAlignment.MiddleLeft, .BackColor = Theme.Clear
        }
        ' Docked right and right-aligned rather than positioned by hand.
        '
        ' This label was AutoSize with its Location computed in footer.Resize as
        ' (footer.Width - label.Width - 18). Recalc() then sets the text, and an
        ' AutoSize label grows RIGHTWARD from its fixed Location -- so once the
        ' total reached a wider string like "P 1,341.25" it ran past the footer's
        ' rounded clipping region and the last digits were cut off. Nothing
        ' repositioned it, because a text change is not a resize of the footer.
        '
        ' Docking makes the width track the footer instead of the text, and
        ' MiddleRight keeps the value hard against the padding at any
        ' length, so no amount can overflow.
        _lblCountFooter = New Label With {
            .Text = Fmt.Peso(0D), .Font = Theme.FontDisplayKpi,
            .ForeColor = Theme.N900, .AutoSize = False,
            .Dock = DockStyle.Fill,
            .TextAlign = ContentAlignment.MiddleRight, .BackColor = Theme.Clear,
            .AutoEllipsis = True
        }
        ' Fill must be added before Left so the docked Left strip is not
        ' overlapped by it -- with Dock, later-added controls sit closest to
        ' the centre of the remaining space.
        footer.Controls.Add(_lblCountFooter)
        footer.Controls.Add(lblCaption)
        card.Controls.Add(footer)

        Return card
    End Function

    Private Shared Function MakeSectionHeader(text As String) As Panel
        Dim p As New Panel With {
            .Height = Theme.Dense(30, 26), .Dock = DockStyle.Top, .BackColor = Theme.N0,
            .Padding = New Padding(Theme.S4, 0, Theme.S4, 0)
        }
        TableStyle.AttachDivider(p)
        Dim lbl As New Label With {
            .Text = text.ToUpperInvariant(), .Font = Theme.FontH3,
            .ForeColor = Theme.Brand700, .AutoSize = True, .BackColor = Theme.Clear
        }
        p.Controls.Add(lbl)
        AddHandler p.Resize, Sub() lbl.Location = New Point(Theme.S4, (p.Height - lbl.Height) \ 2)
        Return p
    End Function

    Private Shared Function BuildDenomRow(d As Denom) As Panel
        Dim row As New Panel With {
            .Height = Theme.RowH, .Dock = DockStyle.Top, .BackColor = Theme.N0,
            .Margin = New Padding(0), .Padding = New Padding(Theme.S4, 0, Theme.S4, 0)
        }
        TableStyle.AttachDivider(row)

        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear, .ColumnCount = 3, .RowCount = 1, .Margin = New Padding(0)
        }
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, DenomColW))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, SubtotalColW))

        ' Denomination chip
        Dim chipWrap As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0)}
        Dim chipText As String = Fmt.PesoSign & d.Value.ToString("#,0.##")
        Dim chip As New Panel With {.Size = New Size(Theme.Dense(92, 84), Theme.BadgeH + 4), .BackColor = Theme.Clear}
        AddHandler chip.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                Surface.HighQuality(g)
                Dim r As New Rectangle(0, 0, chip.Width - 1, chip.Height - 1)
                Surface.Fill(g, r, Theme.RadiusSm, Theme.Brand50)
                TextRenderer.DrawText(g, chipText, Theme.FontBodyStrong,
                    r, Theme.Brand800, TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPrefix)
            End Sub
        AddHandler chipWrap.Resize, Sub() chip.Location = New Point(0, (chipWrap.Height - chip.Height) \ 2)
        chipWrap.Controls.Add(chip)
        grid.Controls.Add(chipWrap, 0, 0)

        ' Stepper
        '
        ' The count is TYPED, not tapped. Entering 47 one-peso coins through a
        ' +/- stepper is 47 clicks; the cashier has already counted them and
        ' just needs to write the number down. The buttons stay for small
        ' corrections (one more bill found in the till), which is what a
        ' stepper is actually good for. They are not Tab stops, so Tab and
        ' Enter go straight from one count box to the next.
        Dim stepH As Integer = Theme.ButtonSmH
        Dim stepWrap As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0)}
        Dim qtyBox As New Panel With {.Size = New Size(56, stepH), .BackColor = Theme.Clear, .Cursor = Cursors.IBeam}
        Dim txtQty As New TextBox With {
            .Text = d.Count.ToString(), .Width = qtyBox.Width - Theme.S3,
            .TextAlign = HorizontalAlignment.Center,
            .Font = Theme.Semibold(10.5F), .ForeColor = Theme.N900,
            .BorderStyle = BorderStyle.None, .BackColor = Theme.N0,
            .MaxLength = 4
        }
        ' A borderless box inside a painted field, so the count box has the same
        ' rounded border and Brand600 focus colour as every other input.
        AddHandler qtyBox.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                Surface.HighQuality(g)
                Dim r As New Rectangle(0, 0, qtyBox.Width - 1, qtyBox.Height - 1)
                Surface.Fill(g, r, Theme.RadiusSm, Theme.N0)
                Surface.Stroke(g, r, Theme.RadiusSm, If(txtQty.Focused, Theme.Brand600, Theme.N400),
                               If(txtQty.Focused, 1.5F, 1.0F))
            End Sub
        AddHandler qtyBox.Click, Sub() txtQty.Focus()
        AddHandler txtQty.GotFocus, Sub() qtyBox.Invalidate()
        AddHandler txtQty.LostFocus, Sub() qtyBox.Invalidate()
        qtyBox.Controls.Add(txtQty)
        txtQty.Location = New Point((qtyBox.Width - txtQty.Width) \ 2, (qtyBox.Height - txtQty.Height) \ 2)

        Dim btnMinus = AppButton.IconOnly(Icons.Minus, "One less", ButtonVariant.Secondary, Nothing, stepH)
        Dim btnPlus = AppButton.IconOnly(Icons.Add, "One more", ButtonVariant.Secondary, Nothing, stepH)
        For Each b In {btnMinus, btnPlus}
            b.TabStop = False
            b.SurfaceColor = Theme.N0
        Next

        ' Line subtotal
        Dim lblLine As New Label With {
            .Text = Fmt.Peso(d.Value * d.Count), .Dock = DockStyle.Fill,
            .TextAlign = ContentAlignment.MiddleRight, .Margin = New Padding(0),
            .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900, .BackColor = Theme.Clear
        }

        ' True while code is writing to the box, so the TextChanged handler can
        ' tell its own updates apart from the cashier's typing.
        Dim updating As Boolean = False

        Dim SyncRow As Action =
            Sub()
                updating = True
                txtQty.Text = d.Count.ToString()
                updating = False
                lblLine.Text = Fmt.Peso(d.Value * d.Count)
                lblLine.ForeColor = If(d.Count > 0, Theme.N900, Theme.N500)
            End Sub

        ' Only the subtotal is refreshed while typing -- rewriting txtQty here
        ' would fight the cashier for the caret (typing "12" would land as "21"
        ' or reset to "1" mid-keystroke).
        Dim SyncLineOnly As Action =
            Sub()
                lblLine.Text = Fmt.Peso(d.Value * d.Count)
                lblLine.ForeColor = If(d.Count > 0, Theme.N900, Theme.N500)
            End Sub

        ' Digits only. Silently refusing a letter is better than a modal on a
        ' screen where the cashier is typing eleven numbers in a row.
        AddHandler txtQty.KeyPress,
            Sub(s As Object, e As KeyPressEventArgs)
                If Not Char.IsControl(e.KeyChar) AndAlso Not Char.IsDigit(e.KeyChar) Then e.Handled = True
            End Sub

        ' Live total as they type: the running CASH COUNTED updates on each
        ' keystroke, but nothing is written to the database until they leave
        ' the field -- a save per keystroke would be a query per keystroke.
        AddHandler txtQty.TextChanged,
            Sub()
                If updating Then Return
                Dim n As Integer
                If Integer.TryParse(txtQty.Text.Trim(), n) AndAlso n >= 0 Then
                    d.Count = n
                ElseIf txtQty.Text.Trim() = "" Then
                    d.Count = 0
                End If
                SyncLineOnly()
                Recalc()
            End Sub

        ' Commit on leaving the field: normalise what is shown ("007" -> "7",
        ' empty -> "0") and persist once.
        AddHandler txtQty.Leave,
            Sub()
                Dim n As Integer
                If Not Integer.TryParse(txtQty.Text.Trim(), n) OrElse n < 0 Then n = 0
                d.Count = n
                SyncRow()
                Recalc()
                SaveDenomCount(d)
            End Sub

        ' Enter commits and moves on, so the whole drawer is entered from the
        ' keyboard without reaching for the mouse.
        AddHandler txtQty.KeyDown,
            Sub(s As Object, e As KeyEventArgs)
                If e.KeyCode = Keys.Enter Then
                    e.SuppressKeyPress = True
                    Dim frm = row.FindForm()
                    If frm IsNot Nothing Then frm.SelectNextControl(txtQty, True, True, True, True)
                End If
            End Sub

        ' Select-all on focus: typing then replaces the count instead of
        ' appending to it ("0" + "12" = "012").
        AddHandler txtQty.Enter, Sub() txtQty.SelectAll()
        AddHandler txtQty.Click, Sub() If txtQty.SelectionLength = 0 Then txtQty.SelectAll()

        AddHandler btnMinus.Click,
            Sub()
                If d.Count > 0 Then
                    d.Count -= 1
                    SyncRow()
                    Recalc()
                    SaveDenomCount(d)
                End If
            End Sub
        AddHandler btnPlus.Click,
            Sub()
                d.Count += 1
                SyncRow()
                Recalc()
                SaveDenomCount(d)
            End Sub

        Dim layoutStepper As Action =
            Sub()
                Dim total As Integer = btnMinus.Width + Theme.S1 + qtyBox.Width + Theme.S1 + btnPlus.Width
                Dim sx As Integer = (stepWrap.Width - total) \ 2
                Dim cy As Integer = (stepWrap.Height - stepH) \ 2
                btnMinus.Location = New Point(sx, cy)
                qtyBox.Location = New Point(btnMinus.Right + Theme.S1, cy)
                btnPlus.Location = New Point(qtyBox.Right + Theme.S1, cy)
            End Sub
        AddHandler stepWrap.Resize, Sub() layoutStepper()
        stepWrap.Controls.AddRange({btnMinus, qtyBox, btnPlus})
        grid.Controls.Add(stepWrap, 1, 0)
        grid.Controls.Add(lblLine, 2, 0)

        row.Controls.Add(grid)
        SyncRow()
        Return row
    End Function

    ' =========================================================================
    '  RIGHT — RECONCILIATION CARD
    ' =========================================================================
    Private Shared Function BuildReconcileCard() As Control
        Dim card As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = Theme.PageBg, .Margin = New Padding(Theme.S2, 0, 0, 0)}
        AddHandler card.Paint,
            Sub(s As Object, e As PaintEventArgs) PanelRenderer.Draw(CType(s, Panel), e, True)

        Dim outer As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 3,
            .BackColor = Theme.Clear, .Padding = New Padding(2), .Margin = New Padding(0)
        }
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, CardHeader.Height))
        outer.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        outer.RowStyles.Add(New RowStyle(SizeType.Absolute, Theme.Dense(100, 88)))

        ' Header
        Dim head = CardHeader.Create("Reconciliation", Icons.List, "What the drawer should hold, against your count")
        head.Dock = DockStyle.Fill
        head.Margin = New Padding(0)

        ' Stats
        '
        ' Every term in the EXPECTED formula has a visible row: pay-ins and
        ' safe drops were once left off, so the figures on screen did not add
        ' up to the total beneath them and a cashier checking by hand found
        ' money unaccounted for.
        '
        ' Cash In was removed (Dec 2026), so the Pay-ins row is hidden -- unless
        ' this shift still has pay-ins recorded before then. Those stay in the
        ' EXPECTED formula, and the row must then show for the column to add up.
        Dim showPayIns As Boolean = (_cashPaidIn <> 0D)
        Dim termRows As Integer = If(showPayIns, 6, 5)
        Dim stats As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = termRows + 3, .Margin = New Padding(0),
            .BackColor = Theme.Clear, .Padding = New Padding(Theme.S4, Theme.S2, Theme.S4, Theme.S1)
        }
        stats.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 58.0F))
        stats.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 42.0F))
        For i = 0 To termRows - 1
            stats.RowStyles.Add(New RowStyle(SizeType.Percent, 12.5F))
        Next
        stats.RowStyles.Add(New RowStyle(SizeType.Absolute, 12))
        stats.RowStyles.Add(New RowStyle(SizeType.Percent, 12.5F))
        stats.RowStyles.Add(New RowStyle(SizeType.Percent, 12.5F))

        Dim AddStat As Action(Of Integer, String, String, Color) =
            Sub(rowIdx As Integer, labelText As String, valueText As String, valColor As Color)
                Dim l As New Label With {
                    .Text = labelText, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
                    .Font = Theme.FontBody, .ForeColor = Theme.N600, .BackColor = Theme.Clear, .Margin = New Padding(0)
                }
                Dim v As New Label With {
                    .Text = valueText, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleRight,
                    .Font = Theme.FontBodyStrong, .ForeColor = valColor, .BackColor = Theme.Clear, .Margin = New Padding(0)
                }
                stats.Controls.Add(l, 0, rowIdx)
                stats.Controls.Add(v, 1, rowIdx)
            End Sub

        ' Use real DB values. Order follows the money: what we started with,
        ' what came in, then what went out -- matching the EXPECTED formula in
        ' Recalc term for term so the column can be checked by hand.
        Dim r As Integer = 0
        AddStat(r, "Opening float", Fmt.Peso(_openingFloat), Theme.N900) : r += 1
        AddStat(r, "+  Cash sales", Fmt.Peso(_cashSales), Theme.SuccessText) : r += 1
        If showPayIns Then
            AddStat(r, "+  Pay-ins (earlier)", Fmt.Peso(_cashPaidIn), Theme.SuccessText) : r += 1
        End If
        AddStat(r, "−  Cash paid out", Fmt.Peso(_cashPaidOut), Theme.DangerText) : r += 1
        AddStat(r, "−  Refunds", Fmt.Peso(_cashRefunds), Theme.DangerText) : r += 1
        AddStat(r, "−  Safe drops", Fmt.Peso(_cashDropped), Theme.DangerText) : r += 1

        Dim div As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0)}
        AddHandler div.Paint,
            Sub(s, e)
                Using pen As New Pen(Theme.N200, 1.0F) : e.Graphics.DrawLine(pen, 0, div.Height \ 2, div.Width, div.Height \ 2) : End Using
            End Sub
        stats.SetColumnSpan(div, 2)
        stats.Controls.Add(div, 0, termRows)

        Dim lblExpL As New Label With {
            .Text = "Expected in drawer", .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900, .BackColor = Theme.Clear, .Margin = New Padding(0)
        }
        _lblExpected = New Label With {
            .Text = Fmt.Peso(0D), .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleRight,
            .Font = Theme.Semibold(11), .ForeColor = Theme.N900, .BackColor = Theme.Clear, .Margin = New Padding(0)
        }
        stats.Controls.Add(lblExpL, 0, termRows + 1)
        stats.Controls.Add(_lblExpected, 1, termRows + 1)

        Dim lblCntL As New Label With {
            .Text = "Cash counted", .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900, .BackColor = Theme.Clear, .Margin = New Padding(0)
        }
        _lblCounted = New Label With {
            .Text = Fmt.Peso(0D), .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleRight,
            .Font = Theme.Semibold(11), .ForeColor = Theme.N900, .BackColor = Theme.Clear, .Margin = New Padding(0)
        }
        stats.Controls.Add(lblCntL, 0, termRows + 2)
        stats.Controls.Add(_lblCounted, 1, termRows + 2)

        ' Variance block: a light brand band; the figure carries the meaning
        ' in its colour, an icon and words (never colour alone).
        Dim block As New Panel With {
            .Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Margin = New Padding(0),
            .Padding = New Padding(Theme.S3, Theme.S1, Theme.S3, Theme.S3)
        }
        Dim varCard As New BufferedPanel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0}
        AddHandler varCard.Paint,
            Sub(s As Object, e As PaintEventArgs)
                Dim g = e.Graphics
                Surface.HighQuality(g)
                Dim rect As New Rectangle(0, 0, varCard.Width - 1, varCard.Height - 1)
                Surface.Fill(g, rect, Theme.RadiusMd, Theme.Brand50)
            End Sub
        ' Two rows: the figure, then a plain-language reading of it underneath.
        ' "OVER / SHORT: -50.00" tells a trained cashier plenty and a new one
        ' nothing, so the second row says what it means in words.
        Dim tl As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 3, .RowCount = 2, .BackColor = Theme.Clear,
            .Margin = New Padding(0), .Padding = New Padding(Theme.S3, 0, Theme.S4, 0)
        }
        tl.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 28))
        tl.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 40.0F))
        tl.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 60.0F))
        tl.RowStyles.Add(New RowStyle(SizeType.Percent, 62.0F))
        tl.RowStyles.Add(New RowStyle(SizeType.Percent, 38.0F))
        _lblVarIcon = New Label With {
            .Text = Icons.Info, .Font = Icons.IconFont(18), .ForeColor = Theme.N500,
            .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .BackColor = Theme.Clear, .Margin = New Padding(0), .UseMnemonic = False
        }
        Dim lblVL As New Label With {
            .Text = "Over / short", .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .Font = Theme.Semibold(10.5F), .ForeColor = Theme.Brand800,
            .BackColor = Theme.Clear, .Margin = New Padding(0)
        }
        _lblVariance = New Label With {
            .Text = Fmt.Peso(0D), .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleRight,
            .Font = Theme.SemiboldBold(16), .ForeColor = Theme.SuccessText,
            .BackColor = Theme.Clear, .Margin = New Padding(0),
            .AutoEllipsis = True
        }
        _lblVarianceHint = New Label With {
            .Text = "", .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.TopRight,
            .Font = Theme.FontSmall, .ForeColor = Theme.N600,
            .BackColor = Theme.Clear, .Margin = New Padding(0),
            .AutoEllipsis = True
        }
        tl.Controls.Add(_lblVarIcon, 0, 0)
        tl.Controls.Add(lblVL, 1, 0)
        tl.Controls.Add(_lblVariance, 2, 0)
        tl.SetColumnSpan(_lblVarianceHint, 3)
        tl.Controls.Add(_lblVarianceHint, 0, 1)
        varCard.Controls.Add(tl)
        block.Controls.Add(varCard)

        outer.Controls.Add(head, 0, 0)
        outer.Controls.Add(stats, 0, 1)
        outer.Controls.Add(block, 0, 2)
        card.Controls.Add(outer)
        Return card
    End Function

    ' =========================================================================
    '  RECALC
    ' =========================================================================
    Private Shared Sub Recalc()
        If _denoms Is Nothing Then Return
        Dim counted As Decimal = _denoms.Sum(Function(d) d.Value * d.Count)
        ' Expected drawer cash = float + cash sales + pay-ins − pay-outs − cash refunds − safe drops
        Dim expected As Decimal = _openingFloat + _cashSales + _cashPaidIn _
                                  - _cashPaidOut - _cashRefunds - _cashDropped
        Dim variance As Decimal = counted - expected

        If _lblCountFooter IsNot Nothing Then _lblCountFooter.Text = Fmt.Peso(counted)
        If _lblExpected IsNot Nothing Then _lblExpected.Text = Fmt.Peso(expected)
        If _lblCounted IsNot Nothing Then _lblCounted.Text = Fmt.Peso(counted)

        Dim hint As String
        If _lblVariance IsNot Nothing Then
            Dim glyph As String
            If counted = 0D AndAlso expected <> 0D Then
                ' Nothing counted yet: a big red "-P6,395.00" read as cash
                ' missing before the cashier had even started counting.
                _lblVariance.Text = "—"
                _lblVariance.ForeColor = Theme.N500
                glyph = Icons.Info
            ElseIf variance = 0D Then
                _lblVariance.Text = Fmt.Peso(0D)
                _lblVariance.ForeColor = Theme.SuccessText
                glyph = Icons.Completed
            ElseIf variance > 0D Then
                _lblVariance.Text = "+" & Fmt.Peso(variance)
                _lblVariance.ForeColor = Theme.WarningText
                glyph = Icons.TrendUp
            Else
                _lblVariance.Text = Fmt.Peso(variance)
                _lblVariance.ForeColor = Theme.DangerText
                glyph = Icons.TrendDown
            End If
            If _lblVarIcon IsNot Nothing Then
                _lblVarIcon.Text = glyph
                _lblVarIcon.ForeColor = _lblVariance.ForeColor
            End If
        End If

        ' Say what the number means, in the words a cashier would use.
        If counted = 0D Then
            hint = "Count the drawer to see if it balances"
        ElseIf variance = 0D Then
            hint = "Drawer balances. Safe to close."
        ElseIf variance > 0D Then
            hint = Fmt.Peso(variance) & " more in the drawer than expected"
        Else
            hint = Fmt.Peso(Math.Abs(variance)) & " missing from the drawer"
        End If
        If _lblVarianceHint IsNot Nothing Then _lblVarianceHint.Text = hint
    End Sub

    ' =========================================================================
    '  CASH DRAWER ACTIONS  (Cash Out / Drop · Close Drawer)
    ' =========================================================================

    ''' <summary>Record a PayOut / Drop against the current shift.</summary>
    ''' <remarks>
    ''' PayIn is refused: Cash In was removed (Dec 2026). The enum value stays in
    ''' cash_movements for older rows, which the drawer and the ledger still read.
    ''' </remarks>
    Private Shared Sub CashMovement(movementType As String, title As String, notePrompt As String)
        If movementType <> "PayOut" AndAlso movementType <> "Drop" Then Return
        If _shiftId <= 0 Then
            AppModal.Show("There is no open shift. Open a shift before recording cash movements.",
                            title, MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        Dim look As (tone As Tone, glyph As String) =
            If(movementType = "PayOut", (Tone.Warning, Icons.Minus), (Tone.Neutral, Icons.Lock))
        Dim res = PromptAmount(title, notePrompt, look.tone, look.glyph)
        If Not res.ok Then Return
        If res.amount <= 0 Then
            AppModal.Show("Enter an amount greater than zero.", title,
                            MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "INSERT INTO cash_movements (shift_id, movement_type, amount, reason, created_by, created_at) " &
                    "VALUES (@sid, @type, @amt, @reason, @uid, NOW())", conn)
                    cmd.Parameters.AddWithValue("@sid", _shiftId)
                    cmd.Parameters.AddWithValue("@type", movementType)
                    cmd.Parameters.AddWithValue("@amt", res.amount)
                    cmd.Parameters.AddWithValue("@reason", If(String.IsNullOrWhiteSpace(res.note), CObj(DBNull.Value), res.note))
                    cmd.Parameters.AddWithValue("@uid", Session.CurrentUserId)
                    cmd.ExecuteNonQuery()
                End Using
            End Using

            ' Pay-ins, pay-outs and drops all move cash without a sale behind
            ' them, which is exactly the kind of movement an audit checks.
            ActivityLog.Record("CASH_" & movementType.ToUpper(), "shift", _shiftId,
                ChrW(8369) & res.amount.ToString("N2") &
                If(String.IsNullOrWhiteSpace(res.note), "", " — " & res.note))

            If _mainContainer IsNot Nothing Then
                LoadCash(_mainContainer)   ' refresh expected cash
                Toast.Success(_mainContainer, title & " of " & Fmt.Peso(res.amount) & " recorded.")
            End If
        Catch ex As Exception
            AppModal.Show("Could not record the cash movement:" & Environment.NewLine & ErrorLog.ForUser(ex), title, MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ''' <summary>Close the active shift: store counted/expected/variance and stamp ended_at.</summary>
    Private Shared Sub CloseDrawer()
        If _shiftId <= 0 Then
            AppModal.Show("There is no open shift to close.", "Close Drawer",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        ' Commit whatever is in the focused count box first.
        '
        ' Counts persist on Leave, but clicking Close Drawer straight from a box
        ' the cashier just typed into does not always raise Leave before the
        ' click is handled. The typed value is in _denoms either way (TextChanged
        ' keeps it live), so the close itself is correct -- but cash_counts would
        ' miss that last denomination, and the saved breakdown would then not add
        ' up to the counted_cash recorded beside it.
        If _mainContainer IsNot Nothing Then
            Dim frm = _mainContainer.FindForm()
            If frm IsNot Nothing AndAlso TypeOf frm.ActiveControl Is TextBox Then
                frm.ActiveControl = Nothing
            End If
        End If

        ' Re-read the shift figures before computing what gets written.
        '
        ' The panel loads these once and only refreshes on navigation, so a
        ' drawer screen left open while sales continued
        ' elsewhere held a stale _cashSales. Closing from that screen wrote the
        ' stale expected -- and its variance -- into the shift row permanently,
        ' inventing a shortage the cashier could not account for. The figures
        ' are only trustworthy as of this moment, so read them at this moment.
        LoadShiftData()
        If _shiftId <= 0 Then
            AppModal.Show("This shift is no longer open. It may have been closed elsewhere.",
                            "Close Drawer", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            If _mainContainer IsNot Nothing Then LoadCash(_mainContainer)
            Return
        End If

        Dim counted As Decimal = If(_denoms Is Nothing, 0D, _denoms.Sum(Function(d) d.Value * d.Count))
        Dim expected As Decimal = _openingFloat + _cashSales + _cashPaidIn _
                                  - _cashPaidOut - _cashRefunds - _cashDropped
        Dim variance As Decimal = counted - expected

        ' Closing on an uncounted drawer is almost always a forgotten count
        ' rather than a genuinely empty till, and the resulting variance is
        ' recorded permanently. Make them say so deliberately.
        If counted = 0D AndAlso expected <> 0D Then
            If AppModal.Show(
                "No cash has been counted, but " & Fmt.Peso(expected) & " is expected in the drawer." & vbCrLf & vbCrLf &
                "Closing now records a shortage of " & Fmt.Peso(Math.Abs(variance)) & " against your name." & vbCrLf & vbCrLf &
                "Count the drawer first?",
                "Drawer Not Counted", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) = DialogResult.Yes Then Return
        End If

        Dim varianceLine As String
        If variance = 0D Then
            varianceLine = "  Variance:  " & Fmt.Peso(0D) & "  (balanced)"
        ElseIf variance > 0D Then
            varianceLine = "  Variance:  " & Fmt.Peso(variance) & "  (OVER — more cash than expected)"
        Else
            varianceLine = "  Variance:  " & Fmt.Peso(variance) & "  (SHORT — cash missing)"
        End If

        Dim msg As String =
            "Close this shift?" & vbCrLf & vbCrLf &
            "  Expected:  " & Fmt.Peso(expected) & vbCrLf &
            "  Counted:   " & Fmt.Peso(counted) & vbCrLf &
            varianceLine & vbCrLf & vbCrLf &
            "Once closed, this shift can no longer record cash."
        If Not AppModal.Confirm(msg, "Close Drawer", "Close Shift", danger:=True) Then Return

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                ' AND status='Open' makes the close idempotent. Without it a
                ' second close (another window, or a stale screen) overwrote
                ' ended_at and the recorded variance of a shift already closed.
                Dim affected As Integer
                Using cmd As New MySqlCommand(
                    "UPDATE shifts SET ended_at=NOW(), expected_cash=@exp, " &
                    "counted_cash=@cnt, variance=@var, status='Closed' " &
                    "WHERE shift_id=@sid AND status='Open'", conn)
                    cmd.Parameters.AddWithValue("@exp", expected)
                    cmd.Parameters.AddWithValue("@cnt", counted)
                    cmd.Parameters.AddWithValue("@var", variance)
                    cmd.Parameters.AddWithValue("@sid", _shiftId)
                    affected = cmd.ExecuteNonQuery()
                End Using
                ' A counted drawer that disagrees with expected cash is the
                ' headline number of any cash audit, so the variance is recorded
                ' with the close rather than left only on the shift row.
                If affected > 0 Then
                    ActivityLog.Record("SHIFT_CLOSE", "shift", _shiftId,
                        "Expected " & ChrW(8369) & expected.ToString("N2") &
                        ", counted " & ChrW(8369) & counted.ToString("N2") &
                        ", variance " & ChrW(8369) & variance.ToString("N2"))
                End If

                If affected = 0 Then
                    AppModal.Show("This shift has already been closed." & vbCrLf &
                                  "Its recorded count was left untouched.",
                                  "Already Closed", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                    If _mainContainer IsNot Nothing Then LoadCash(_mainContainer)
                    Return
                End If
            End Using

            If _mainContainer IsNot Nothing Then
                LoadCash(_mainContainer)
                Toast.Success(_mainContainer, "Shift closed. Variance " & Fmt.Peso(variance) & ".")
            End If
        Catch ex As Exception
            AppModal.Show("Could not close the drawer:" & Environment.NewLine & ErrorLog.ForUser(ex), "Close Drawer", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ''' <summary>Print the denomination breakdown and reconciliation.</summary>
    Private Shared Sub PrintCount()
        Dim counted As Decimal = If(_denoms Is Nothing, 0D, _denoms.Sum(Function(d) d.Value * d.Count))
        Dim expected As Decimal = _openingFloat + _cashSales + _cashPaidIn _
                                  - _cashPaidOut - _cashRefunds - _cashDropped
        Dim variance As Decimal = counted - expected

        ' The store name and "Cash Drawer Count" are drawn by the header block
        ' from storeName/storeTagline below; repeating them as body lines
        ' printed the title twice.
        Dim lines As New List(Of ReceiptPrinter.RLine)
        lines.Add(New ReceiptPrinter.RLine("Session:", If(_shiftId > 0, "DR-" & _shiftId.ToString("D4"), "—")))
        lines.Add(New ReceiptPrinter.RLine("Cashier:", Session.CurrentFullName))
        lines.Add(New ReceiptPrinter.RLine("Shift opened:",
            If(_shiftStarted <> DateTime.MinValue, _shiftStarted.ToString("MMM d, h:mm tt"), "—")))
        lines.Add(New ReceiptPrinter.RLine("Printed:", DateTime.Now.ToString("MMM d, yyyy h:mm tt")))
        lines.Add(ReceiptPrinter.Divider())
        lines.Add(New ReceiptPrinter.RLine("DENOMINATIONS", , ReceiptPrinter.LineStyle.Section))

        ' Bills before coins, each group high to low -- and each line says
        ' which it is. There is both a 20-peso bill and a 20-peso coin, so
        ' without the suffix the printout showed two identical "P 20.00"
        ' rows and the manager checking it could not tell them apart.
        Dim countedDenoms = If(_denoms Is Nothing,
            New List(Of Denom),
            _denoms.Where(Function(x) x.Count > 0) _
                   .OrderByDescending(Function(x) x.IsBill) _
                   .ThenByDescending(Function(x) x.Value).ToList())

        If countedDenoms.Count = 0 Then
            ' Otherwise the section header sits above nothing and the sheet
            ' looks truncated rather than deliberately empty.
            lines.Add(New ReceiptPrinter.RLine("(drawer not counted)", , ReceiptPrinter.LineStyle.Muted))
        Else
            For Each d In countedDenoms
                lines.Add(New ReceiptPrinter.RLine(
                    "₱ " & d.Value.ToString("N2") & If(d.IsBill, " bill", " coin") & " × " & d.Count.ToString(),
                    "₱ " & (d.Value * d.Count).ToString("N2")))
            Next
        End If

        ' Every term is printed, including the zeros. On screen a hidden zero
        ' row is tidy; on paper it reads as an omission -- the person checking
        ' cannot tell "no pay-outs happened" from "the pay-outs line is
        ' missing", and this sheet exists to be checked.
        ' The one exception is Pay-ins: Cash In was removed (Dec 2026), so the
        ' line prints only for a shift that still has pay-ins from before then.
        lines.Add(ReceiptPrinter.Divider())
        lines.Add(New ReceiptPrinter.RLine("Opening float", "₱ " & _openingFloat.ToString("N2")))
        lines.Add(New ReceiptPrinter.RLine("Cash sales", "+ ₱ " & _cashSales.ToString("N2")))
        If _cashPaidIn <> 0D Then
            lines.Add(New ReceiptPrinter.RLine("Pay-ins (earlier)", "+ ₱ " & _cashPaidIn.ToString("N2")))
        End If
        lines.Add(New ReceiptPrinter.RLine("Pay-outs", "− ₱ " & _cashPaidOut.ToString("N2")))
        lines.Add(New ReceiptPrinter.RLine("Cash refunds", "− ₱ " & _cashRefunds.ToString("N2")))
        lines.Add(New ReceiptPrinter.RLine("Safe drops", "− ₱ " & _cashDropped.ToString("N2")))
        lines.Add(ReceiptPrinter.Divider())
        lines.Add(New ReceiptPrinter.RLine("Expected", "₱ " & expected.ToString("N2"), ReceiptPrinter.LineStyle.Bold))
        lines.Add(New ReceiptPrinter.RLine("Counted", "₱ " & counted.ToString("N2"), ReceiptPrinter.LineStyle.Bold))

        ' A bare "₱ 12,000.00" on the variance line does not say whether the
        ' drawer was over or short -- the one thing this sheet is checked for.
        Dim varWord As String
        If variance = 0D Then
            varWord = "₱ 0.00  BALANCED"
        ElseIf variance > 0D Then
            varWord = "+ ₱ " & variance.ToString("N2") & "  OVER"
        Else
            varWord = "− ₱ " & Math.Abs(variance).ToString("N2") & "  SHORT"
        End If
        lines.Add(New ReceiptPrinter.RLine("Variance", varWord, ReceiptPrinter.LineStyle.Bold))

        ReceiptPrinter.Preview("Cash Drawer Count", lines,
                               receiptNo:="DR-" & _shiftId.ToString("D4"),
                               storeName:=StoreSettings.StoreName.ToUpper(),
                               storeTagline:="Cash Drawer Count",
                               [internal]:=True)
    End Sub

    ''' <summary>Modal amount + note prompt. Returns (ok, amount, note).</summary>
    Private Shared Function PromptAmount(title As String, notePrompt As String,
                                         Optional tone As Tone = Tone.Brand,
                                         Optional glyph As String = Nothing) _
                                         As (ok As Boolean, amount As Decimal, note As String)
        Dim dlg As New DialogShell(title, 380, tone, If(glyph, Icons.Calculator),
                                   If(_shiftId > 0, "Recorded against shift DR-" & _shiftId.ToString("D4"), ""))
        Using f As Form = dlg.Form
            Dim bw As Integer = dlg.BodyWidth
            Dim txtAmt As New AppTextBox With {
                .Label = "Amount (" & Fmt.PesoSign & ")", .Location = New Point(0, 0), .Width = 180, .Text = "0.00"}
            Dim txtNote As New AppTextBox With {
                .Label = notePrompt, .Location = New Point(0, txtAmt.Bottom + Theme.S1), .Width = bw}
            AddHandler txtAmt.TextChanged, Sub() txtAmt.ErrorText = ""
            AddHandler txtAmt.Field.Enter, Sub() txtAmt.Field.SelectAll()

            Dim amt As Decimal = 0
            dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
            Dim btnOk = dlg.AddButton("Record", ButtonVariant.Primary)

            ' The TryParse result was discarded, so unparseable text silently
            ' became 0 and was returned as a success. "abc" was caught later by
            ' the caller's <= 0 check, but a typo like "50x" or a stray keystroke
            ' produced a confidently wrong amount with no complaint. Reject text
            ' that is not a number rather than guessing what it meant -- now
            ' under the field, so the cashier can fix it without starting over.
            AddHandler btnOk.Click,
                Sub()
                    Dim raw As String = txtAmt.Text.Replace(Fmt.PesoSign, "").Replace(",", "").Trim()
                    If Not Decimal.TryParse(raw, amt) Then
                        txtAmt.ErrorText = "Not a valid amount. Enter digits only, for example 500.00"
                        txtAmt.Field.Focus()
                        Return
                    End If
                    If Decimal.Round(amt, 2) <= 0D Then
                        txtAmt.ErrorText = "Enter an amount greater than zero."
                        txtAmt.Field.Focus()
                        Return
                    End If
                    f.DialogResult = DialogResult.OK
                    f.Close()
                End Sub

            dlg.Body.Controls.AddRange({txtAmt, txtNote})
            dlg.Finish(txtNote.Bottom)
            AddHandler f.Shown, Sub() txtAmt.Field.Focus()

            If f.ShowDialog() <> DialogResult.OK Then Return (False, 0D, "")
            Return (True, Decimal.Round(amt, 2), txtNote.Text.Trim())
        End Using
    End Function

    ' =========================================================================
    '  3. OPERATIONS BAR
    ' =========================================================================
    Private Shared Function BuildOpsBar() As Control
        Dim host As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Padding = New Padding(0, Theme.S3, 0, 0)}
        ' Three buttons, not four.
        '
        ' NO SALE was removed: it opened a message box and wrote nothing. There
        ' is no cash drawer hardware wired to this system, so it was not opening
        ' a drawer either -- it only claimed to. A control that looks like the
        ' other three and does none of what they do is worse than no control,
        ' because it teaches the cashier that pressing it accomplished something.
        ' If a physical drawer kick is ever added, this is where it belongs,
        ' together with a cash_movements-style row so the open is auditable.
        '
        ' CASH IN was removed (Dec 2026): the change fund is the opening float,
        ' counted when the shift starts. The 'PayIn' movement type stays in the
        ' database (the Accountant ledger reads it), and pay-ins recorded before
        ' then still count in the EXPECTED figure.
        Dim layout As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1,
            .BackColor = Theme.Clear, .Margin = New Padding(0), .Padding = New Padding(0)
        }
        For i = 0 To 1
            layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50.0F))
        Next
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        Dim btnOut = MakeBarBtn("Cash Out", ButtonVariant.Secondary, Icons.Minus, 0, AppButtonSize.PosPay,
                                "Record cash paid out of the drawer")
        Dim btnDrop = MakeBarBtn("Drop to Safe", ButtonVariant.Secondary, Icons.Lock, Theme.S2, AppButtonSize.PosPay,
                                 "Record cash moved from the drawer to the safe")

        AddHandler btnOut.Click, Sub() CashMovement("PayOut", "Cash Out", "Reason for paying out")
        AddHandler btnDrop.Click, Sub() CashMovement("Drop", "Drop to Safe", "Note (e.g. envelope #)")

        layout.Controls.Add(btnOut, 0, 0)
        layout.Controls.Add(btnDrop, 1, 0)

        host.Controls.Add(layout)
        Return host
    End Function

    Private Shared Function MakeBarBtn(text As String, kind As ButtonVariant, glyph As String, leftMargin As Integer,
                                       size As AppButtonSize, tip As String) As AppButton
        Dim btn As New AppButton With {
            .Text = text, .Kind = kind, .Glyph = glyph, .ButtonSize = size,
            .Dock = DockStyle.Fill, .Margin = New Padding(leftMargin, 0, 0, 0)
        }
        Tips.Set(btn, tip)
        Return btn
    End Function

    ' =========================================================================
    '  4. ACTION BAR
    ' =========================================================================
    Private Shared Function BuildActionBar() As Control
        Dim host As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.Clear, .Padding = New Padding(0, Theme.S2, 0, 0)}
        Dim layout As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 3, .RowCount = 1,
            .BackColor = Theme.Clear, .Margin = New Padding(0), .Padding = New Padding(0)
        }
        layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 26.0F))
        layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 30.0F))
        layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 44.0F))
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))

        ' RESET COUNT — zero all denominations and re-save to DB
        Dim btnReset = MakeBarBtn("Reset Count", ButtonVariant.DangerGhost, Icons.Sync, 0, AppButtonSize.PosAction,
                                  "Set every denomination count back to zero")
        AddHandler btnReset.Click,
            Sub()
                If AppModal.Confirm("Reset all denomination counts to zero?" & Environment.NewLine &
                                    "Every saved count for this shift goes back to zero.",
                                    "Reset Count", "Reset", danger:=True) Then
                    For Each d In _denoms
                        d.Count = 0
                        SaveDenomCount(d)
                    Next
                    Recalc()
                    ' Rebuild the drawer UI by reloading
                    If _mainContainer IsNot Nothing Then LoadCash(_mainContainer)
                End If
            End Sub

        layout.Controls.Add(btnReset, 0, 0)

        Dim btnPrint = MakeBarBtn("Print Count", ButtonVariant.Secondary, Icons.Print, Theme.S2, AppButtonSize.PosAction,
                                  "Preview and print the denomination count and reconciliation")
        AddHandler btnPrint.Click, Sub() PrintCount()
        layout.Controls.Add(btnPrint, 1, 0)

        Dim btnClose = MakeBarBtn("Close Drawer", ButtonVariant.Primary, Icons.Lock, Theme.S2, AppButtonSize.PosAction,
                                  "Record the count and close this shift")
        AddHandler btnClose.Click, Sub() CloseDrawer()
        layout.Controls.Add(btnClose, 2, 0)

        host.Controls.Add(layout)
        Return host
    End Function


    ' =========================================================================
    '  DRAWER DENOMINATIONS — structure is fixed; counts loaded from DB
    ' =========================================================================
    Private Shared Function GetDrawer() As List(Of Denom)
        Dim denoms As New List(Of Denom) From {
            New Denom With {.Value = 1000D, .Count = 0, .IsBill = True},
            New Denom With {.Value = 500D, .Count = 0, .IsBill = True},
            New Denom With {.Value = 200D, .Count = 0, .IsBill = True},
            New Denom With {.Value = 100D, .Count = 0, .IsBill = True},
            New Denom With {.Value = 50D, .Count = 0, .IsBill = True},
            New Denom With {.Value = 20D, .Count = 0, .IsBill = True},
            New Denom With {.Value = 20D, .Count = 0, .IsBill = False},
            New Denom With {.Value = 10D, .Count = 0, .IsBill = False},
            New Denom With {.Value = 5D, .Count = 0, .IsBill = False},
            New Denom With {.Value = 1D, .Count = 0, .IsBill = False},
            New Denom With {.Value = 0.25D, .Count = 0, .IsBill = False}
        }

        If _shiftId <= 0 Then Return denoms

        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT denomination, is_bill, qty FROM cash_counts WHERE shift_id=@sid", conn)
                    cmd.Parameters.AddWithValue("@sid", _shiftId)

                    ' Keyed on the TYPED pair, not on formatted strings.
                    '
                    ' This previously built the key with .ToString() on both
                    ' sides, which never matched: denomination is decimal(7,2),
                    ' so MySQL returns "1000.00" while the in-memory literal
                    ' 1000D formats as "1000". Every whole-peso denomination
                    ' failed to load, so a saved count silently came back as
                    ' zero on every refresh -- and CloseDrawer would then record
                    ' counted=0 against a real expected figure, writing a fake
                    ' shortage into the shift's permanent audit record.
                    ' is_bill was equally fragile: "True" only if the driver
                    ' hands back a Boolean, "1" if it hands back the raw tinyint.
                    ' A Decimal/Boolean tuple compares by value and sidesteps
                    ' both formatting questions entirely.
                    Dim counts As New Dictionary(Of Tuple(Of Decimal, Boolean), Integer)
                    Using rdr = cmd.ExecuteReader()
                        While rdr.Read()
                            Dim denom As Decimal = Convert.ToDecimal(rdr("denomination"))
                            Dim isBill As Boolean = Convert.ToBoolean(rdr("is_bill"))
                            counts(Tuple.Create(denom, isBill)) = Convert.ToInt32(rdr("qty"))
                        End While
                    End Using
                    For Each d In denoms
                        Dim qty As Integer
                        If counts.TryGetValue(Tuple.Create(d.Value, d.IsBill), qty) Then d.Count = qty
                    Next
                End Using
            End Using
        Catch ex As Exception
            ' A failure here means the on-screen counts silently disagree with
            ' what the drawer actually holds, which is the one thing this screen
            ' exists to get right. Surface it rather than showing a zeroed drawer
            ' that looks like a legitimate count.
            ErrorLog.Write("GetDrawer error", ex)
            AppModal.Show("The saved denomination counts could not be loaded:" & Environment.NewLine & Environment.NewLine & ErrorLog.ForUser(ex) & Environment.NewLine & Environment.NewLine &
                          "The drawer is showing zero for every denomination. Re-count before closing the drawer.",
                          "Counts Not Loaded", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        End Try

        Return denoms
    End Function

End Class