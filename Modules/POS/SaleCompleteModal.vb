Imports System.Drawing
Imports System.Windows.Forms

' =============================================================================
'  SaleCompleteModal  —  the "sale posted" card. A success check pops in and
'  draws itself (instant with PAINTPOS_MOTION=off), the total is the large
'  figure, and Done (Enter or Esc) returns to an empty cart.
' =============================================================================
Public Module SaleCompleteModal

    Private Const CARD_W As Integer = 380

    Public Sub Show(methodName As String, saleNo As String, itemCount As Integer, total As Decimal)

        Dim pad As Integer = ModalFrame.Pad
        Dim innerW As Integer = CARD_W - pad * 2
        Dim f As New Form With {
            .FormBorderStyle = FormBorderStyle.None,
            .StartPosition = FormStartPosition.CenterParent,
            .BackColor = Theme.N0,
            .ShowInTaskbar = False,
            .Width = CARD_W,
            .KeyPreview = True,
            .Font = Theme.FontBody,
            .Text = "Sale Complete"
        }

        Dim check As New SuccessCheck With {.Size = New Size(56, 56), .CheckColor = Theme.Success}
        check.Location = New Point((CARD_W - check.Width) \ 2, pad)

        Dim lblTitle As New Label With {
            .Text = "Sale Complete", .Font = Theme.FontH2, .ForeColor = Theme.N900,
            .AutoSize = False, .Location = New Point(pad, check.Bottom + Theme.S3), .Size = New Size(innerW, 24),
            .BackColor = Theme.Clear, .TextAlign = ContentAlignment.MiddleCenter
        }
        Dim lblTotal As New Label With {
            .Text = Fmt.Peso(total), .Font = Theme.FontDisplayKpi, .ForeColor = Theme.N900,
            .AutoSize = False, .Location = New Point(pad, lblTitle.Bottom + Theme.S1), .Size = New Size(innerW, 40),
            .BackColor = Theme.Clear, .TextAlign = ContentAlignment.MiddleCenter
        }
        f.Controls.AddRange({check, lblTitle, lblTotal})

        ' === Summary rows ===
        Dim rows As New List(Of (label As String, val As String))
        rows.Add(("Sale no.", saleNo))
        rows.Add(("Items", itemCount.ToString()))
        rows.Add(("Payment method", methodName))

        Dim y As Integer = lblTotal.Bottom + Theme.S4
        Dim dividerY As Integer = y - Theme.S2
        Dim rowH As Integer = Theme.Dense(30, 28)
        For Each rw In rows
            Dim lbl As New Label With {
                .Text = rw.label, .Font = Theme.FontBody, .ForeColor = Theme.N600,
                .AutoSize = False, .Location = New Point(pad, y), .Size = New Size(140, rowH),
                .BackColor = Theme.Clear, .TextAlign = ContentAlignment.MiddleLeft
            }
            Dim valLbl As New Label With {
                .Text = rw.val, .Font = Theme.FontBodyStrong, .ForeColor = Theme.N900,
                .AutoSize = False, .Location = New Point(pad + 140, y), .Size = New Size(innerW - 140, rowH),
                .BackColor = Theme.Clear, .TextAlign = ContentAlignment.MiddleRight, .UseMnemonic = False
            }
            f.Controls.AddRange({lbl, valLbl})
            y += rowH
        Next

        ' === Button ===
        Dim btnDone As New AppButton With {
            .Text = "Done", .Kind = ButtonVariant.Primary, .ButtonSize = AppButtonSize.Lg,
            .DialogResult = DialogResult.OK, .AlwaysShowFocus = True,
            .Location = New Point(pad, y + Theme.S4), .Width = innerW, .SurfaceColor = Theme.N0
        }
        f.Controls.Add(btnDone)
        f.Height = btnDone.Bottom + pad

        Dim dwm As Boolean = ModalFrame.RoundCorners(f, Theme.RadiusXl)
        AddHandler f.Paint,
            Sub(s, e)
                Using pen As New Pen(Theme.N150, 1.0F)
                    e.Graphics.DrawLine(pen, pad, dividerY, f.Width - pad, dividerY)
                End Using
                ModalFrame.DrawOutline(e.Graphics, f, dwm)
            End Sub
        ModalFrame.Attach(f)

        f.AcceptButton = btnDone
        f.CancelButton = btnDone
        AddHandler f.Shown, Sub() btnDone.Focus()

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
    End Sub

End Module
