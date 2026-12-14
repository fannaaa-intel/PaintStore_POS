Imports System.ComponentModel
Imports System.Drawing
Imports System.Linq
Imports System.Windows.Forms

' =============================================================================
'  PaymentSplitCard - "Sales today" split into Cash / E-Wallet / Cheque.
'
'  Three columns (dot + method + count, amount, share) over one thin stacked
'  bar of the same three colours. Used on the cashier's Home and Sales
'  History, fed by PaymentTotals.MyToday. The amounts count up and the bar
'  grows the way the KPI cards do. Fully painted, like KpiCard.
' =============================================================================
<DesignerCategory("Code")>
Public Class PaymentSplitCard
    Inherits Card

    Private _buckets As New List(Of PaymentTotals.Bucket)
    Private _from As Decimal() = {0D, 0D, 0D}
    Private _t As Double = 1.0
    Private _failed As Boolean

    Public Shared ReadOnly Property Colors As Color()
        Get
            Return {Theme.Brand500, Theme.Info, Theme.Amber}
        End Get
    End Property

    Public Sub New()
        Height = Theme.Dense(96, 82) + Inset * 2
        For Each l In PaymentTotals.Labels
            _buckets.Add(New PaymentTotals.Bucket With {.Label = l})
        Next
    End Sub

    ''' <summary>The three totals; animates from what is shown now.</summary>
    Public Sub SetBuckets(buckets As List(Of PaymentTotals.Bucket))
        If buckets Is Nothing OrElse buckets.Count <> 3 Then Return
        _failed = False
        _from = {Shown(0), Shown(1), Shown(2)}
        _buckets = buckets
        UpdateTip()
        If Motion.Enabled Then
            _t = 0
            Motion.Run(Motion.CountUpMs, Sub(t)
                                             _t = t
                                             Invalidate()
                                         End Sub, owner:=Me, key:="split")
        Else
            _t = 1.0
            Invalidate()
        End If
    End Sub

    ''' <summary>Shows "--" instead of zeros that would read as real totals.</summary>
    Public Sub SetFailed()
        _failed = True
        Tips.Set(Me, "Sales by payment method could not be loaded.")
        Invalidate()
    End Sub

    Private Function Shown(i As Integer) As Decimal
        If i >= _buckets.Count Then Return 0D
        Return _from(i) + (_buckets(i).Amount - _from(i)) * CDec(_t)
    End Function

    Private Sub UpdateTip()
        Dim total As Decimal = _buckets.Sum(Function(b) b.Amount)
        Dim lines As New List(Of String) From {"Your net sales today by payment method:"}
        For Each b In _buckets
            lines.Add(b.Label & ": " & Fmt.Peso(b.Amount) & "  (" & b.Count & If(b.Count = 1, " sale)", " sales)"))
        Next
        lines.Add("Total: " & Fmt.Peso(total))
        Tips.Set(Me, String.Join(Environment.NewLine, lines))
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        MyBase.OnPaint(e)
        Dim g = e.Graphics
        Dim s As Rectangle = Shape
        If s.Width <= 0 OrElse s.Height <= 0 Then Return
        Dim pad As Integer = Theme.CardPad
        Dim inner As New Rectangle(s.X + pad, s.Y + Theme.Dense(14, 10), s.Width - pad * 2, 0)
        Dim barH As Integer = 6
        Dim barY As Integer = s.Bottom - Theme.Dense(16, 12) - barH
        Dim colW As Integer = inner.Width \ 3
        Dim labelH As Integer = 18
        Dim amountTop As Integer = inner.Y + labelH + 2
        Dim amountH As Integer = barY - Theme.Dense(8, 6) - amountTop
        Dim clr = Colors
        Dim total As Decimal = _buckets.Sum(Function(b) b.Amount)
        Dim shownTotal As Decimal = Shown(0) + Shown(1) + Shown(2)

        For i = 0 To 2
            Dim b = _buckets(i)
            Dim x As Integer = inner.X + i * colW
            Dim w As Integer = If(i = 2, inner.Right - x, colW) - If(i < 2, Theme.S3, 0)
            ' Column divider.
            If i > 0 Then
                Using pen As New Pen(Theme.N150)
                    g.DrawLine(pen, x - Theme.S2, inner.Y + 2, x - Theme.S2, barY - Theme.S1)
                End Using
            End If

            ' Dot, method, count.
            Dim dot As New Rectangle(x, inner.Y + (labelH - 8) \ 2, 8, 8)
            Surface.Fill(g, dot, 4, clr(i))
            Dim cap As String = b.Label & If(_failed, "", "  ·  " & b.Count & If(b.Count = 1, " sale", " sales"))
            TextRenderer.DrawText(g, cap, Theme.FontSmall,
                New Rectangle(x + 14, inner.Y, w - 14, labelH), Theme.N600, Surface.TextLeft Or TextFormatFlags.EndEllipsis)

            ' Amount, shrunk to fit the column; share of the total on the right.
            Dim amt As String = If(_failed, "--", Fmt.Peso(Shown(i)))
            Dim pct As String = If(_failed OrElse total <= 0D, "", Math.Round(b.Amount / total * 100D).ToString("0") & "%")
            Dim pctW As Integer = If(pct = "", 0, TextRenderer.MeasureText(pct, Theme.FontSmall).Width + Theme.S1)
            Dim size As Single = Theme.Dense(15, 13)
            Dim f As Font = Theme.Semibold(size)
            While size > 9 AndAlso (TextRenderer.MeasureText(amt, f).Width > w - pctW OrElse f.Height > amountH)
                size -= 1
                f = Theme.Semibold(size)
            End While
            TextRenderer.DrawText(g, amt, f, New Rectangle(x - 1, amountTop, w - pctW + 1, amountH),
                                  If(b.Amount = 0D AndAlso Not _failed, Theme.N500, Theme.N900), Surface.TextLeft)
            If pct <> "" Then
                TextRenderer.DrawText(g, pct, Theme.FontSmall, New Rectangle(x, amountTop, w, amountH), Theme.N500, Surface.TextRight)
            End If
        Next

        ' Stacked bar: each method's share of the total, growing in.
        Dim bar As New Rectangle(inner.X, barY, inner.Width, barH)
        Surface.Fill(g, bar, barH \ 2, Theme.N150)
        If Not _failed AndAlso shownTotal > 0D AndAlso total > 0D Then
            ' The bar fills as the figures count up from zero (first show).
            Dim fill As Double = Math.Min(1.0, CDbl(shownTotal / total))
            Dim usable As Integer = CInt(bar.Width * fill)
            Dim clip As Region = g.Clip
            Using path = RoundPath(bar, barH \ 2)
                g.SetClip(path, Drawing2D.CombineMode.Intersect)
                Dim bx As Integer = bar.X
                For i = 0 To 2
                    Dim segW As Integer = CInt(Math.Round(usable * CDbl(_buckets(i).Amount / total)))
                    If i = 2 Then segW = bar.X + usable - bx
                    If segW > 0 Then
                        Using br As New SolidBrush(clr(i))
                            g.FillRectangle(br, bx, bar.Y, segW, bar.Height)
                        End Using
                        bx += segW
                    End If
                Next
            End Using
            g.Clip = clip
            clip.Dispose()
        End If
    End Sub

    Private Shared Function RoundPath(r As Rectangle, radius As Integer) As Drawing2D.GraphicsPath
        Dim p As New Drawing2D.GraphicsPath()
        Dim d As Integer = Math.Max(1, radius * 2)
        p.AddArc(r.X, r.Y, d, d, 180, 90)
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90)
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90)
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90)
        p.CloseFigure()
        Return p
    End Function

End Class
