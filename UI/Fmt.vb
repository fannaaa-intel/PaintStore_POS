Imports System.Globalization

' =============================================================================
'  Fmt  —  one way to write money, quantities, dates and times ON SCREEN.
'      Fmt.Peso(1234.5)        -> "₱1,234.50"     (negative: "−₱1,234.50")
'      Fmt.Date(d)             -> "Dec 8, 2026"
'      Fmt.DateTime(d)         -> "Dec 8, 2026 · 2:05 PM"
'      Fmt.Time(d)             -> "2:05 PM"
'  Printed receipts and report pages keep their own formats (owner rule:
'  printouts stay visually identical), so ReceiptPrinter / ReportPrinter
'  do not use this.
' =============================================================================
Public NotInheritable Class Fmt

    Private Sub New()
    End Sub

    Public Const PesoSign As String = ChrW(&H20B1)        ' ₱
    Private Const MinusSign As String = ChrW(&H2212)      ' −  (true minus, same width as +)
    Private Shared ReadOnly Inv As CultureInfo = CultureInfo.InvariantCulture

    Public Shared Function Peso(amount As Decimal, Optional decimals As Integer = 2) As String
        Dim s As String = Math.Abs(amount).ToString("N" & decimals, Inv)
        Return If(amount < 0, MinusSign, "") & PesoSign & s
    End Function

    Public Shared Function Peso(amount As Double, Optional decimals As Integer = 2) As String
        Return Peso(CDec(amount), decimals)
    End Function

    ''' <summary>Whole pesos for KPI figures and chart labels: ₱12,345.</summary>
    Public Shared Function PesoWhole(amount As Decimal) As String
        Return Peso(amount, 0)
    End Function

    Public Shared Function Qty(n As Decimal) As String
        If n = Decimal.Truncate(n) Then Return n.ToString("N0", Inv)
        Return n.ToString("N2", Inv).TrimEnd("0"c).TrimEnd("."c)
    End Function

    Public Shared Function Qty(n As Integer) As String
        Return n.ToString("N0", Inv)
    End Function

    Public Shared Function [Date](d As Date) As String
        Return d.ToString("MMM d, yyyy", Inv)
    End Function

    Public Shared Function [Date](d As Date?) As String
        Return If(d.HasValue, [Date](d.Value), "—")
    End Function

    Public Shared Function DateTime(d As Date) As String
        Return d.ToString("MMM d, yyyy", Inv) & " · " & d.ToString("h:mm tt", Inv)
    End Function

    Public Shared Function Time(d As Date) As String
        Return d.ToString("h:mm tt", Inv)
    End Function

    ''' <summary>"Good morning" / "Good afternoon" / "Good evening" for dashboards.</summary>
    Public Shared Function Greeting(Optional at As Date? = Nothing) As String
        Dim h As Integer = If(at, Now).Hour
        If h < 12 Then Return "Good morning"
        If h < 18 Then Return "Good afternoon"
        Return "Good evening"
    End Function

    ''' <summary>Initials for an avatar circle ("Maria Santos" -> "MS").</summary>
    Public Shared Function Initials(name As String) As String
        Dim parts = If(name, "").Split({" "c, "."c, "_"c}, StringSplitOptions.RemoveEmptyEntries)
        If parts.Length = 0 Then Return "?"
        If parts.Length = 1 Then Return parts(0).Substring(0, Math.Min(2, parts(0).Length)).ToUpperInvariant()
        Return (parts(0)(0) & parts(parts.Length - 1)(0)).ToString().ToUpperInvariant()
    End Function
End Class
