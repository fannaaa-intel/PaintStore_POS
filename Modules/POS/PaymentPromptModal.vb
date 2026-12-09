Imports System.Drawing
Imports System.Windows.Forms

Public Module PaymentPromptModal

    Public Enum FieldKind
        AmountTendered
        ReferenceNumber
    End Enum

    Private Const CARD_W As Integer = 400

    ' E-Wallet and cheque numbers: digits only, this many (Dec 2026).
    Public Const RefMinDigits As Integer = 6
    Public Const RefMaxDigits As Integer = 20

    Public Function IsValidDigitRef(value As String) As Boolean
        If value Is Nothing Then Return False
        If value.Length < RefMinDigits OrElse value.Length > RefMaxDigits Then Return False
        For Each ch In value
            If ch < "0"c OrElse ch > "9"c Then Return False
        Next
        Return True
    End Function

    ' Makes a TextBox take digits 0-9 only: other keys are refused as they are
    ' typed, and anything pasted is stripped back to its digits. Used here and
    ' by ChequePromptModal for the check number.
    Public Sub RestrictToDigits(txt As TextBox, maxLen As Integer)
        ' Room for a pasted number with spaces or dashes; the digits are then
        ' kept and capped at maxLen below.
        txt.MaxLength = maxLen + 20
        AddHandler txt.KeyPress,
            Sub(s As Object, e As KeyPressEventArgs)
                If Char.IsControl(e.KeyChar) Then Return       ' backspace, Ctrl+V etc.
                If e.KeyChar >= "0"c AndAlso e.KeyChar <= "9"c Then Return
                e.Handled = True
            End Sub
        Dim busy As Boolean = False
        AddHandler txt.TextChanged,
            Sub()
                If busy Then Return
                Dim clean As New System.Text.StringBuilder()
                For Each ch In txt.Text
                    If ch >= "0"c AndAlso ch <= "9"c Then clean.Append(ch)
                Next
                If clean.Length > maxLen Then clean.Length = maxLen
                If clean.ToString() = txt.Text Then Return
                busy = True
                Dim caret As Integer = Math.Min(txt.SelectionStart, clean.Length)
                txt.Text = clean.ToString()
                txt.SelectionStart = caret
                busy = False
            End Sub
    End Sub

    ''' <summary>Chip tone and glyph for a payment method.</summary>
    Friend Function MethodLook(methodName As String) As (tone As Tone, glyph As String)
        Select Case methodName
            Case "Cash" : Return (Tone.Success, Icons.Calculator)
            Case "Card" : Return (Tone.Info, Icons.Card)
            Case "Cheque" : Return (Tone.Neutral, Icons.Document)
            Case Else : Return (Tone.Brand, Icons.Phone)
        End Select
    End Function

    Public Function Show(methodName As String,
                         grandTotal As Decimal,
                         kind As FieldKind,
                         Optional defaultValue As String = "",
                         Optional digitsOnly As Boolean = False) As String

        Dim title As String = If(methodName = "Cash", "Cash Payment",
                              If(methodName = "Card", "Card Payment", methodName & " Payment"))
        Dim look = MethodLook(methodName)
        Dim dlg As New DialogShell(title, CARD_W, look.tone, look.glyph, "Grand total " & Fmt.Peso(grandTotal))
        Dim f As Form = dlg.Form
        Dim bw As Integer = dlg.BodyWidth

        ' === Field ===
        Dim fieldLabel As String = If(kind = FieldKind.AmountTendered, "Amount tendered",
            If(methodName = "Card", "Card approval / reference no.", methodName & " reference no."))
        Dim lblField = DialogShell.FieldLabel(fieldLabel, 0, 0)

        ' A large field: this is the one number the cashier types on a sale, so
        ' it gets the bigger figure size, in the standard field style (N400
        ' border, Brand600 + glow on focus).
        Dim fieldBoxH As Integer = Theme.Dense(52, 48)
        Dim fieldBox As New Panel With {.Location = New Point(0, 20), .Size = New Size(bw, fieldBoxH), .BackColor = Theme.Clear, .Cursor = Cursors.IBeam}
        Dim focused As Boolean = False
        AddHandler fieldBox.Paint,
            Sub(s, e)
                Dim g = e.Graphics
                Surface.HighQuality(g)
                Dim rect As New Rectangle(2, 2, fieldBox.Width - 5, fieldBox.Height - 5)
                If focused Then Surface.Stroke(g, Rectangle.Inflate(rect, 1, 1), Theme.RadiusMd + 1, Theme.FocusGlow, 3.0F)
                Surface.Fill(g, rect, Theme.RadiusMd, Theme.N0)
                Surface.Stroke(g, rect, Theme.RadiusMd, If(focused, Theme.Brand600, Theme.N400), If(focused, 1.5F, 1.0F))
            End Sub

        Dim figFont As Font = Theme.Semibold(16.0F)
        Dim txtX As Integer = 14
        If kind = FieldKind.AmountTendered Then
            Dim lblPrefix As New Label With {.Text = Fmt.PesoSign, .Font = figFont, .ForeColor = Theme.N500, .BackColor = Theme.Clear, .AutoSize = True}
            fieldBox.Controls.Add(lblPrefix)
            lblPrefix.Location = New Point(14, (fieldBoxH - lblPrefix.PreferredHeight) \ 2)
            txtX = 14 + lblPrefix.PreferredWidth + 4
        End If

        Dim txt As New TextBox With {
            .Font = figFont, .BorderStyle = BorderStyle.None,
            .BackColor = Theme.N0, .ForeColor = Theme.N900,
            .Text = defaultValue, .Width = bw - txtX - 16
        }
        txt.Location = New Point(txtX, (fieldBoxH - txt.PreferredHeight) \ 2)
        AddHandler txt.Enter,
           Sub()
               focused = True
               fieldBox.Invalidate()
           End Sub
        AddHandler txt.Leave,
            Sub()
                focused = False
                fieldBox.Invalidate()
            End Sub
        AddHandler fieldBox.Click, Sub() txt.Focus()
        fieldBox.Controls.Add(txt)

        ' Amount is money: refuse anything that is not a digit or a single
        ' decimal separator at the keystroke. The caller still validates on OK --
        ' this just stops a cashier typing letters into a currency field and only
        ' finding out after they press Enter.
        If kind = FieldKind.AmountTendered Then
            Dim decSep As String =
                Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator
            AddHandler txt.KeyPress,
                Sub(sk As Object, ke As KeyPressEventArgs)
                    If Char.IsControl(ke.KeyChar) Then Return          ' backspace etc.
                    If Char.IsDigit(ke.KeyChar) Then Return
                    If decSep.Length = 1 AndAlso ke.KeyChar = decSep(0) Then
                        ' Only one separator, and not while it would be selected away.
                        If txt.Text.IndexOf(decSep) >= 0 AndAlso
                           Not txt.SelectedText.Contains(decSep) Then
                            ke.Handled = True
                        End If
                        Return
                    End If
                    ke.Handled = True
                End Sub
        End If

        dlg.Body.Controls.AddRange({lblField, fieldBox})
        Dim bodyH As Integer = fieldBox.Bottom

        ' E-Wallet reference: digits only, typed or pasted, with the rule shown.
        If kind = FieldKind.ReferenceNumber AndAlso digitsOnly Then
            RestrictToDigits(txt, RefMaxDigits)
            Dim lblRule As New Label With {
                .Text = "Numbers only, " & RefMinDigits & " to " & RefMaxDigits & " digits.",
                .Font = Theme.FontSmall, .ForeColor = Theme.N500, .BackColor = Theme.Clear,
                .AutoSize = False, .Location = New Point(0, fieldBox.Bottom + Theme.S1),
                .Size = New Size(bw, 20), .TextAlign = ContentAlignment.MiddleLeft}
            dlg.Body.Controls.Add(lblRule)
            bodyH = lblRule.Bottom
        End If

        ' Live change preview — Cash only. Purely visual; the actual
        ' insufficient-amount check still happens in TransactionPanelBuilder.
        If kind = FieldKind.AmountTendered Then
            Dim lblChange As New Label With {
                .Text = "", .Font = Theme.Semibold(10.5F), .ForeColor = Theme.N500,
                .AutoSize = False, .Location = New Point(0, fieldBox.Bottom + Theme.S2),
                .Size = New Size(bw, 22), .BackColor = Theme.Clear, .TextAlign = ContentAlignment.MiddleLeft
            }
            Dim updateChange As Action =
                Sub()
                    Dim v As Decimal
                    If Decimal.TryParse(txt.Text.Trim(), v) Then
                        Dim diff = v - grandTotal
                        If diff >= 0 Then
                            lblChange.Text = "Change due  " & Fmt.Peso(diff)
                            lblChange.ForeColor = Theme.SuccessText
                        Else
                            lblChange.Text = "Short by  " & Fmt.Peso(Math.Abs(diff))
                            lblChange.ForeColor = Theme.DangerText
                        End If
                    Else
                        lblChange.Text = ""
                    End If
                End Sub
            AddHandler txt.TextChanged, Sub() updateChange()
            updateChange()
            dlg.Body.Controls.Add(lblChange)
            bodyH = lblChange.Bottom
        End If

        ' === Buttons ===
        dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
        dlg.AddButton("Confirm", ButtonVariant.Primary, DialogResult.OK)
        dlg.Finish(bodyH)

        AddHandler f.Shown,
           Sub()
               txt.Focus()
               txt.SelectAll()
           End Sub

        Dim result As DialogResult
        Try
            Dim owner As Form = Form.ActiveForm
            If owner Is Nothing OrElse owner Is f Then
                f.StartPosition = FormStartPosition.CenterScreen
                result = f.ShowDialog()
            Else
                result = f.ShowDialog(owner)
            End If
            Return If(result = DialogResult.OK, txt.Text, Nothing)
        Finally
            f.Dispose()
        End Try
    End Function

End Module
