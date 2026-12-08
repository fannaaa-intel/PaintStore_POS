Imports System.Drawing
Imports System.Globalization
Imports System.Windows.Forms

' =============================================================================
'  PageKit  —  shared pieces for the list pages that were written before the UI
'  library (Procurement, Accountant and Admin). Each page keeps its own
'  helpers' names and call sites, and the helper bodies hand off to these, so
'  every list page gets the same look without touching its queries or events:
'
'    IntroLabel     the one-line page summary that replaces the big title
'    ActionButton   "+  New X" / "PDF" / "Print" ...  ->  AppButton
'    SummaryCard    a KpiCard driven by a hidden Label the page already updates
'    KpiStrip       padding and height for a row of KpiCards
'    SearchBox      AppTextBox with the search glyph
'    ColLabel       uppercase header label for the grey N100 column band
'    PagerButton    "‹" / "›"  ->  icon buttons
'    EmptyHost      an EmptyState filling a list area
' =============================================================================
Public NotInheritable Class PageKit

    Private Sub New()
    End Sub

    ' ── Page intro row ───────────────────────────────────────────────────────
    ''' <summary>Height of the row holding the page summary and its buttons.</summary>
    Public Shared ReadOnly Property ActionRowH As Integer
        Get
            Return Theme.Dense(56, 48)
        End Get
    End Property

    ''' <summary>The page's one-line summary (body text, N600).</summary>
    Public Shared Function IntroLabel(text As String) As Label
        Return New Label With {
            .Text = text, .Font = Theme.FontBody, .ForeColor = Theme.N600,
            .AutoSize = True, .BackColor = Theme.Clear, .UseMnemonic = False}
    End Function

    ''' <summary>Filter caption ("From", "Status") in body text.</summary>
    Public Shared Function FilterCaption(text As String) As Label
        Return New Label With {
            .Text = text, .Font = Theme.FontBody, .ForeColor = Theme.N600,
            .AutoSize = True, .BackColor = Theme.Clear, .UseMnemonic = False}
    End Function

    ' ── Buttons ──────────────────────────────────────────────────────────────
    ''' <summary>
    ''' An AppButton for an old flat action button. A leading "+" becomes the
    ''' Add glyph. The old brand-green fill means Primary, red means Danger,
    ''' anything else Secondary.
    ''' </summary>
    Public Shared Function ActionButton(text As String, rest As Color) As AppButton
        Dim t As String = If(text, "").Trim()
        Dim glyph As String = ""
        If t.StartsWith("+") Then
            t = t.TrimStart("+"c).Trim()
            glyph = Icons.Add
        End If
        If glyph = "" Then glyph = GlyphFor(t)
        Dim kind As ButtonVariant = ButtonVariant.Secondary
        If rest.ToArgb() = Theme.Primary.ToArgb() Then
            kind = ButtonVariant.Primary
        ElseIf rest.ToArgb() = Theme.Danger.ToArgb() Then
            kind = ButtonVariant.Danger
        End If
        Dim b As AppButton = AppButton.Create(t, kind, glyph)
        b.Anchor = AnchorStyles.Top Or AnchorStyles.Right
        Return b
    End Function

    Private Shared Function GlyphFor(text As String) As String
        Dim s As String = text.ToLowerInvariant()
        If s.Contains("pdf") OrElse s.Contains("excel") OrElse s.Contains("export") OrElse
           s.Contains("download") Then Return Icons.Download
        If s.Contains("print") Then Return Icons.Print
        If s.Contains("save") Then Return Icons.Save
        If s.Contains("delete") OrElse s.Contains("remove") Then Return Icons.Delete
        If s.Contains("edit") Then Return Icons.Edit
        If s.Contains("backup") OrElse s.Contains("restore") Then Return Icons.Sync
        If s.Contains("add") OrElse s.Contains("new") OrElse s.Contains("record") Then Return Icons.Add
        Return ""
    End Function

    ''' <summary>The pager's ‹ / › buttons as Secondary icon buttons.</summary>
    Public Shared Function PagerButton(glyphText As String) As AppButton
        Dim back As Boolean = glyphText.Contains("‹") OrElse glyphText.Contains("<")
        Dim b As AppButton = AppButton.IconOnly(If(back, Icons.ChevronLeft, Icons.ChevronRight),
                                                If(back, "Previous page", "Next page"),
                                                ButtonVariant.Secondary)
        b.SurfaceColor = Theme.N0
        b.TabStop = False
        Return b
    End Function

    ' ── KPI cards ────────────────────────────────────────────────────────────
    ''' <summary>Height of a strip holding one row of KpiCards.</summary>
    Public Shared ReadOnly Property KpiStripH As Integer
        Get
            Return Theme.KpiH + Card.Inset * 2 + Theme.S2
        End Get
    End Property

    ''' <summary>Strip padding so the cards' shadows line up with the page edge.</summary>
    Public Shared Function KpiStripPadding(sidePad As Integer) As Padding
        Dim inset As Integer = Card.Inset
        Return New Padding(sidePad - inset, 0, sidePad - inset, Theme.S2)
    End Function

    ''' <summary>
    ''' A KpiCard whose figure follows a Label the page already writes to
    ''' (valueLabel.Text = Money(x)). The label is never shown. Pesos and whole
    ''' numbers count up; any other text is shown as written.
    ''' </summary>
    Public Shared Function SummaryCard(caption As String, valueClr As Color, footnote As String,
                                       ByRef valueLabel As Label,
                                       Optional ByRef footLabel As Label = Nothing,
                                       Optional glyph As String = Nothing) As KpiCard
        Dim card As New KpiCard With {
            .Dock = DockStyle.Fill, .Margin = New Padding(0),
            .Caption = SentenceCase(caption), .Footnote = If(footnote, ""),
            .Glyph = If(glyph, GlyphForCaption(caption)), .ChipTone = ToneFor(valueClr, caption)}
        valueLabel = BindValue(card)
        Dim foot As New Label With {.Visible = False, .Text = If(footnote, "")}
        AddHandler foot.TextChanged, Sub() card.Footnote = foot.Text
        card.Controls.Add(foot)
        footLabel = foot
        Return card
    End Function

    ''' <summary>A hidden label inside card; setting its Text sets the card's figure.</summary>
    Public Shared Function BindValue(card As KpiCard) As Label
        Dim lbl As New Label With {.Visible = False, .Text = "0"}
        AddHandler lbl.TextChanged, Sub() ShowText(card, lbl.Text)
        card.Controls.Add(lbl)
        Return lbl
    End Function

    Private Shared Sub ShowText(card As KpiCard, text As String)
        Dim t As String = If(text, "").Trim()
        Dim n As Decimal
        If t.StartsWith(Fmt.PesoSign) AndAlso
           Decimal.TryParse(t.Substring(Fmt.PesoSign.Length), NumberStyles.Number, CultureInfo.InvariantCulture, n) Then
            Dim dec As Integer = If(t.Contains("."), t.Length - t.LastIndexOf("."c) - 1, 0)
            card.Formatter = Function(v) Fmt.Peso(v, dec)
            card.DisplayText = Nothing
            card.Value = n
        ElseIf t <> "" AndAlso t.All(Function(ch) Char.IsDigit(ch) OrElse ch = ","c) AndAlso
               Decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, n) Then
            card.Formatter = Function(v) v.ToString("N0", CultureInfo.InvariantCulture)
            card.DisplayText = Nothing
            card.Value = n
        Else
            card.DisplayText = t
        End If
    End Sub

    Private Shared Function SentenceCase(caption As String) As String
        ' "Amount Paid" -> "Amount paid"; acronyms (PO, VAT) stay.
        Dim words As String() = If(caption, "").Split(" "c)
        For i As Integer = 1 To words.Length - 1
            Dim w As String = words(i)
            If w.Length > 1 AndAlso Char.IsUpper(w(0)) AndAlso Not Char.IsUpper(w(1)) Then
                words(i) = Char.ToLowerInvariant(w(0)) & w.Substring(1)
            End If
        Next
        Return String.Join(" ", words)
    End Function

    Private Shared Function ToneFor(valueClr As Color, caption As String) As Tone
        Dim argb As Integer = valueClr.ToArgb()
        If argb = Theme.Danger.ToArgb() Then Return Tone.Danger
        If argb = Theme.Warning.ToArgb() Then Return Tone.Warning
        Dim c As String = caption.ToLowerInvariant()
        If c.Contains("owed") OrElse c.Contains("unpaid") OrElse c.Contains("pending") OrElse
           c.Contains("waiting") OrElse c.Contains("partly") Then Return Tone.Warning
        If c.Contains("reject") OrElse c.Contains("void") OrElse c.Contains("expense") OrElse
           c.Contains("damage") OrElse c.Contains("refund") Then Return Tone.Danger
        If c.Contains("paid") OrElse c.Contains("approved") OrElse c.Contains("income") OrElse
           c.Contains("sales") OrElse c.Contains("revenue") OrElse c.Contains("profit") Then Return Tone.Success
        If c.Contains("deliver") OrElse c.Contains("order") Then Return Tone.Info
        Return Tone.Brand
    End Function

    Private Shared Function GlyphForCaption(caption As String) As String
        Dim c As String = If(caption, "").ToLowerInvariant()
        If c.Contains("reject") OrElse c.Contains("void") Then Return Icons.ErrorBadge
        If c.Contains("waiting") OrElse c.Contains("pending") OrElse c.Contains("approval") Then Return Icons.Clock
        If c.Contains("approved") OrElse c.Contains("complete") Then Return Icons.Completed
        If c.Contains("deliver") Then Return Icons.Truck
        If c.Contains("owed") OrElse c.Contains("unpaid") OrElse c.Contains("partly") OrElse
           c.Contains("payable") Then Return Icons.Warning
        If c.Contains("payment") OrElse c.Contains("paid") Then Return Icons.Card
        If c.Contains("order") Then Return Icons.Document
        If c.Contains("user") OrElse c.Contains("staff") OrElse c.Contains("account") Then Return Icons.People
        If c.Contains("supplier") Then Return Icons.Contact
        If c.Contains("product") OrElse c.Contains("item") OrElse c.Contains("stock") OrElse
           c.Contains("unit") Then Return Icons.Box
        If c.Contains("categor") Then Return Icons.Tag
        If c.Contains("formula") OrElse c.Contains("color") OrElse c.Contains("colour") Then Return Icons.Repair
        If c.Contains("transaction") OrElse c.Contains("record") OrElse c.Contains("entries") OrElse
           c.Contains("activity") Then Return Icons.List
        If c.Contains("value") OrElse c.Contains("amount") OrElse c.Contains("total") OrElse
           c.Contains("sales") OrElse c.Contains("income") OrElse c.Contains("revenue") OrElse
           c.Contains("expense") OrElse c.Contains("cost") OrElse c.Contains("profit") Then Return Icons.Calculator
        Return Icons.Chart
    End Function

    ''' <summary>The badge tone whose text colour is nearest to an old chip colour.</summary>
    Public Shared Function ToneOf(fore As Color) As Tone
        Dim best As Tone = Tone.Neutral
        Dim bestD As Integer = Integer.MaxValue
        For Each t As Tone In [Enum].GetValues(GetType(Tone))
            For Each c As Color In {StatusBadge.Colors(t).text, StatusBadge.Colors(t).solid}
                Dim dr As Integer = CInt(c.R) - fore.R, dg As Integer = CInt(c.G) - fore.G, db As Integer = CInt(c.B) - fore.B
                Dim d As Integer = dr * dr + dg * dg + db * db
                If d < bestD Then bestD = d : best = t
            Next
        Next
        Return best
    End Function

    ' ── Inputs ───────────────────────────────────────────────────────────────
    ''' <summary>A search field (AppTextBox with the search glyph).</summary>
    Public Shared Function SearchBox(placeholder As String, width As Integer) As AppTextBox
        Return New AppTextBox With {
            .Glyph = Icons.Search, .Placeholder = If(placeholder, "").TrimEnd("…"c, "."c),
            .Width = width}
    End Function

    ' ── Tables ───────────────────────────────────────────────────────────────
    ''' <summary>An uppercase column label centred in the N100 header band.</summary>
    Public Shared Function ColLabel(text As String) As Label
        Dim l As Label = TableStyle.HeaderLabel(text)
        l.AutoSize = True
        l.Top = (Theme.HeaderRowH - l.PreferredHeight) \ 2
        Return l
    End Function

    ''' <summary>
    ''' An empty state filling a list area. The message's first sentence is the
    ''' title and the rest the hint.
    ''' </summary>
    Public Shared Function EmptyHost(message As String, Optional glyph As String = "") As Panel
        Dim msg As String = If(message, "").Trim()
        Dim title As String = msg
        Dim hint As String = ""
        Dim cut As Integer = msg.IndexOf(". ", StringComparison.Ordinal)
        If cut > 0 Then
            title = msg.Substring(0, cut)
            hint = msg.Substring(cut + 2).Trim()
        End If
        title = title.TrimEnd("."c)
        Dim host As New Panel With {.Dock = DockStyle.Fill, .BackColor = Theme.N0, .MinimumSize = New Size(0, 160)}
        Dim es As Control = EmptyState.Create(title, hint, If(glyph = "", Icons.List, glyph))
        es.Dock = DockStyle.Fill
        host.Controls.Add(es)
        Return host
    End Function

    ''' <summary>
    ''' A card holding an EmptyState, for card lists (Purchase Orders, Receive
    ''' Goods...). The caller sets Location and Width as before.
    ''' </summary>
    Public Shared Function EmptyCard(title As String, message As String, Optional glyph As String = "") As Panel
        Dim card As New Card With {.Height = Theme.Dense(200, 176)}
        card.Padding = New Padding(Card.Inset + Theme.RadiusLg, Card.Inset + Theme.RadiusLg \ 2,
                                   Card.Inset + Theme.RadiusLg, Card.Inset + Theme.RadiusLg \ 2)
        Dim es As Control = EmptyState.Create(If(title, "").TrimEnd("."c), If(message, ""),
                                              If(glyph = "", Icons.List, glyph))
        es.Dock = DockStyle.Fill
        card.Controls.Add(es)
        Return card
    End Function

    ''' <summary>A row or card status chip: a StatusBadge toned from the old accent colour.</summary>
    Public Shared Function Chip(text As String, accent As Color) As StatusBadge
        Return New StatusBadge With {.Text = text, .BadgeTone = ToneOf(accent),
                                     .Anchor = AnchorStyles.Top Or AnchorStyles.Right}
    End Function
End Class
