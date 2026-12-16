Imports System.Drawing
Imports System.Windows.Forms

' =============================================================================
'  OpeningCashModal - the drawer count at the START of a shift.
'
'  The opening cash used to be one number typed into a prompt, checked against
'  nothing. A cashier could take ₱500 out of a drawer the last shift left at
'  ₱1,000 and simply declare ₱500 -- the shortage vanished before the shift
'  began, and the previous cashier's clean close hid it.
'
'  Now the cashier counts bills and coins (the same denominations as the Cash
'  Drawer) and the window shows what the LAST shift left:
'
'    less than that   -> the shift cannot start (recount; cash that leaves the
'                        drawer must go through Drop to Safe before closing)
'    the same or more -> it starts; cash ADDED to the drawer is allowed and
'                        recorded on the shift by the caller.
'
'  The X (or Esc) leaves without counting, after a question. No shift is
'  opened and the caller goes back to the log-in screen, so closing this
'  window can never be a way to sell without a counted drawer.
' =============================================================================
Public Module OpeningCashModal

    Public Class Result
        Public Counted As Decimal
    End Class

    Private ReadOnly Peso As String = Fmt.PesoSign

    Private Const CARD_W As Integer = 560

    ' expected: what the last shift on this register left (Nothing = no earlier
    ' count to compare with). lastInfo: who left it and when, for the header.
    Public Function Show(expected As Decimal?, lastInfo As String) As Result
        Dim getResult As Func(Of Result) = Nothing
        Dim f As Form = Build(expected, lastInfo, getResult)
        Try
            Dim owner As Form = Form.ActiveForm
            If owner Is Nothing OrElse owner Is f Then
                f.StartPosition = FormStartPosition.CenterScreen
                f.ShowDialog()
            Else
                f.ShowDialog(owner)
            End If
            ' Nothing when the cashier left with the X (or Windows is shutting
            ' down): the caller then opens no shift.
            Return getResult()
        Finally
            f.Dispose()
        End Try
    End Function

    ' Builds the window without showing it. getResult returns Nothing until
    ' Start Shift has been accepted. Separate from Show so the check can be
    ' exercised without putting a window on screen.
    Public Function Build(expected As Decimal?, lastInfo As String,
                          ByRef getResult As Func(Of Result)) As Form
        Dim bills() As Decimal = {1000D, 500D, 200D, 100D, 50D, 20D}
        Dim coins() As Decimal = {20D, 10D, 5D, 1D, 0.25D}
        Dim boxes As New List(Of (value As Decimal, box As TextBox))

        Dim dlg As New DialogShell("Start of Shift", CARD_W, Tone.Brand, Icons.Calculator,
                                   "Count the drawer before the first sale")
        Dim f As Form = dlg.Form
        Dim bw As Integer = dlg.BodyWidth
        dlg.AddCloseButton("Close without starting the shift (Esc)")

        ' What the last shift left, on a light band at the top: it is the
        ' figure this count is checked against.
        Dim lastText As String = If(expected.HasValue,
                       "The last shift left " & Fmt.Peso(expected.Value) & " in the drawer" &
                       If(lastInfo <> "", " (" & lastInfo & ")", "") & ".",
                       "No earlier shift count to compare with." & If(lastInfo <> "", " " & lastInfo, ""))
        Dim lblLast As New Label With {
            .Text = lastText, .Font = Theme.FontBodyStrong, .ForeColor = Theme.Brand800,
            .AutoSize = False, .Size = New Size(bw, 40), .Location = New Point(0, 0),
            .BackColor = Theme.Clear, .Padding = New Padding(Theme.S3, 0, Theme.S3, 0),
            .TextAlign = ContentAlignment.MiddleLeft, .UseMnemonic = False
        }
        Dim lastBand As New Panel With {.Location = New Point(0, 0), .Size = New Size(bw, 40), .BackColor = Theme.Clear}
        AddHandler lastBand.Paint,
            Sub(s As Object, e As PaintEventArgs)
                Surface.HighQuality(e.Graphics)
                Surface.Fill(e.Graphics, New Rectangle(0, 0, lastBand.Width - 1, lastBand.Height - 1), Theme.RadiusMd, Theme.Brand50)
            End Sub
        lblLast.Location = New Point(0, 0)
        lastBand.Controls.Add(lblLast)

        Dim lblHow As New Label With {
            .Text = "Count every bill and coin now in the drawer and type how many of each.",
            .Font = Theme.FontSmall, .ForeColor = Theme.N600, .AutoSize = True,
            .Location = New Point(0, lastBand.Bottom + Theme.S2), .BackColor = Theme.Clear
        }
        dlg.Body.Controls.AddRange({lastBand, lblHow})

        ' Two columns: bills left, coins right.
        Dim rowH As Integer = Theme.Dense(38, 35)
        Dim fieldH As Integer = Theme.ButtonSmH
        Dim gridTop As Integer = lblHow.Bottom + Theme.S3
        Dim colGap As Integer = Theme.S5
        Dim colW As Integer = (bw - colGap) \ 2
        Dim addColumn =
            Sub(caption As String, values() As Decimal, x As Integer)
                Dim hdr = TableStyle.HeaderLabel(caption)
                hdr.Location = New Point(x, gridTop)
                hdr.Size = New Size(colW, 18)
                dlg.Body.Controls.Add(hdr)
                Dim y As Integer = gridTop + 22
                For Each v In values
                    Dim chipText As String = Peso & If(v < 1D, v.ToString("0.00"), v.ToString("N0"))
                    Dim chip As New Panel With {.Size = New Size(72, Theme.BadgeH + 4), .BackColor = Theme.Clear}
                    chip.Location = New Point(x, y + (rowH - chip.Height) \ 2)
                    AddHandler chip.Paint,
                        Sub(s As Object, e As PaintEventArgs)
                            Surface.HighQuality(e.Graphics)
                            Dim r As New Rectangle(0, 0, chip.Width - 1, chip.Height - 1)
                            Surface.Fill(e.Graphics, r, Theme.RadiusSm, Theme.Brand50)
                            TextRenderer.DrawText(e.Graphics, chipText, Theme.FontBodyStrong, r, Theme.Brand800,
                                TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPrefix)
                        End Sub

                    ' Stepper pill (Dec 2026): − [count] +, one rounded border,
                    ' the same control idea as the Cash Count rows. The box is
                    ' still a TextBox, so the whole drawer can be typed.
                    Dim btnW As Integer = fieldH
                    Dim numW As Integer = 46
                    Dim pill As New Panel With {.Size = New Size(btnW * 2 + numW, fieldH), .BackColor = Theme.Clear}
                    pill.Location = New Point(x + colW - pill.Width, y + (rowH - fieldH) \ 2)
                    Dim tb As New TextBox With {
                        .Font = Theme.Semibold(10.5F), .Width = numW - 4, .Text = "0",
                        .TextAlign = HorizontalAlignment.Center, .MaxLength = 5,
                        .BorderStyle = BorderStyle.None, .BackColor = Theme.N0, .ForeColor = Theme.N900}
                    tb.Location = New Point(btnW + 2, (fieldH - tb.Height) \ 2 + 1)
                    Dim bump As Action(Of Integer) =
                        Sub(d As Integer)
                            Dim n As Integer
                            Integer.TryParse(tb.Text, n)
                            tb.Text = Math.Max(0, Math.Min(99999, n + d)).ToString()
                            tb.Focus()
                            tb.SelectAll()
                        End Sub
                    ' Buttons sit 3px inside the pill so they never cover its border.
                    Dim bs As Integer = fieldH - 6
                    Dim btnMinus = AppButton.IconOnly(Icons.Minus, "One less", ButtonVariant.Ghost, Sub() bump(-1), bs)
                    Dim btnPlus = AppButton.IconOnly(Icons.Add, "One more", ButtonVariant.Ghost, Sub() bump(1), bs)
                    For Each b In {btnMinus, btnPlus}
                        b.TabStop = False          ' Tab / Enter walk the counts only
                        b.SurfaceColor = Theme.N0
                        b.Radius = Theme.RadiusSm
                    Next
                    btnMinus.Location = New Point(3, 3)
                    btnPlus.Location = New Point(pill.Width - 3 - bs, 3)
                    pill.Controls.AddRange({btnMinus, tb, btnPlus})
                    AddHandler pill.Paint,
                        Sub(s As Object, e As PaintEventArgs)
                            Surface.HighQuality(e.Graphics)
                            Dim r As New Rectangle(0, 0, pill.Width - 1, pill.Height - 1)
                            Surface.Fill(e.Graphics, r, Theme.RadiusMd, Theme.N0)
                            Surface.Stroke(e.Graphics, r, Theme.RadiusMd, If(tb.Focused, Theme.Brand600, Theme.N400),
                                           If(tb.Focused, 1.5F, 1.0F))
                        End Sub
                    AddHandler pill.Click, Sub() tb.Focus()
                    AddHandler tb.GotFocus, Sub() pill.Invalidate()
                    AddHandler tb.LostFocus, Sub() pill.Invalidate()

                    ' This row's value (count x denomination), small, before the pill.
                    Dim lblSub As New Label With {
                        .Font = Theme.FontSmall, .ForeColor = Theme.N500, .AutoSize = False,
                        .TextAlign = ContentAlignment.MiddleRight, .BackColor = Theme.Clear,
                        .Size = New Size(pill.Left - chip.Right - Theme.S2 * 2, rowH),
                        .Location = New Point(chip.Right + Theme.S2, y), .UseMnemonic = False}
                    Dim denom As Decimal = v
                    AddHandler tb.TextChanged,
                        Sub()
                            Dim n As Integer
                            Integer.TryParse(tb.Text, n)
                            lblSub.Text = If(n > 0, "= " & Peso & (denom * n).ToString("#,##0.##"), "")
                        End Sub

                    ' Whole numbers only: a count of notes cannot be fractional.
                    AddHandler tb.KeyPress,
                        Sub(s As Object, e As KeyPressEventArgs)
                            If Not Char.IsDigit(e.KeyChar) AndAlso Not Char.IsControl(e.KeyChar) Then e.Handled = True
                        End Sub
                    ' Enter moves to the next count, so the whole drawer is typed
                    ' from the keyboard. (It never starts the shift by accident.)
                    ' Up / Down step the count, like the − and + buttons.
                    AddHandler tb.KeyDown,
                        Sub(s As Object, e As KeyEventArgs)
                            If e.KeyCode = Keys.Enter Then
                                e.SuppressKeyPress = True
                                f.SelectNextControl(tb, True, True, True, True)
                            ElseIf e.KeyCode = Keys.Up Then
                                e.SuppressKeyPress = True : bump(1)
                            ElseIf e.KeyCode = Keys.Down Then
                                e.SuppressKeyPress = True : bump(-1)
                            End If
                        End Sub
                    AddHandler tb.Enter, Sub() tb.SelectAll()
                    dlg.Body.Controls.AddRange({chip, lblSub, pill})
                    boxes.Add((v, tb))
                    y += rowH
                Next
            End Sub
        addColumn("Bills", bills, 0)
        addColumn("Coins", coins, colW + colGap)

        ' Counted total, large, with a plain-words comparison under it.
        ' On a soft band, like the Cash Count footer: caption left, the
        ' figure right, the comparison underneath.
        Dim totalTop As Integer = gridTop + 22 + bills.Length * rowH + Theme.S3
        Dim band As New Panel With {.Location = New Point(0, totalTop), .Size = New Size(bw, 74), .BackColor = Theme.Clear}
        AddHandler band.Paint,
            Sub(s As Object, e As PaintEventArgs)
                Surface.HighQuality(e.Graphics)
                Dim r As New Rectangle(0, 0, band.Width - 1, band.Height - 1)
                Surface.Fill(e.Graphics, r, Theme.RadiusMd, Theme.N25)
                Surface.Stroke(e.Graphics, r, Theme.RadiusMd, Theme.N150)
            End Sub
        Dim lblTotalCap As New Label With {
            .Text = "COUNTED", .Font = Theme.FontH3, .ForeColor = Theme.N600,
            .AutoSize = True, .Location = New Point(Theme.S3, Theme.S3 + 6), .BackColor = Theme.Clear}
        Dim lblTotal As New Label With {
            .Font = Theme.FontDisplayKpi, .ForeColor = Theme.N900, .TextAlign = ContentAlignment.MiddleRight,
            .AutoSize = False, .Size = New Size(bw - 140 - Theme.S3, 36), .Location = New Point(140, Theme.S2),
            .BackColor = Theme.Clear, .UseMnemonic = False}
        Dim lblDiff As New Label With {
            .Font = Theme.FontSmall, .AutoSize = False,
            .Size = New Size(bw - Theme.S3 * 2, 20), .Location = New Point(Theme.S3, lblTotal.Bottom + 2),
            .BackColor = Theme.Clear, .UseMnemonic = False}
        band.Controls.AddRange({lblTotalCap, lblTotal, lblDiff})
        dlg.Body.Controls.Add(band)

        ' The "cannot start" message is a danger banner, so a blocked start
        ' reads as blocked. Its space is kept even when empty, so the window
        ' does not jump when it appears.
        Dim errText As String = ""
        Dim errBand As New Panel With {
            .Size = New Size(bw, 44), .Location = New Point(0, band.Bottom + Theme.S2),
            .BackColor = Theme.Clear}
        AddHandler errBand.Paint,
            Sub(s As Object, e As PaintEventArgs)
                If errText = "" Then Return
                Dim g = e.Graphics
                Surface.HighQuality(g)
                Dim r As New Rectangle(0, 0, errBand.Width - 1, errBand.Height - 1)
                Surface.Fill(g, r, Theme.RadiusMd, Theme.DangerBg)
                Surface.Stroke(g, r, Theme.RadiusMd, Theme.DangerBorder)
                Icons.Draw(g, Icons.ErrorBadge, New Rectangle(Theme.S3, 0, 16, r.Height), Theme.DangerText, 14)
                TextRenderer.DrawText(g, errText, Theme.FontBodyStrong,
                    New Rectangle(Theme.S3 + 24, 2, r.Width - Theme.S3 - 24 - Theme.S3, r.Height - 4), Theme.DangerText,
                    TextFormatFlags.Left Or TextFormatFlags.VerticalCenter Or TextFormatFlags.WordBreak Or TextFormatFlags.NoPrefix)
            End Sub
        Dim setError As Action(Of String) =
            Sub(msg As String)
                errText = If(msg, "")
                errBand.Invalidate()
            End Sub
        dlg.Body.Controls.Add(errBand)

        Dim counted = Function() As Decimal
                          Dim sum As Decimal = 0D
                          For Each b In boxes
                              Dim n As Integer
                              If Integer.TryParse(b.box.Text, n) Then sum += b.value * n
                          Next
                          Return sum
                      End Function

        Dim difference = Function() As Decimal
                             Return If(expected.HasValue, counted() - expected.Value, 0D)
                         End Function

        Dim refresh As Action =
            Sub()
                lblTotal.Text = Fmt.Peso(counted())
                Dim d As Decimal = difference()
                If Not expected.HasValue Then
                    lblDiff.Text = "Nothing to compare with - this count becomes the starting cash."
                    lblDiff.ForeColor = Theme.N600
                ElseIf d = 0D Then
                    lblDiff.Text = "Matches what the last shift left."
                    lblDiff.ForeColor = Theme.SuccessText
                ElseIf d < 0D Then
                    lblDiff.Text = Fmt.Peso(Math.Abs(d)) & " short compared with what the last shift left."
                    lblDiff.ForeColor = Theme.DangerText
                Else
                    lblDiff.Text = Fmt.Peso(d) & " added on top of what the last shift left."
                    lblDiff.ForeColor = Theme.WarningText
                End If
                setError("")
            End Sub
        For Each b In boxes
            AddHandler b.box.TextChanged, Sub() refresh()
        Next

        Dim out As Result = Nothing
        Dim btnOk = dlg.AddButton("Start Shift", ButtonVariant.Primary)
        btnOk.Glyph = Icons.Check
        AddHandler btnOk.Click,
            Sub()
                Dim total As Decimal = counted()
                ' Never less than the last shift left. Cash may be added to the
                ' drawer, but none may leave it between shifts.
                If difference() < 0D Then
                    setError("You cannot start with less than " & Fmt.Peso(expected.Value) &
                             ". Recount the drawer. If cash is really missing, call the admin.")
                    boxes(0).box.Focus()
                    Return
                End If
                If total = 0D AndAlso AppModal.Show(
                        "You counted " & Fmt.Peso(0D) & ". Start the shift with an EMPTY drawer?",
                        "Empty Drawer", MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then
                    Return
                End If
                out = New Result With {.Counted = total}
                f.Close()
            End Sub

        dlg.Finish(errBand.Bottom)
        ' Enter moves between the count boxes; the shift starts only on a click
        ' (or Space on the focused button), as before.
        f.AcceptButton = Nothing

        ' X, Esc and Alt+F4 all ask here. Leaving opens no shift.
        AddHandler f.FormClosing,
            Sub(s As Object, e As FormClosingEventArgs)
                If out IsNot Nothing OrElse e.CloseReason <> CloseReason.UserClosing Then Return
                If Not AppModal.Confirm(
                        "The drawer has not been counted, so no shift will start." & Environment.NewLine &
                        "You will go back to the log-in screen.",
                        caption:="Close without starting the shift?",
                        confirmText:="Back to Log In", danger:=False,
                        cancelText:="Keep Counting") Then e.Cancel = True
            End Sub
        AddHandler f.Shown, Sub() boxes(0).box.Focus()
        refresh()

        getResult = Function() out
        Return f
    End Function

End Module
