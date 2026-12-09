Imports System.Drawing
Imports System.Windows.Forms

' =============================================================================
'  ChequePromptModal - what the till asks when the customer pays by cheque.
'
'  A cheque is only traceable by the account it is drawn on and its number,
'  so both are required before the sale can be confirmed. The check number is
'  stored in sales.reference_no (shown by every report that lists references)
'  and the account name in sales.cheque_account_name (migrations.sql 17).
' =============================================================================
Public Module ChequePromptModal

    Public Class Result
        Public AccountName As String = ""
        Public ChequeNo As String = ""
    End Class

    Private Const CARD_W As Integer = 420

    ' Returns Nothing when the cashier cancels.
    Public Function Show(methodName As String, grandTotal As Decimal) As Result
        Dim out As Result = Nothing

        Dim look = PaymentPromptModal.MethodLook("Cheque")
        Dim dlg As New DialogShell(methodName & " Payment", CARD_W, look.tone, look.glyph,
                                   "Grand total " & Fmt.Peso(grandTotal) & ". The cheque must be for this amount.")
        Dim f As Form = dlg.Form
        Dim bw As Integer = dlg.BodyWidth

        Dim txtAcct As New AppTextBox With {
            .Label = "Account name (as printed on the cheque)", .Location = New Point(0, 0),
            .Width = bw, .MaxLength = 120}
        Dim txtNo As New AppTextBox With {
            .Label = "Check number", .Location = New Point(0, txtAcct.Bottom), .Width = bw,
            .MaxLength = PaymentPromptModal.RefMaxDigits,
            .Helper = "Numbers only, " & PaymentPromptModal.RefMinDigits & " to " &
                      PaymentPromptModal.RefMaxDigits & " digits."}
        ' Digits only, typed or pasted (the account name stays free text).
        PaymentPromptModal.RestrictToDigits(txtNo.Field, PaymentPromptModal.RefMaxDigits)
        AddHandler txtAcct.TextChanged, Sub() txtAcct.ErrorText = ""
        AddHandler txtNo.TextChanged, Sub() txtNo.ErrorText = ""
        dlg.Body.Controls.AddRange({txtAcct, txtNo})

        dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
        Dim btnOk = dlg.AddButton("Continue", ButtonVariant.Primary)
        AddHandler btnOk.Click,
            Sub()
                Dim acct As String = txtAcct.Text.Trim()
                Dim num As String = txtNo.Text.Trim()
                ' Each message sits under the field it is about.
                If acct = "" Then
                    txtAcct.ErrorText = "Enter the account name on the cheque."
                    txtAcct.Field.Focus()
                    Return
                End If
                If num = "" Then
                    txtNo.ErrorText = "Enter the check number."
                    txtNo.Field.Focus()
                    Return
                End If
                If Not PaymentPromptModal.IsValidDigitRef(num) Then
                    txtNo.ErrorText = "The check number must be " & PaymentPromptModal.RefMinDigits &
                        " to " & PaymentPromptModal.RefMaxDigits & " digits, numbers only."
                    txtNo.Field.Focus()
                    Return
                End If
                out = New Result With {.AccountName = acct, .ChequeNo = num}
                f.Close()
            End Sub

        dlg.Finish(txtNo.Bottom)
        AddHandler f.Shown, Sub() txtAcct.Field.Focus()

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
        Return out
    End Function

End Module
