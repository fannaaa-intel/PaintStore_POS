Imports System.Drawing
Imports System.Windows.Forms

' =============================================================================
'  CardHeader  —  the title strip for a hand-built card (a panel painted by
'  PanelRenderer rather than a Card): tinted glyph chip, H2 title, optional
'  Small subtitle in N500, and an N150 divider along the bottom.
'
'      Dim h = CardHeader.Create("Cash Count", Icons.Calculator, "Bills and coins")
'      card.Controls.Add(h)            ' Dock = Top, Height = CardHeader.Height
'
'  Everything is painted, so the strip takes no focus and adds no child
'  controls; the card's rounded corner shows through its clear background.
'  A caller that adds a link at the right passes reserveRight so the title
'  and subtitle end before it.
' =============================================================================
Public NotInheritable Class CardHeader

    Private Sub New()
    End Sub

    ''' <summary>Header height: 56, or 48 on a compact screen.</summary>
    Public Shared ReadOnly Property Height As Integer
        Get
            Return Theme.Dense(56, 48)
        End Get
    End Property

    Public Shared Function Create(title As String, glyph As String, Optional subtitle As String = "",
                                  Optional tone As Tone = Tone.Brand,
                                  Optional reserveRight As Integer = 0) As Panel
        Dim header As New BufferedPanel With {
            .Height = CardHeader.Height, .Dock = DockStyle.Top, .BackColor = Theme.Clear,
            .Margin = New Padding(0), .TabStop = False}
        Dim chipPx As Integer = Theme.Dense(32, 28)
        AddHandler header.Paint,
            Sub(s As Object, e As PaintEventArgs)
                Dim g = e.Graphics
                Dim h As Integer = header.Height
                Dim x As Integer = ModalFrame.DrawChip(g, Theme.S4, (h - chipPx) \ 2, tone, glyph, chipPx)
                Dim w As Integer = header.Width - x - Theme.S4 - reserveRight
                Dim flags As TextFormatFlags = TextFormatFlags.Left Or TextFormatFlags.SingleLine Or
                                               TextFormatFlags.EndEllipsis Or TextFormatFlags.NoPrefix
                If String.IsNullOrEmpty(subtitle) Then
                    TextRenderer.DrawText(g, title, Theme.FontH2, New Rectangle(x, 0, w, h), Theme.N900,
                                          flags Or TextFormatFlags.VerticalCenter)
                Else
                    TextRenderer.DrawText(g, title, Theme.FontH2, New Rectangle(x, 0, w, h \ 2 + 1), Theme.N900,
                                          flags Or TextFormatFlags.Bottom)
                    TextRenderer.DrawText(g, subtitle, Theme.FontSmall, New Rectangle(x, h \ 2 + 2, w, h \ 2 - 2), Theme.N500,
                                          flags Or TextFormatFlags.Top)
                End If
                Using pen As New Pen(Theme.N150, 1)
                    g.DrawLine(pen, 1, h - 1, header.Width - 2, h - 1)
                End Using
            End Sub
        AddHandler header.Resize, Sub() header.Invalidate()
        Return header
    End Function
End Class
