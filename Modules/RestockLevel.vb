Imports System.Drawing
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  RestockLevel - an item's low stock alert level (products.reorder_level):
'  what a level does, in words, and the small dialog that changes it.
'
'  The level is NOT a stock count. Stock Qty is locked in the item form, so the
'  level was the only quantity box left to type in and people typed their stock
'  there: 100 in stock against a level of 100 reads Critical, correctly, and it
'  looked like the status was stuck. The item form, Stock Levels and Stock
'  Adjustment all use this module to say what the number will do.
'
'  The status rule itself is LowStockAlert.NeedsRestock and is unchanged:
'      Out 0 | Critical at or below the level | Low within 25% above | Normal
' =============================================================================
Public Module RestockLevel

    Public Const FieldLabel As String = "Low stock alert at (restock level)"
    Public Const FieldHint As String = "Not your stock count. Example: 10"
    Public Const DefaultLevel As Integer = 10
    Public Const MaxLevel As Integer = 1000000

    ' A new item starts at 0, so there is no count to compare its level with.
    ' Above this the number is more likely a stock count typed by mistake.
    Private Const UnusualForNewItem As Integer = 50

    Public Function StatusOf(qty As Integer, level As Integer) As (text As String, tone As Tone)
        If qty <= 0 Then Return ("Out", Tone.Danger)
        If qty <= level Then Return ("Critical", Tone.Warning)
        If LowStockAlert.NeedsRestock(qty, level) Then Return ("Low", Tone.Caution)
        Return ("Normal", Tone.Success)
    End Function

    ' The smallest stock that shows as Normal for a level.
    Public Function NormalFrom(level As Integer) As Integer
        Return Math.Max(0, level) * 125 \ 100 + 1
    End Function

    ' "100 in stock: Critical. Normal from 126." - shown while the level is typed.
    Public Function Preview(qty As Integer, level As Integer, isNewItem As Boolean) As (text As String, color As Color)
        Dim target As String = "Normal from " & NormalFrom(level).ToString("N0") & If(isNewItem, " in stock", "")
        If isNewItem Then Return (target, Theme.N600)
        Dim st = StatusOf(qty, level)
        Dim clr As Color = Theme.SuccessText
        If st.tone = Tone.Danger Then clr = Theme.DangerText
        If st.tone = Tone.Warning OrElse st.tone = Tone.Caution Then clr = Theme.WarningText
        Return (qty.ToString("N0") & " in stock: " & st.text & If(st.text = "Normal", "", ". " & target), clr)
    End Function

    ' Asks before saving a level that looks like a stock count. True = go ahead.
    Public Function ConfirmLevel(itemName As String, qty As Integer, level As Integer, isNewItem As Boolean) As Boolean
        Dim unusual As Boolean = If(isNewItem, level > UnusualForNewItem, qty > 0 AndAlso level >= qty)
        If Not unusual Then Return True
        Dim shown As String = If(String.IsNullOrWhiteSpace(itemName), "This item", """" & itemName.Trim() & """")
        Return AppModal.Confirm(
            "The low stock alert is set at " & level.ToString("N0") & "." & Environment.NewLine &
            shown & If(isNewItem, " will show as Low or Critical until it has ",
                                  " has " & qty.ToString("N0") & " in stock, so it will show as Critical until it has ") &
            NormalFrom(level).ToString("N0") & " or more." & Environment.NewLine & Environment.NewLine &
            "This number is when to warn you, not how many you have.",
            caption:="Is this the alert level?", confirmText:="Keep " & level.ToString("N0"),
            danger:=False, cancelText:="Change It")
    End Function

    ' The dialog. Returns the saved level, or Nothing when cancelled / refused.
    Public Function Change(productId As Integer, itemName As String, qty As Integer, level As Integer) As Integer?
        If Not Permissions.Require(Permissions.EditProduct, "change the low stock alert") Then Return Nothing

        Dim saved As Integer? = Nothing
        Dim dlg As New DialogShell("Low Stock Alert", 420, Tone.Brand, Icons.Bell, itemName)
        Using f As Form = dlg.Form
            Dim bw As Integer = dlg.BodyWidth
            dlg.AddCloseButton()

            Dim txt As New AppTextBox With {
                .Label = FieldLabel, .Location = New Point(0, 0), .Width = bw, .MaxLength = 7,
                .Text = level.ToString(), .Helper = FieldHint}
            AddHandler txt.Field.KeyPress,
                Sub(s As Object, e As KeyPressEventArgs)
                    If Not Char.IsDigit(e.KeyChar) AndAlso Not Char.IsControl(e.KeyChar) Then e.Handled = True
                End Sub

            ' What the level typed above will show, as it is typed.
            Dim band As New Panel With {
                .Location = New Point(3, txt.Bottom + Theme.S2), .Size = New Size(bw - 7, 44), .BackColor = Theme.Clear}
            AddHandler band.Paint,
                Sub(s As Object, e As PaintEventArgs)
                    Surface.HighQuality(e.Graphics)
                    Surface.Fill(e.Graphics, New Rectangle(0, 0, band.Width - 1, band.Height - 1), Theme.RadiusMd, Theme.N50)
                End Sub
            Dim lblResult As New Label With {
                .Font = Theme.FontBody, .ForeColor = Theme.N700, .AutoSize = False, .BackColor = Theme.Clear,
                .Location = New Point(Theme.S3, 0), .Size = New Size(band.Width - 110, band.Height),
                .TextAlign = ContentAlignment.MiddleLeft, .AutoEllipsis = True}
            Dim badge As New StatusBadge With {.Text = "Normal"}
            band.Controls.AddRange({lblResult, badge})
            dlg.Body.Controls.AddRange({txt, band})

            Dim typed = Function() As Integer?
                            Dim n As Integer
                            If Integer.TryParse(txt.Text.Trim(), n) AndAlso n >= 0 AndAlso n <= MaxLevel Then Return n
                            Return Nothing
                        End Function
            Dim refresh As Action =
                Sub()
                    Dim n As Integer? = typed()
                    txt.ErrorText = ""
                    badge.Visible = n.HasValue
                    If Not n.HasValue Then
                        lblResult.Text = "Type a whole number."
                        Return
                    End If
                    Dim st = StatusOf(qty, n.Value)
                    badge.Text = st.text
                    badge.BadgeTone = st.tone
                    badge.Location = New Point(band.Width - badge.Width - Theme.S3, (band.Height - badge.Height) \ 2)
                    lblResult.Text = qty.ToString("N0") & " in stock  ·  Normal from " & NormalFrom(n.Value).ToString("N0")
                End Sub
            AddHandler txt.Field.TextChanged, Sub() refresh()

            dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
            Dim btnSave = dlg.AddButton("Save", ButtonVariant.Primary)
            btnSave.Glyph = Icons.Check
            AddHandler btnSave.Click,
                Sub()
                    Dim n As Integer? = typed()
                    If Not n.HasValue Then
                        txt.ErrorText = "Type a whole number from 0 to " & MaxLevel.ToString("N0") & "."
                        txt.Focus()
                        Return
                    End If
                    If n.Value <> level Then
                        If Not ConfirmLevel(itemName, qty, n.Value, isNewItem:=False) Then
                            txt.Focus()
                            Return
                        End If
                        Dim err As String = Save(productId, itemName, level, n.Value)
                        If err <> "" Then
                            txt.ErrorText = "Could not save. Please try again."
                            AppModal.Show("The alert level was not saved:" & Environment.NewLine & err,
                                          "Low Stock Alert", MessageBoxButtons.OK, MessageBoxIcon.Error)
                            Return
                        End If
                        saved = n
                    End If
                    f.Close()
                End Sub

            dlg.Finish(band.Bottom)
            AddHandler f.Shown,
                Sub()
                    txt.Focus()
                    txt.Field.SelectAll()
                End Sub
            refresh()

            Dim owner As Form = Form.ActiveForm
            If owner Is Nothing OrElse owner Is f Then
                f.StartPosition = FormStartPosition.CenterScreen
                f.ShowDialog()
            Else
                f.ShowDialog(owner)
            End If
        End Using
        Return saved
    End Function

    Private Function Save(productId As Integer, itemName As String, oldLevel As Integer, newLevel As Integer) As String
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "UPDATE products SET reorder_level = @re WHERE product_id = @id AND is_active = 1", conn)
                    cmd.Parameters.AddWithValue("@re", newLevel)
                    cmd.Parameters.AddWithValue("@id", productId)
                    If cmd.ExecuteNonQuery() = 0 Then
                        ' Same value already saved (another PC) is fine; a
                        ' product that is gone is not.
                        Using chk As New MySqlCommand(
                            "SELECT COUNT(*) FROM products WHERE product_id = @id AND is_active = 1", conn)
                            chk.Parameters.AddWithValue("@id", productId)
                            If Convert.ToInt32(chk.ExecuteScalar()) = 0 Then Return "That item no longer exists."
                        End Using
                    End If
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("RestockLevel.Save", ex)
            Return ErrorLog.ForUser(ex)
        End Try
        ActivityLog.Record("PRODUCT_EDIT", "product", productId,
                           itemName & ": low stock alert " & oldLevel & " to " & newLevel)
        Return ""
    End Function

End Module
