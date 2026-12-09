Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  LowStockAlert
'
'  The low-stock warning shown outside the Low Stock Alerts page itself:
'    - a red count badge painted on a nav button (Inventory: Low Stock Alerts,
'      Procurement: Stock Level)
'    - a one-time notice when an Inventory user logs in
'
'  The count uses the SAME rule as the Low Stock Alerts page and the Admin
'  dashboard's Low Stock tile (Low + Critical + Out), so the badge number always
'  matches the number of rows that page lists.
' =============================================================================
Public Module LowStockAlert

    Private ReadOnly BadgeRed As Color = Theme.Danger

    ' THE low-stock rule, for every screen: an item needs restocking once it
    ' is at, or within 25% above, its restock level (out of stock included).
    ' The Inventory dashboard, Item List and POS home used "at or below" while
    ' this badge used the 25% margin, so the badge could say 1 while the
    ' dashboard said 0 (fixed Nov 2026).
    Public Function NeedsRestock(qty As Integer, restockLevel As Integer) As Boolean
        Return qty * 100 <= restockLevel * 125
    End Function

    ' The same rule in SQL; prefix is a table alias with its dot ("p.") or "".
    Public Function NeedsRestockSql(Optional prefix As String = "") As String
        Return "(" & prefix & "stock_qty * 100 <= " & prefix & "reorder_level * 125)"
    End Function

    ' Products that need restocking. Returns -1 when the database cannot be
    ' read, so callers can hide the badge instead of showing a wrong 0.
    Public Function CountLowStock() As Integer
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM products " &
                    "WHERE is_active = 1 AND stock_qty * 100 <= reorder_level * 125", conn)
                    Return Convert.ToInt32(cmd.ExecuteScalar())
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("LowStockAlert.CountLowStock", ex)
            Return -1
        End Try
    End Function

    ' Paints the badge on top of a nav button. Wide rail: a pill at the right
    ' end of the caption row. Collapsed icon rail: a small dot-count on the
    ' icon's top-right corner. Nothing is drawn for 0 or an unreadable count.
    Public Sub PaintBadge(btn As Button, e As PaintEventArgs, count As Integer, collapsed As Boolean)
        If count <= 0 Then Return
        Dim text As String = If(count > 99, "99+", count.ToString())
        Dim g = e.Graphics
        g.SmoothingMode = SmoothingMode.AntiAlias

        Dim f As Font = Theme.Bold(If(collapsed, 7.5F, 9.0F))
            Dim sz As Size = TextRenderer.MeasureText(text, f, Size.Empty, TextFormatFlags.NoPadding)
            Dim h As Integer = If(collapsed, 16, 22)
            Dim w As Integer = Math.Max(h, sz.Width + If(collapsed, 8, 14))
            Dim rect As Rectangle
            If collapsed Then
                rect = New Rectangle(btn.Width \ 2 + 2, 3, w, h)
            Else
                rect = New Rectangle(btn.Width - w - 8, (btn.Height - h) \ 2, w, h)
            End If
            Using path As New GraphicsPath()
                Dim d As Integer = h
                path.AddArc(rect.X, rect.Y, d, d, 90, 180)
                path.AddArc(rect.Right - d, rect.Y, d, d, 270, 180)
                path.CloseFigure()
                Using br As New SolidBrush(BadgeRed)
                    g.FillPath(br, path)
                End Using
            End Using
            TextRenderer.DrawText(g, text, f, rect, Theme.White,
                TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPadding)
    End Sub

    ' Login notice. Returns True when the user chose to open the list now.
    Public Function ShowLoginNotice(count As Integer) As Boolean
        If count <= 0 Then Return False

        ' Up to six items, lowest stock first, so the notice says which ones.
        Dim items As New List(Of (name As String, qty As Integer, level As Integer))
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT name, stock_qty, reorder_level FROM products " &
                    "WHERE is_active = 1 AND " & NeedsRestockSql() &
                    " ORDER BY stock_qty ASC, name LIMIT 6", conn)
                    Using rd = cmd.ExecuteReader()
                        While rd.Read()
                            items.Add((rd.GetString(0), Convert.ToInt32(rd(1)), Convert.ToInt32(rd(2))))
                        End While
                    End Using
                End Using
            End Using
        Catch ex As Exception
            ErrorLog.Write("LowStockAlert.ShowLoginNotice", ex)
        End Try

        Return ShowNotice(count, items)
    End Function

    ' Builds the notice itself; split from the query so it can be checked with sample rows.
    Public Function ShowNotice(count As Integer, items As List(Of (name As String, qty As Integer, level As Integer))) As Boolean
        Dim what As String = If(count = 1, "1 item needs", count & " items need")
        Dim dlg As New DialogShell("Low stock", 420, Tone.Warning, Icons.Warning,
                                   what & " restocking")
        Using f As Form = dlg.Form
            Dim bw As Integer = dlg.BodyWidth
            Dim y As Integer = 0
            Const RowH As Integer = 30
            For Each it In items
                Dim row As New Panel With {.Location = New Point(0, y), .Size = New Size(bw, RowH), .BackColor = Theme.Clear}
                Dim tone As Tone = If(it.qty <= 0, Tone.Danger, If(it.qty <= it.level, Tone.Warning, Tone.Neutral))
                Dim badge As New StatusBadge With {
                    .Text = If(it.qty <= 0, "Out", it.qty.ToString("N0") & " left"), .BadgeTone = tone}
                badge.Location = New Point(bw - badge.Width, (RowH - badge.Height) \ 2)
                Dim lbl As New Label With {
                    .Text = it.name, .Font = Theme.FontBody, .ForeColor = Theme.N900, .AutoEllipsis = True,
                    .AutoSize = False, .Location = New Point(0, 0), .Size = New Size(bw - 110, RowH),
                    .TextAlign = ContentAlignment.MiddleLeft, .BackColor = Theme.Clear, .UseMnemonic = False}
                row.Controls.AddRange({lbl, badge})
                AddHandler row.Paint, Sub(s, e)
                                          Using pen As New Pen(Theme.N150)
                                              e.Graphics.DrawLine(pen, 0, RowH - 1, bw, RowH - 1)
                                          End Using
                                      End Sub
                dlg.Body.Controls.Add(row)
                y += RowH
            Next
            Dim more As Integer = count - items.Count
            Dim lblNote As New Label With {
                .Text = If(more > 0 AndAlso items.Count > 0, "and " & more & " more. ", "") & "Open Low Stock Alerts now?",
                .Font = Theme.FontBody, .ForeColor = Theme.N600, .AutoSize = False,
                .Location = New Point(0, y + If(items.Count > 0, Theme.S3, 0)), .Size = New Size(bw, 22),
                .BackColor = Theme.Clear, .UseMnemonic = False}
            dlg.Body.Controls.Add(lblNote)
            dlg.AddButton("Later", ButtonVariant.Secondary, DialogResult.Cancel)
            dlg.AddButton("Open Low Stock Alerts", ButtonVariant.Primary, DialogResult.Yes)
            dlg.Finish(lblNote.Bottom)
            Dim owner As Form = Form.ActiveForm
            Dim r As DialogResult = If(owner Is Nothing OrElse owner Is f, f.ShowDialog(), f.ShowDialog(owner))
            Return r = DialogResult.Yes
        End Using
    End Function

End Module
