Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Runtime.CompilerServices
Imports System.Windows.Forms

' =============================================================================
'  ChartStyle  —  one recipe for the hand-drawn GDI charts.
'
'  * palette Theme.ChartSeries (docs §2.5), N150 horizontal gridlines only,
'    N500 8 pt axis labels, legend as dots above the plot
'  * grow-in: bars and lines rise once when the chart first appears
'        ChartStyle.GrowIn(chart)                ' in the builder, once
'        h = barH * ChartStyle.Progress(chart)    ' in Paint
'  * hover: ChartStyle.TrackHover(chart, hitTest) keeps HoverIndex(chart)
'    current and repaints; draw ChartStyle.Tooltip(...) for that index
'  * empty: ChartStyle.DrawEmpty(g, plot) -> "No data for this period"
' =============================================================================
Public NotInheritable Class ChartStyle

    Private Sub New()
    End Sub

    Public Shared ReadOnly Property Palette As Color()
        Get
            Return Theme.ChartSeries
        End Get
    End Property

    Public Shared Function SeriesColor(index As Integer) As Color
        Dim p = Theme.ChartSeries
        Return p(((index Mod p.Length) + p.Length) Mod p.Length)
    End Function

    Public Shared ReadOnly Property AxisFont As Font
        Get
            Return Theme.Regular(8.0F)
        End Get
    End Property

    Public Shared Sub DrawGrid(g As Graphics, plot As Rectangle, lines As Integer)
        If lines <= 0 OrElse plot.Height <= 0 Then Return
        Using pen As New Pen(Theme.ChartGrid)
            For i As Integer = 0 To lines
                Dim y As Integer = plot.Bottom - CInt(plot.Height * i / CDbl(lines))
                g.DrawLine(pen, plot.Left, y, plot.Right, y)
            Next
        End Using
    End Sub

    ''' <summary>Legend as coloured dots + names, left to right; returns its height.</summary>
    Public Shared Function DrawLegend(g As Graphics, x As Integer, y As Integer,
                                      items As IEnumerable(Of (name As String, color As Color))) As Integer
        Dim cx As Integer = x
        Dim oldMode = g.SmoothingMode
        g.SmoothingMode = SmoothingMode.AntiAlias
        For Each it In items
            Using br As New SolidBrush(it.color)
                g.FillEllipse(br, cx, y + 5, 8, 8)
            End Using
            cx += 12
            Dim w As Integer = TextRenderer.MeasureText(it.name, AxisFont).Width
            TextRenderer.DrawText(g, it.name, AxisFont, New Rectangle(cx, y, w + 2, 18), Theme.N600, Surface.TextLeft)
            cx += w + Theme.S3
        Next
        g.SmoothingMode = oldMode
        Return 18
    End Function

    Public Shared Sub DrawEmpty(g As Graphics, plot As Rectangle, Optional text As String = "No data for this period")
        EmptyState.DrawEmpty(g, plot, Icons.Chart, text)
    End Sub

    ' ── Grow-in ──────────────────────────────────────────────────────────────
    Private Class Anim
        Public Progress As Double = 1.0
        Public Hover As Integer = -1
        Public Started As Boolean
    End Class

    Private Shared ReadOnly _state As New ConditionalWeakTable(Of Control, Anim)

    Private Shared Function StateOf(c As Control) As Anim
        Return _state.GetValue(c, Function(k) New Anim())
    End Function

    ''' <summary>0..1 (eased) while the chart grows in; 1 once it has.</summary>
    Public Shared Function Progress(chart As Control) As Double
        If chart Is Nothing Then Return 1.0
        Return StateOf(chart).Progress
    End Function

    ''' <summary>Plays the grow-in once, when the chart is first shown.</summary>
    Public Shared Sub GrowIn(chart As Control)
        If chart Is Nothing OrElse Not Motion.Enabled Then Return
        Dim st = StateOf(chart)
        If st.Started Then Return
        st.Started = True
        st.Progress = 0
        Dim play = Sub()
                       Motion.Run(Motion.Slow + 150, Sub(t)
                                                         st.Progress = t
                                                         chart.Invalidate()
                                                     End Sub, owner:=chart, key:="grow")
                   End Sub
        If chart.IsHandleCreated AndAlso chart.Visible Then
            play()
        Else
            Dim handler As EventHandler = Nothing
            handler = Sub()
                          If Not chart.Visible OrElse Not chart.IsHandleCreated Then Return
                          RemoveHandler chart.VisibleChanged, handler
                          RemoveHandler chart.HandleCreated, handler
                          chart.BeginInvoke(New MethodInvoker(Sub() play()))
                      End Sub
            AddHandler chart.VisibleChanged, handler
            AddHandler chart.HandleCreated, handler
        End If
    End Sub

    ' ── Hover ────────────────────────────────────────────────────────────────
    ''' <summary>Index under the pointer (-1 when none).</summary>
    Public Shared Function HoverIndex(chart As Control) As Integer
        If chart Is Nothing Then Return -1
        Return StateOf(chart).Hover
    End Function

    ''' <summary>Keeps HoverIndex current; hitTest maps a point to an index or -1.</summary>
    Public Shared Sub TrackHover(chart As Control, hitTest As Func(Of Point, Integer))
        Dim st = StateOf(chart)
        AddHandler chart.MouseMove, Sub(s, e)
                                        Dim i As Integer = hitTest(e.Location)
                                        If i <> st.Hover Then
                                            st.Hover = i
                                            chart.Cursor = If(i >= 0, Cursors.Hand, Cursors.Default)
                                            chart.Invalidate()
                                        End If
                                    End Sub
        AddHandler chart.MouseLeave, Sub()
                                         If st.Hover <> -1 Then
                                             st.Hover = -1
                                             chart.Invalidate()
                                         End If
                                     End Sub
    End Sub

    ''' <summary>A small Elev2 card near anchor, kept inside bounds.</summary>
    Public Shared Sub Tooltip(g As Graphics, anchor As Point, title As String, value As String,
                              bounds As Rectangle, Optional accent As Color = Nothing)
        Dim tf As Font = Theme.FontSmall, vf As Font = Theme.FontBodyStrong
        Dim w As Integer = Math.Max(TextRenderer.MeasureText(title, tf).Width, TextRenderer.MeasureText(value, vf).Width) + 24
        Dim h As Integer = 44
        Dim x As Integer = anchor.X - w \ 2
        Dim y As Integer = anchor.Y - h - 10
        If y < bounds.Top Then y = anchor.Y + 12
        x = Math.Max(bounds.Left + 2, Math.Min(x, bounds.Right - w - 2))
        Dim card As New Rectangle(x, y, w, h)
        Dim oldMode = g.SmoothingMode
        Surface.HighQuality(g)
        Surface.Shadow(g, card, Theme.RadiusMd, 2)
        Surface.Fill(g, card, Theme.RadiusMd, Theme.N0)
        Surface.Stroke(g, card, Theme.RadiusMd, Theme.N200)
        If accent <> Color.Empty AndAlso accent.A > 0 Then
            Using br As New SolidBrush(accent)
                g.FillEllipse(br, card.X + 10, card.Y + 11, 7, 7)
            End Using
        End If
        Dim tx As Integer = card.X + If(accent <> Color.Empty AndAlso accent.A > 0, 22, 12)
        TextRenderer.DrawText(g, title, tf, New Rectangle(tx, card.Y + 5, card.Right - tx - 6, 18), Theme.N600, Surface.TextLeft)
        TextRenderer.DrawText(g, value, vf, New Rectangle(card.X + 12, card.Y + 21, card.Width - 18, 20), Theme.N900, Surface.TextLeft)
        g.SmoothingMode = oldMode
    End Sub

    ''' <summary>A highlighted data point: white centre, coloured ring.</summary>
    Public Shared Sub HighlightPoint(g As Graphics, pt As PointF, color As Color)
        Dim oldMode = g.SmoothingMode
        g.SmoothingMode = SmoothingMode.AntiAlias
        Using halo As New SolidBrush(Theme.Alpha(color, 40))
            g.FillEllipse(halo, pt.X - 9, pt.Y - 9, 18, 18)
        End Using
        Using br As New SolidBrush(Theme.N0), pen As New Pen(color, 2.5F)
            g.FillEllipse(br, pt.X - 5, pt.Y - 5, 10, 10)
            g.DrawEllipse(pen, pt.X - 5, pt.Y - 5, 10, 10)
        End Using
        g.SmoothingMode = oldMode
    End Sub
End Class
