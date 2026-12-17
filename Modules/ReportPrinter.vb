Imports System.Drawing.Printing
Imports System.Drawing
Imports System.Windows.Forms

Public Class ReportPrinter

    ' ── ROW MODEL ────────────────────────────────────────────────────────
    Public Enum RowKind
        DataRow
        TwoColRow
        TwoColHeader
        SectionHeader
        TotalRow
        TwoColTotalRow
        HighlightRow
        StatusRow
        Spacer
        Signatures
        ' Multi-column table rows; their columns come from ReportDoc.Columns.
        TableHeader
        TableRow
        TableTotal
    End Enum

    Public Class Row
        Public Kind As RowKind = RowKind.DataRow
        Public Label As String = ""
        Public Col1 As String = ""
        Public Col2 As String = ""
        Public IsNegative As Boolean = False
        Public IsGood As Boolean = True
        Public Cells As String() = {}
    End Class

    ' How a table column's values are aligned and shown.
    Public Enum ColumnKind
        Text            ' left-aligned, kept as text (names, SKUs, dates)
        Number          ' right-aligned whole number
        SignedNumber    ' right-aligned, with a + on increases (stock movements)
        Money           ' right-aligned peso amount
    End Enum

    Public Class Column
        Public Header As String = ""
        Public Weight As Single = 1.0F       ' share of the page width
        Public Kind As ColumnKind = ColumnKind.Text
    End Class

    Public Class ReportDoc
        Public Title As String = ""
        Public PeriodLabel As String = ""
        Public PeriodValue As String = ""
        Public Rows As New List(Of Row)
        ' Set for a tabular report; Nothing for the label / amount statements.
        Public Columns As List(Of Column)
        ' Printed as a Prepared / Checked / Approved block after the last row.
        ' Left Nothing, the configured signatories are filled in on output.
        Public Signers As List(Of ReportSignatories.Signer)
    End Class

    Public Shared Function Col(header As String, weight As Single,
                               Optional kind As ColumnKind = ColumnKind.Text) As Column
        Return New Column With {.Header = header, .Weight = weight, .Kind = kind}
    End Function

    ' Appends the signature block once, as the final row, so it paginates like
    ' any other row and never lands in the page footer.
    Public Shared Sub EnsureSignatures(doc As ReportDoc)
        If doc.Signers Is Nothing Then doc.Signers = ReportSignatories.ForReport()
        If doc.Signers.Count = 0 Then Return
        If doc.Rows.Any(Function(r) r.Kind = RowKind.Signatures) Then Return
        doc.Rows.Add(New Row With {.Kind = RowKind.Signatures})
    End Sub

    ' The store name from Store Settings, for the report letterhead.
    Public Shared Function CompanyName() As String
        Try
            Dim n As String = StoreSettings.StoreName
            If Not String.IsNullOrWhiteSpace(n) Then Return n
        Catch
        End Try
        Return StoreSettings.DEF_NAME
    End Function

    ' ── ROW BUILDERS ─────────────────────────────────────────────────────
    Public Shared Function Data(label As String, value As String, Optional negative As Boolean = False) As Row
        Return New Row With {.Kind = RowKind.DataRow, .Label = label, .Col1 = value, .IsNegative = negative}
    End Function

    Public Shared Function Total(label As String, value As String) As Row
        Return New Row With {.Kind = RowKind.TotalRow, .Label = label, .Col1 = value}
    End Function

    Public Shared Function Highlight(label As String, value As String, Optional negative As Boolean = False) As Row
        Return New Row With {.Kind = RowKind.HighlightRow, .Label = label, .Col1 = value, .IsNegative = negative}
    End Function

    Public Shared Function Section(label As String) As Row
        Return New Row With {.Kind = RowKind.SectionHeader, .Label = label}
    End Function

    Public Shared Function Spacer() As Row
        Return New Row With {.Kind = RowKind.Spacer}
    End Function

    Public Shared Function Status(label As String, isGood As Boolean) As Row
        Return New Row With {.Kind = RowKind.StatusRow, .Label = label, .IsGood = isGood}
    End Function

    ' rowHeader captions the left-hand (label) column. It defaults to "ACCOUNT"
    ' because the trial balance was the only caller when this was written, and
    ' the caption used to be hardcoded in DrawRow.
    Public Shared Function TwoColHeader(c1Header As String, c2Header As String,
                                        Optional rowHeader As String = "ACCOUNT") As Row
        Return New Row With {.Kind = RowKind.TwoColHeader, .Label = rowHeader,
                             .Col1 = c1Header, .Col2 = c2Header}
    End Function

    Public Shared Function TwoCol(label As String, col1 As String, col2 As String) As Row
        Return New Row With {.Kind = RowKind.TwoColRow, .Label = label, .Col1 = col1, .Col2 = col2}
    End Function

    Public Shared Function TwoColTotal(label As String, col1 As String, col2 As String) As Row
        Return New Row With {.Kind = RowKind.TwoColTotalRow, .Label = label, .Col1 = col1, .Col2 = col2}
    End Function

    ' Column captions are taken from ReportDoc.Columns.
    Public Shared Function TableHeader() As Row
        Return New Row With {.Kind = RowKind.TableHeader}
    End Function

    Public Shared Function TableRow(ParamArray cells As String()) As Row
        Return New Row With {.Kind = RowKind.TableRow, .Cells = cells}
    End Function

    Public Shared Function TableTotal(ParamArray cells As String()) As Row
        Return New Row With {.Kind = RowKind.TableTotal, .Cells = cells}
    End Function

    ' ── PALETTE — formal, grayscale only; no color accents ─────────────────
    ' (This grayscale palette is used for the printed/drawn report page itself —
    '  it stays grayscale intentionally for a formal printed-document look.)
    Private Shared ReadOnly Ink As Color = Theme.PrintInk            ' headings, rules, totals
    Private Shared ReadOnly InkBody As Color = Theme.PrintInkBody        ' standard figures
    Private Shared ReadOnly InkMuted As Color = Theme.PrintInkMuted       ' line-item labels
    Private Shared ReadOnly InkFaint As Color = Theme.PrintInkFaint    ' meta text (generated, page no.)
    Private Shared ReadOnly RuleMedium As Color = Theme.PrintRuleMedium     ' subtotal / section rules
    Private Shared ReadOnly RuleLight As Color = Theme.PrintRuleLight   ' minor separators
    ' Segoe UI (Dec 2026 refresh): a clean sans reads as a modern business
    ' document; Times read as a typed form. Ships with every Windows.
    Private Shared ReadOnly ReportFont As String = "Segoe UI"
    ' One restrained accent - the store's dark green - for the letterhead rule
    ' and section headings. It prints as near-black on a mono printer.
    Private Shared ReadOnly Accent As Color = Theme.Sidebar
    ' Light bands behind table headers and totals.
    Private Shared ReadOnly Band As Color = Color.FromArgb(238, 242, 240)

    ' ── ENTRY POINT ──────────────────────────────────────────────────────
    ' NOTE on the "Print" button: it reuses this same PrintDocument/OnPrintPage
    ' drawing routine that renders the on-screen preview, so the header and
    ' the grayscale palette are guaranteed to be identical between preview and
    ' the physical printout. The header band you see in the preview window
    ' ("Income Statement") is WinForms chrome on the PreviewForm itself — it
    ' is never part of the drawn page and is not sent to the printer.
    ' What the preview window offers once the user has looked the report over.
    ' Each report screen has one PDF and one Print button; both open this
    ' preview first, and the preview carries only the matching action -- so
    ' the same buttons are never shown twice (owner's revision, Nov 2026).
    Public Enum PreviewAction
        Print
        SavePdf
    End Enum

    Public Shared Sub Preview(doc As ReportDoc,
                               Optional companyName As String = StoreSettings.DEF_NAME,
                               Optional preparedBy As String = "",
                               Optional action As PreviewAction = PreviewAction.Print)
        EnsureSignatures(doc)
        Dim job As New PrintJob(doc, companyName, preparedBy)
        Using frm As New PreviewForm(job.PrintDoc, doc, companyName, preparedBy, action)
            frm.ShowDialog()
        End Using
        job.PrintDoc.Dispose()
    End Sub

    ' Draws every page of the report onto bitmaps at the given resolution,
    ' with the very same routine that prints it -- so a PDF made from these
    ' pages matches the printout exactly. Each page is Letter size.
    Public Shared Function RenderPages(doc As ReportDoc, companyName As String,
                                       preparedBy As String, dpi As Integer) As List(Of Bitmap)
        EnsureSignatures(doc)
        Dim job As New PrintJob(doc, companyName, preparedBy)
        job.Reset()
        Dim pageBounds As New Rectangle(0, 0, PAGE_W, PAGE_H)
        Dim marginBounds As New Rectangle(MARGIN_X, MARGIN_Y, PAGE_W - MARGIN_X * 2, PAGE_H - MARGIN_Y * 2)
        Dim pages As New List(Of Bitmap)
        Dim more As Boolean = True
        While more
            Dim bmp As New Bitmap(PAGE_W * dpi \ 100, PAGE_H * dpi \ 100)
            bmp.SetResolution(dpi, dpi)
            Using g As Graphics = Graphics.FromImage(bmp)
                g.Clear(Theme.White)
                ' World units of 1/100 inch, the same units a printer page uses,
                ' so every coordinate in OnPrintPage lands where it prints.
                g.PageUnit = GraphicsUnit.Inch
                g.PageScale = 0.01F
                g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit
                Dim e As New PrintPageEventArgs(g, marginBounds, pageBounds, Nothing)
                job.DrawPage(e)
                more = e.HasMorePages
            End Using
            pages.Add(bmp)
            If pages.Count > 200 Then Exit While   ' runaway guard
        End While
        Return pages
    End Function

    ' Letter paper and margins, in 1/100 inch.
    Private Const PAGE_W As Integer = 850
    Private Const PAGE_H As Integer = 1100
    Private Const MARGIN_X As Integer = 70
    Private Const MARGIN_Y As Integer = 60

    ' =========================================================================
    '  PRINT JOB — owns pagination state and draws every page
    ' =========================================================================
    Private Class PrintJob
        Private ReadOnly _doc As ReportDoc
        Private ReadOnly _company As String
        Private ReadOnly _preparedBy As String
        Private _rowIdx As Integer = 0
        Private _pageNo As Integer = 0

        Public ReadOnly PrintDoc As New PrintDocument()

        Public Sub New(doc As ReportDoc, company As String, preparedBy As String)
            _doc = doc
            _company = company
            _preparedBy = preparedBy
            PrintDoc.DocumentName = doc.Title
            ' Page settings come from the default printer; on a PC with none
            ' installed they throw. Saving a PDF must still work there.
            Try
                PrintDoc.DefaultPageSettings.PaperSize = New PaperSize("Letter", PAGE_W, PAGE_H)
                PrintDoc.DefaultPageSettings.Margins = New Margins(MARGIN_X, MARGIN_X, MARGIN_Y, MARGIN_Y)
            Catch
            End Try
            AddHandler PrintDoc.PrintPage, AddressOf OnPrintPage
            AddHandler PrintDoc.BeginPrint, Sub() Reset()
        End Sub

        Public Sub Reset()
            _rowIdx = 0
            _pageNo = 0
        End Sub

        Private Sub OnPrintPage(sender As Object, e As PrintPageEventArgs)
            DrawPage(e)
        End Sub

        Public Sub DrawPage(e As PrintPageEventArgs)
            _pageNo += 1
            Dim g = e.Graphics
            g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias
            Dim bounds = e.MarginBounds
            Dim contentW As Integer = bounds.Width
            Dim y As Integer = bounds.Top

            If _pageNo = 1 Then
                y = DrawFullHeader(g, bounds, y)
            Else
                y = DrawContinuationHeader(g, bounds, y)
            End If

            ' Letterhead rule: the one accent line on the page.
            Using rule As New Pen(Accent, If(_pageNo = 1, 2.0F, 1.0F))
                g.DrawLine(rule, bounds.Left, y, bounds.Right, y)
            End Using
            y += 18

            ' A table that runs onto this page gets its column captions again,
            ' so the figures on page 2 are not left without headings.
            If _pageNo > 1 AndAlso _rowIdx < _doc.Rows.Count Then
                Dim nextKind = _doc.Rows(_rowIdx).Kind
                If nextKind = RowKind.TableRow OrElse nextKind = RowKind.TableTotal Then
                    DrawTableHeader(g, bounds.Left, y, contentW)
                    y += MeasureRowHeight(New Row With {.Kind = RowKind.TableHeader})
                End If
            End If

            While _rowIdx < _doc.Rows.Count
                Dim row = _doc.Rows(_rowIdx)
                Dim rowH As Integer = MeasureRowHeight(row)

                If y + rowH > bounds.Bottom - 34 Then
                    e.HasMorePages = True
                    DrawFooter(g, bounds, _pageNo)
                    Return
                End If

                DrawRow(g, row, bounds.Left, y, contentW)
                y += rowH
                _rowIdx += 1
            End While

            DrawFooter(g, bounds, _pageNo)
            e.HasMorePages = False
        End Sub

        ' Letterhead: logo and store details on the left, the report's title
        ' and period on the right, like a business document - not a centred
        ' typed form.
        Private Function DrawFullHeader(g As Graphics, bounds As Rectangle, startY As Integer) As Integer
            Dim y As Integer = startY
            ' The "Generated ... by" line is in the page footer (owner's
            ' revision, Dec 2026), so the letterhead starts at the top.

            Const LOGO As Integer = 44, LOGO_GAP As Integer = 12
            Dim x As Single = bounds.Left
            Dim logoImg As Image = BrandLogo.Image(96)
            If logoImg IsNot Nothing Then
                Dim oldMode = g.InterpolationMode
                g.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBicubic
                g.DrawImage(logoImg, New RectangleF(x, y, LOGO, LOGO))
                g.InterpolationMode = oldMode
                x += LOGO + LOGO_GAP
            End If

            ' Right block first, so the store block knows how wide it may run.
            Dim fTitle As Font = Theme.GetFont(ReportFont, 15, FontStyle.Bold)
            Dim fPeriod As Font = Theme.GetFont(ReportFont, 9)
            Dim titleText As String = _doc.Title
            Dim szTitle = g.MeasureString(titleText, fTitle)
            DrawInk(g, titleText, fTitle, Accent, bounds.Right - szTitle.Width, y - 2)
            Dim rightH As Single = szTitle.Height
            If _doc.PeriodValue <> "" Then
                Dim periodText As String = _doc.PeriodLabel & ": " & _doc.PeriodValue
                Dim szP = g.MeasureString(periodText, fPeriod)
                DrawInk(g, periodText, fPeriod, InkMuted, bounds.Right - szP.Width, y + szTitle.Height - 4)
                rightH += szP.Height
            End If
            Dim leftW As Single = Math.Max(120.0F, bounds.Right - szTitle.Width - 24 - x)

            ' Store name, then address / contact / TIN in small muted type.
            Dim fCompany As Font = Theme.GetFont(ReportFont, 14, FontStyle.Bold)
            Dim fDetail As Font = Theme.GetFont(ReportFont, 8)
            Using br As New SolidBrush(Ink), sf As New StringFormat(StringFormatFlags.NoWrap) With {.Trimming = StringTrimming.EllipsisCharacter}
                g.DrawString(_company, fCompany, br, New RectangleF(x, y, leftW, 26), sf)
            End Using
            Dim ly As Single = y + 25
            For Each detail In StoreDetails()
                Using br As New SolidBrush(InkMuted), sf As New StringFormat(StringFormatFlags.NoWrap) With {.Trimming = StringTrimming.EllipsisCharacter}
                    g.DrawString(detail, fDetail, br, New RectangleF(x, ly, leftW, 16), sf)
                End Using
                ly += 14
            Next

            Dim used As Single = Math.Max(Math.Max(LOGO, ly - y), rightH)
            Return y + CInt(Math.Ceiling(used)) + 12
        End Function

        ' Address, contact and TIN from Store Settings; blank ones are skipped.
        Private Shared Function StoreDetails() As List(Of String)
            Dim list As New List(Of String)
            Try
                If StoreSettings.StoreAddress <> "" Then list.Add(StoreSettings.StoreAddress)
                If StoreSettings.StoreContact <> "" Then list.Add(StoreSettings.StoreContact)
                If StoreSettings.StoreTin <> "" Then list.Add("VAT REG TIN: " & StoreSettings.StoreTin)
            Catch
            End Try
            Return list
        End Function

        ' Pages 2+: a slim running head - report title left, store right.
        Private Function DrawContinuationHeader(g As Graphics, bounds As Rectangle, startY As Integer) As Integer
            Dim y As Integer = startY
            Dim f As Font = Theme.GetFont(ReportFont, 10, FontStyle.Bold)
            DrawInk(g, _doc.Title & "  (continued)", f, Accent, bounds.Left, y)
            Dim fc As Font = Theme.GetFont(ReportFont, 8.5F)
            Dim sz = g.MeasureString(_company, fc)
            DrawInk(g, _company, fc, InkMuted, bounds.Right - sz.Width, y + 2)
            Return y + 24
        End Function

        Private Sub DrawFooter(g As Graphics, bounds As Rectangle, pageNo As Integer)
            Using rule As New Pen(RuleLight, 0.75F)
                g.DrawLine(rule, bounds.Left, bounds.Bottom + 4, bounds.Right, bounds.Bottom + 4)
            End Using
            Dim f As Font = Theme.GetFont(ReportFont, 8.5F, FontStyle.Regular)
            ' Left: when and by whom the report was made; right: the page.
            DrawInk(g, GeneratedText(), f, InkFaint, bounds.Left, bounds.Bottom + 12)
            Dim footerText As String = "Page " & pageNo.ToString()
            Dim sz = g.MeasureString(footerText, f)
            DrawInk(g, footerText, f, InkFaint, bounds.Right - sz.Width, bounds.Bottom + 12)
        End Sub

        ' Fixed once per job, so every page shows the same time.
        Private _generatedAt As DateTime = DateTime.Now

        Private Function GeneratedText() As String
            Dim t As String = "Generated " & _generatedAt.ToString("MMM d, yyyy h:mm tt")
            If _preparedBy <> "" Then t &= " by " & _preparedBy
            Return t
        End Function

        Private Function MeasureRowHeight(row As Row) As Integer
            Select Case row.Kind
                Case RowKind.Spacer : Return 18
                Case RowKind.SectionHeader : Return 34
                Case RowKind.TwoColHeader : Return 30
                Case RowKind.TotalRow, RowKind.TwoColTotalRow : Return 40
                Case RowKind.HighlightRow : Return 56
                Case RowKind.StatusRow : Return 40
                Case RowKind.Signatures : Return 150
                Case RowKind.TableHeader : Return 28
                Case RowKind.TableRow : Return 22
                Case RowKind.TableTotal : Return 34
                Case Else : Return 30
            End Select
        End Function

        Private Sub DrawRow(g As Graphics, row As Row, left As Integer, y As Integer, w As Integer)
            Dim right As Integer = left + w
            Dim col2X As Integer = left + CInt(w * 0.55)

            Select Case row.Kind

                Case RowKind.Spacer
                    ' nothing to draw

                Case RowKind.SectionHeader
                    ' Accent caps heading over a light rule.
                    Dim f As Font = Theme.GetFont(ReportFont, 9.5F, FontStyle.Bold)
                    DrawInk(g, row.Label.ToUpper(), f, Accent, left, y + 2)
                    Using rule As New Pen(RuleLight, 0.75F)
                        g.DrawLine(rule, left, y + 23, right, y + 23)
                    End Using

                Case RowKind.TwoColHeader
                    ' Label / Col1 / Col2 must sit on the same three positions as
                    ' TwoColRow and TwoColTotalRow below, or the captions do not
                    ' line up with the figures they head.
                    Dim f As Font = Theme.GetFont(ReportFont, 9.5F, FontStyle.Bold)
                        DrawInk(g, row.Label, f, InkMuted, left, y)
                        DrawInk(g, row.Col1, f, InkMuted, col2X, y)
                        Dim sz = g.MeasureString(row.Col2, f)
                        DrawInk(g, row.Col2, f, InkMuted, right - sz.Width, y)
                    Using rule As New Pen(RuleMedium, 0.75F)
                        g.DrawLine(rule, left, y + 24, right, y + 24)
                    End Using

                Case RowKind.DataRow
                    Dim valStyle As FontStyle = If(row.IsNegative, FontStyle.Italic, FontStyle.Regular)
                    Dim lf As Font = Theme.GetFont(ReportFont, 10.5F)
                        DrawInk(g, row.Label, lf, InkMuted, left, y)
                    Dim vf As Font = Theme.GetFont(ReportFont, 10.5F, valStyle)
                        Dim sz = g.MeasureString(row.Col1, vf)
                        DrawInk(g, row.Col1, vf, InkBody, right - sz.Width, y)

                Case RowKind.TwoColRow
                    Dim lf As Font = Theme.GetFont(ReportFont, 10.5F)
                        DrawInk(g, row.Label, lf, InkBody, left, y)
                        DrawInk(g, row.Col1, lf, InkBody, col2X, y)
                        Dim sz = g.MeasureString(row.Col2, lf)
                        DrawInk(g, row.Col2, lf, InkBody, right - sz.Width, y)

                Case RowKind.TotalRow
                    Using rule As New Pen(RuleMedium, 0.75F)
                        g.DrawLine(rule, left, y - 8, right, y - 8)
                    End Using
                    Dim f As Font = Theme.GetFont(ReportFont, 10.5F, FontStyle.Bold)
                        DrawInk(g, row.Label, f, Ink, left, y)
                        Dim sz = g.MeasureString(row.Col1, f)
                        DrawInk(g, row.Col1, f, Ink, right - sz.Width, y)

                Case RowKind.TwoColTotalRow
                    Using rule As New Pen(RuleMedium, 0.75F)
                        g.DrawLine(rule, left, y - 8, right, y - 8)
                    End Using
                    Dim f As Font = Theme.GetFont(ReportFont, 10.5F, FontStyle.Bold)
                        DrawInk(g, row.Label, f, Ink, left, y)
                        DrawInk(g, row.Col1, f, Ink, col2X, y)
                        Dim sz = g.MeasureString(row.Col2, f)
                        DrawInk(g, row.Col2, f, Ink, right - sz.Width, y)

                Case RowKind.HighlightRow
                    ' The grand total: a light band, then the accounting double rule.
                    Dim valStyle As FontStyle = If(row.IsNegative, FontStyle.Bold Or FontStyle.Italic, FontStyle.Bold)
                    Using br As New SolidBrush(Band)
                        g.FillRectangle(br, left, y - 8, right - left, 34)
                    End Using
                    Dim fLabel As Font = Theme.GetFont(ReportFont, 11.5F, FontStyle.Bold)
                    DrawInk(g, row.Label, fLabel, Ink, left + 8, y)
                    Dim fValue As Font = Theme.GetFont(ReportFont, 13, valStyle)
                    Dim szValue = g.MeasureString(row.Col1, fValue)
                    DrawInk(g, row.Col1, fValue, Ink, right - 8 - szValue.Width, y - 2)
                    ' classic accounting double-rule beneath a grand total
                    Using rule As New Pen(Ink, 1.0F)
                        g.DrawLine(rule, left, y + 28, right, y + 28)
                        g.DrawLine(rule, left, y + 31, right, y + 31)
                    End Using

                Case RowKind.StatusRow
                    Dim labelText As String = row.Label.ToUpper()
                    Dim f As Font = Theme.GetFont(ReportFont, 9.5F, FontStyle.Bold)
                        Dim sz = g.MeasureString(labelText, f)
                        Dim boxW As Single = sz.Width + 28
                        Dim bx As Single = left + (w - boxW) / 2
                        Using pen As New Pen(Ink, 1.0F)
                            If Not row.IsGood Then pen.DashStyle = Drawing2D.DashStyle.Dash
                            g.DrawRectangle(pen, bx, y, boxW, 28)
                        End Using
                        DrawInk(g, labelText, f, Ink, bx + 14, y + 6)

                Case RowKind.Signatures
                    DrawSignatures(g, left, y + 36, w)

                Case RowKind.TableHeader
                    DrawTableHeader(g, left, y, w)

                Case RowKind.TableRow
                    Dim f As Font = Theme.GetFont(ReportFont, 9.5F)
                        Dim filled = If(row.Cells, {}).Select(Function(c, i) (c, i)).
                                     Where(Function(t) Not String.IsNullOrEmpty(t.c)).ToList()
                        If filled.Count = 1 AndAlso _doc.Columns IsNot Nothing AndAlso
                           _doc.Columns.Count > 2 AndAlso
                           _doc.Columns(filled(0).i).Kind = ColumnKind.Text Then
                            ' A message line ("Nothing needs restocking right now.")
                            ' runs on across the empty columns instead of being cut
                            ' to "Nothing needs restoc..." inside one of them.
                            Dim totalW As Single = Math.Max(0.01F, _doc.Columns.Sum(Function(c) c.Weight))
                            Dim x0 As Single = left + w * _doc.Columns.Take(filled(0).i).Sum(Function(c) c.Weight) / totalW
                            Dim fi As Font = Theme.GetFont(ReportFont, 9.5F, FontStyle.Italic)
                            Using br As New SolidBrush(InkMuted)
                                g.DrawString(filled(0).c, fi, br, x0 + 2, y)
                            End Using
                        Else
                            DrawCells(g, row.Cells, f, InkBody, left, y, w)
                        End If
                    Using rule As New Pen(RuleLight, 0.5F)
                        g.DrawLine(rule, left, y + 19, right, y + 19)
                    End Using

                Case RowKind.TableTotal
                    Using br As New SolidBrush(Band)
                        g.FillRectangle(br, left, y + 2, right - left, 26)
                    End Using
                    Using rule As New Pen(RuleMedium, 0.75F)
                        g.DrawLine(rule, left, y + 2, right, y + 2)
                    End Using
                    Dim f As Font = Theme.GetFont(ReportFont, 10, FontStyle.Bold)
                        DrawCells(g, row.Cells, f, Ink, left, y + 8, w)
            End Select
        End Sub

        Private Sub DrawTableHeader(g As Graphics, left As Integer, y As Integer, w As Integer)
            If _doc.Columns Is Nothing Then Return
            Dim captions As String() = _doc.Columns.Select(Function(c) c.Header.ToUpper()).ToArray()
            ' A caption wider than its column steps down to 7.5pt before it is
            ' ever cut to "OPENI..." -- a heading that cannot be read is no heading.
            Dim totalW As Single = Math.Max(0.01F, _doc.Columns.Sum(Function(c) c.Weight))
            Dim size As Single = 8.5F
            Dim probe As Font = Theme.GetFont(ReportFont, 8.5F, FontStyle.Bold)
                For i As Integer = 0 To captions.Length - 1
                    Dim colW As Single = w * _doc.Columns(i).Weight / totalW - 6
                    If g.MeasureString(captions(i), probe).Width > colW Then size = 7.5F : Exit For
                Next
            Dim f As Font = Theme.GetFont(ReportFont, size, FontStyle.Bold)
            ' Captions on a light band, as a modern table head.
            Using br As New SolidBrush(Band)
                g.FillRectangle(br, left, y, w, 23)
            End Using
            DrawCells(g, captions, f, InkMuted, left, y + 4, w)
        End Sub

        ' One line of table cells: each column gets its weighted share of the
        ' width; text columns sit left, figures right, and anything too long
        ' for its column ends in "..." instead of running into the next one.
        Private Sub DrawCells(g As Graphics, cells As String(), f As Font, clr As Color,
                              left As Integer, y As Integer, w As Integer)
            Dim cols = _doc.Columns
            If cols Is Nothing OrElse cols.Count = 0 OrElse cells Is Nothing Then Return
            Dim totalW As Single = cols.Sum(Function(c) c.Weight)
            If totalW <= 0 Then Return
            Dim x As Single = left
            Using br As New SolidBrush(clr)
                For i As Integer = 0 To cols.Count - 1
                    Dim colW As Single = w * cols(i).Weight / totalW
                    Dim text As String = If(i < cells.Length, If(cells(i), ""), "")
                    If text <> "" Then
                        Using sf As New StringFormat(StringFormatFlags.NoWrap)
                            sf.Trimming = StringTrimming.EllipsisCharacter
                            sf.Alignment = If(cols(i).Kind = ColumnKind.Text,
                                              StringAlignment.Near, StringAlignment.Far)
                            g.DrawString(text, f, br, New RectangleF(x + 2, y, colW - 6, 20), sf)
                        End Using
                    End If
                    x += colW
                Next
            End Using
        End Sub

        ' Prepared by / Checked by / Approved by, side by side: caption, room
        ' to sign, a rule, then the name and position centred under the rule.
        ' A blank name leaves the rule to be filled in by hand.
        Private Sub DrawSignatures(g As Graphics, left As Integer, y As Integer, w As Integer)
            Dim signers = _doc.Signers
            If signers Is Nothing OrElse signers.Count = 0 Then Return
            Dim colW As Single = w / CSng(signers.Count)
            Dim fCap As Font = Theme.GetFont(ReportFont, 9.5F, FontStyle.Italic)
            Dim fName As Font = Theme.GetFont(ReportFont, 10.5F, FontStyle.Bold)
            Dim fPos As Font = Theme.GetFont(ReportFont, 9.5F)
            Using inkBr As New SolidBrush(Ink), mutedBr As New SolidBrush(InkMuted), rule As New Pen(Ink, 0.75F)
                Dim center As New StringFormat With {.Alignment = StringAlignment.Center}
                For i As Integer = 0 To signers.Count - 1
                    Dim s = signers(i)
                    Dim x As Single = left + i * colW
                    Dim lineL As Single = x + 8
                    Dim lineR As Single = x + colW - 16
                    g.DrawString(s.Caption & ":", fCap, mutedBr, x, y)
                    ' A drawn signature (Settings > Report Signatories) sits on
                    ' the rule, centred, as if signed by hand.
                    If s.Signature IsNot Nothing Then
                        Dim area As New RectangleF(lineL + 6, y + 16, lineR - lineL - 12, 50)
                        Dim k As Single = Math.Min(area.Width / s.Signature.Width, area.Height / s.Signature.Height)
                        Dim dw As Single = s.Signature.Width * k, dh As Single = s.Signature.Height * k
                        Dim oldMode = g.InterpolationMode
                        g.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBicubic
                        g.DrawImage(s.Signature, area.X + (area.Width - dw) / 2, area.Bottom - dh, dw, dh)
                        g.InterpolationMode = oldMode
                    End If
                    g.DrawLine(rule, lineL, y + 60, lineR, y + 60)
                    Dim box As New RectangleF(lineL, y + 64, lineR - lineL, 20)
                    If s.Name <> "" Then g.DrawString(s.Name, fName, inkBr, box, center)
                    If s.Position <> "" Then
                        g.DrawString(s.Position, fPos, mutedBr,
                                     New RectangleF(lineL, y + 84, lineR - lineL, 20), center)
                    End If
                Next
            End Using
        End Sub
    End Class

    ' =========================================================================
    '  PREVIEW FORM
    ' =========================================================================
    Private Class PreviewForm
        Inherits Form

        Public Sub New(doc As PrintDocument, report As ReportDoc,
                       companyName As String, preparedBy As String,
                       action As PreviewAction)
            Dim title As String = report.Title
            Me.Text = If(action = PreviewAction.SavePdf, "PDF Preview — ", "Print Preview — ") & title
            Me.KeyPreview = True
            AddHandler Me.KeyDown, Sub(s, e) If e.KeyCode = Keys.Escape Then Me.Close()
            ' Most of the screen, so the page is read at a comfortable size
            ' instead of squinting at a small window.
            Dim scr As Rectangle = Screen.PrimaryScreen.WorkingArea
            Me.Size = New Size(Math.Min(1200, CInt(scr.Width * 0.9)), CInt(scr.Height * 0.92))
            Me.MinimumSize = New Size(760, 560)
            Me.StartPosition = FormStartPosition.CenterScreen
            Me.MinimizeBox = False
            Me.MaximizeBox = True
            Me.BackColor = Theme.N50

            ' Header band in the dialog style: icon chip, H2 title, divider.
            Dim isPdfAction As Boolean = (action = PreviewAction.SavePdf)
            Dim titleBar As New Panel With {
                .Dock = DockStyle.Top, .Height = 60, .BackColor = Theme.N0
            }
            Dim lblTitle As New Label With {
                .Text = title, .Font = Theme.FontH2,
                .ForeColor = Theme.N900, .AutoSize = True,
                .Location = New Point(20 + 36 + Theme.S3, 11), .BackColor = Theme.Clear,
                .UseMnemonic = False
            }
            Dim lblKind As New Label With {
                .Text = If(isPdfAction, "PDF preview", "Print preview"), .Font = Theme.FontSmall,
                .ForeColor = Theme.N500, .AutoSize = True,
                .Location = New Point(lblTitle.Left + 1, 33), .BackColor = Theme.Clear,
                .UseMnemonic = False
            }
            AddHandler titleBar.Paint,
                Sub(s, e)
                    ModalFrame.DrawChip(e.Graphics, 20, (titleBar.Height - 36) \ 2, Tone.Brand,
                                        If(isPdfAction, Icons.Document, Icons.Print), 36)
                    Using pen As New Pen(Theme.N150)
                        e.Graphics.DrawLine(pen, 0, titleBar.Height - 1, titleBar.Width, titleBar.Height - 1)
                    End Using
                End Sub
            titleBar.Controls.AddRange({lblTitle, lblKind})

            Dim ppc As New PrintPreviewControl With {
                .Dock = DockStyle.Fill,
                .Document = doc,
                .Zoom = 1.0,
                .Columns = 1,
                .BackColor = Theme.N100
            }
            ' Fit the page to the window's width; the page scrolls vertically.
            AddHandler ppc.Resize,
                Sub()
                    Dim avail As Integer = ppc.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 40
                    If avail > 200 Then ppc.Zoom = Math.Min(1.6, avail / CDbl(PAGE_W))
                End Sub

            Dim btnBar As New Panel With {
                .Dock = DockStyle.Bottom, .Height = 64, .BackColor = Theme.N25
            }
            AddHandler btnBar.Paint,
                Sub(s, e)
                    Using pen As New Pen(Theme.N150)
                        e.Graphics.DrawLine(pen, 0, 0, btnBar.Width, 0)
                    End Using
                End Sub
            Dim btnClose As AppButton = AppButton.Create("Close", ButtonVariant.Secondary)
            btnClose.SurfaceColor = Theme.N25
            btnClose.Width = Math.Max(96, btnClose.PreferredWidth())
            AddHandler btnClose.Click, Sub() Me.Close()

            ' The one action this preview was opened for.
            Dim isPdf As Boolean = (action = PreviewAction.SavePdf)
            Dim btnGo As AppButton = AppButton.Create(If(isPdf, "Save as PDF", "Print"), ButtonVariant.Primary,
                                                      If(isPdf, Icons.Download, Icons.Print))
            btnGo.SurfaceColor = Theme.N25
            btnGo.Width = Math.Max(120, btnGo.PreferredWidth())
            AddHandler btnGo.Click,
                Sub()
                    If isPdf Then
                        ' Saved -> the job is done, so the preview closes itself.
                        If ReportExport.SavePdfWithDialog(report, companyName, preparedBy, Me) Then Me.Close()
                        Return
                    End If
                    Using pd As New PrintDialog()
                        pd.Document = doc
                        pd.AllowSomePages = False
                        pd.AllowSelection = False
                        pd.UseEXDialog = True
                        Dim printed As Boolean = False
                        Try
                            If pd.ShowDialog(Me) = DialogResult.OK Then
                                doc.Print()
                                printed = True
                            End If
                        Catch ex As Exception
                            ' No printer installed, spooler stopped, printer offline...
                            AppModal.Show("The report could not be printed: " & ErrorLog.ForUser(ex) &
                                          vbCrLf & vbCrLf & "Check that a printer is installed and switched on, " &
                                          "or use Save as PDF instead.", "Print Error",
                                          MessageBoxButtons.OK, MessageBoxIcon.Error)
                        End Try
                        If printed Then
                            ActivityLog.Record("REPORT_EXPORT", "report", Nothing,
                                               Strings.Left(report.Title & " (Print) - " & report.PeriodValue, 250))
                            Me.Close()
                        End If
                    End Using
                End Sub
            Me.AcceptButton = btnGo

            Dim lblHint As New Label With {
                .Text = If(isPdf, "Check the report, then save it as a PDF file.",
                                  "Check the report, then send it to the printer."),
                .Font = Theme.FontBody, .ForeColor = Theme.N600,
                .AutoSize = True, .BackColor = Theme.Clear
            }

            AddHandler btnBar.Resize,
                Sub()
                    Dim cy As Integer = (btnBar.Height - btnGo.Height) \ 2
                    btnGo.Location = New Point(btnBar.Width - btnGo.Width - 20, cy)
                    btnClose.Location = New Point(btnGo.Left - btnClose.Width - 10, cy)
                    lblHint.Location = New Point(20, (btnBar.Height - lblHint.Height) \ 2)
                End Sub

            btnBar.Controls.AddRange({lblHint, btnClose, btnGo})

            Me.Controls.Add(ppc)
            Me.Controls.Add(btnBar)
            Me.Controls.Add(titleBar)
        End Sub
    End Class

    ' Draws text in a solid ink and disposes the brush (the printed output is
    ' identical to g.DrawString with a New SolidBrush).
    Private Shared Sub DrawInk(g As Graphics, s As String, f As Font, ink As Color, x As Single, y As Single)
        Using br As New SolidBrush(ink)
            g.DrawString(s, f, br, x, y)
        End Using
    End Sub

End Class
