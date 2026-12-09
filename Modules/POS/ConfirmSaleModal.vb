Imports System.Drawing
Imports System.Windows.Forms

Public Module ConfirmSaleModal

    Private Const CARD_W As Integer = 400

    ' Returns True if the cashier confirmed (Yes), False if cancelled/closed.
    Public Function Show(methodName As String,
                         grandTotal As Decimal,
                         tendered As Decimal,
                         changeDue As Decimal,
                         referenceNo As String,
                         Optional chequeAccountName As String = "") As Boolean

        Dim title As String = If(methodName = "Cash", "Confirm Cash Sale",
                              If(methodName = "Card", "Confirm Card Sale", "Confirm " & methodName & " Sale"))
        Dim look = PaymentPromptModal.MethodLook(methodName)
        Dim dlg As New DialogShell(title, CARD_W, look.tone, look.glyph, "Check the figures, then post the sale")
        Dim f As Form = dlg.Form
        Dim bw As Integer = dlg.BodyWidth

        ' === Summary rows ===
        Dim rows As New List(Of (label As String, val As String))
        rows.Add(("Payment method", methodName))
        rows.Add(("Grand total", Fmt.Peso(grandTotal)))
        If methodName = "Cash" Then
            rows.Add(("Amount tendered", Fmt.Peso(tendered)))
        ElseIf Not String.IsNullOrEmpty(chequeAccountName) Then
            rows.Add(("Account name", chequeAccountName))
            rows.Add(("Check no.", referenceNo))
        Else
            rows.Add(("Reference no.", referenceNo))
        End If

        Dim y As Integer = 0
        Dim rowH As Integer = Theme.Dense(32, 30)
        For Each rw In rows
            Dim lbl As New Label With {
                .Text = rw.label, .Font = Theme.FontBody, .ForeColor = Theme.N600,
                .AutoSize = False, .Location = New Point(0, y), .Size = New Size(150, rowH),
                .BackColor = Theme.Clear, .TextAlign = ContentAlignment.MiddleLeft
            }
            Dim valLbl As New Label With {
                .Text = rw.val, .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900,
                .AutoSize = False, .Location = New Point(150, y), .Size = New Size(bw - 150, rowH),
                .BackColor = Theme.Clear, .TextAlign = ContentAlignment.MiddleRight,
                .UseMnemonic = False, .AutoEllipsis = True
            }
            dlg.Body.Controls.AddRange({lbl, valLbl})
            y += rowH
        Next

        ' The one figure the cashier acts on, large on the light brand band:
        ' the change to hand back for cash, the amount charged otherwise.
        Dim bandH As Integer = Theme.Dense(56, 50)
        Dim band As New Panel With {.Location = New Point(0, y + Theme.S2), .Size = New Size(bw, bandH), .BackColor = Theme.Clear}
        Dim bandCaption As String = If(methodName = "Cash", "Change due", "Amount charged")
        Dim bandValue As String = Fmt.Peso(If(methodName = "Cash", changeDue, grandTotal))
        AddHandler band.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                Surface.HighQuality(g)
                Dim r As New Rectangle(0, 0, band.Width - 1, band.Height - 1)
                Surface.Fill(g, r, Theme.RadiusMd, Theme.Brand50)
                TextRenderer.DrawText(g, bandCaption, Theme.Semibold(10.5F), New Rectangle(Theme.S4, 0, r.Width / 2, r.Height),
                                      Theme.Brand800, Surface.TextLeft)
                TextRenderer.DrawText(g, bandValue, Theme.FontDisplayKpi, New Rectangle(r.Width \ 3, 0, r.Width - r.Width \ 3 - Theme.S4, r.Height),
                                      Theme.Brand800, TextFormatFlags.Right Or TextFormatFlags.VerticalCenter Or TextFormatFlags.SingleLine Or TextFormatFlags.NoPrefix)
            End Sub

        Dim lblQuestion As New Label With {
            .Text = "Post this sale?", .Font = Theme.FontSmall, .ForeColor = Theme.N500,
            .AutoSize = False, .Location = New Point(0, band.Bottom + Theme.S3), .Size = New Size(bw, 18),
            .BackColor = Theme.Clear
        }
        dlg.Body.Controls.AddRange({band, lblQuestion})

        ' === Buttons ===
        dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
        Dim btnOk = dlg.AddButton("Confirm Sale", ButtonVariant.Primary, DialogResult.OK)
        btnOk.Glyph = Icons.Check
        dlg.Finish(lblQuestion.Bottom)
        AddHandler f.Shown, Sub() btnOk.Focus()

        Dim result As DialogResult
        Try
            Dim owner As Form = Form.ActiveForm
            If owner Is Nothing OrElse owner Is f Then
                f.StartPosition = FormStartPosition.CenterScreen
                result = f.ShowDialog()
            Else
                result = f.ShowDialog(owner)
            End If
            Return result = DialogResult.OK
        Finally
            f.Dispose()
        End Try
    End Function

End Module
