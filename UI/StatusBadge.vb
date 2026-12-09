Imports System.ComponentModel
Imports System.Drawing
Imports System.Windows.Forms

Public Enum Tone
    Neutral
    Success
    Warning
    Caution
    Danger
    Info
    Brand
End Enum

' =============================================================================
'  StatusBadge  —  the pill that carries every status word, with ONE central
'  mapping (ToneFor) so "Paid", "Completed" and "Normal" are always green,
'  "Overdue" is always red, everywhere. Status is never colour alone: the
'  word is always printed.
'
'      Dim b As New StatusBadge With {.Text = "Pending"}   ' warning, pulsing dot
'      StatusBadge.Draw(g, New Point(x, y), "Paid")          ' in a painted table
' =============================================================================
<DesignerCategory("Code")>
Public Class StatusBadge
    Inherits Control

    Private _tone As Tone = Tone.Neutral
    Private _autoTone As Boolean = True
    Private _dot As Boolean = True
    Private _pulse As Boolean

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.SupportsTransparentBackColor, True)
        BackColor = Theme.Clear
        Font = Theme.Semibold(8.5F)
        Height = Theme.BadgeH
        TabStop = False
    End Sub

    ' ── The one mapping ──────────────────────────────────────────────────────
    Public Shared Function ToneFor(status As String) As Tone
        Dim s As String = If(status, "").Trim().ToLowerInvariant()
        Select Case s
            Case "paid", "completed", "complete", "normal", "received", "delivered", "active",
                 "in stock", "fully paid", "fully received", "open", "open shift", "success", "done",
                 "posted", "settled", "verified", "put away", "stored"
                Return Tone.Success
            Case "low", "low stock"
                Return Tone.Caution
            Case "partial", "partially paid", "partially received", "partially refunded", "pending",
                 "due today", "due soon", "critical", "unpaid", "awaiting", "for approval", "in transit",
                 "on hold", "held", "processing", "review", "submitted", "requested", "warning"
                Return Tone.Warning
            Case "out", "out of stock", "overdue", "voided", "void", "rejected", "failed", "error",
                 "refunded", "damaged", "defective", "short", "missing", "returned", "locked", "denied"
                Return Tone.Danger
            Case "ordered", "sent", "approved", "quoted", "new", "info", "scheduled", "issued", "shipped"
                Return Tone.Info
            Case "draft", "cancelled", "canceled", "inactive", "archived", "closed", "read-only", "expired",
                 "disabled", "none", "n/a"
                Return Tone.Neutral
        End Select
        If s.StartsWith("partial") Then Return Tone.Warning
        If s.StartsWith("overdue") Then Return Tone.Danger
        If s.StartsWith("due") Then Return Tone.Warning
        Return Tone.Neutral
    End Function

    ''' <summary>A status that is waiting on someone gets a pulsing dot.</summary>
    Public Shared Function IsLive(status As String) As Boolean
        Dim s As String = If(status, "").Trim().ToLowerInvariant()
        Return s = "pending" OrElse s = "open" OrElse s = "open shift" OrElse s = "for approval" OrElse
               s = "awaiting" OrElse s = "in transit" OrElse s = "processing" OrElse s = "submitted"
    End Function

    ''' <summary>(text on tint, tint, solid) for a tone.</summary>
    Public Shared Function Colors(t As Tone) As (text As Color, bg As Color, solid As Color)
        Select Case t
            Case Tone.Success : Return (Theme.SuccessText, Theme.SuccessBg, Theme.Success)
            Case Tone.Warning : Return (Theme.WarningText, Theme.WarningBg, Theme.Warning)
            Case Tone.Caution : Return (Theme.CautionText, Theme.CautionBg, Theme.Caution)
            Case Tone.Danger : Return (Theme.DangerText, Theme.DangerBg, Theme.Danger)
            Case Tone.Info : Return (Theme.InfoText, Theme.InfoBg, Theme.Info)
            Case Tone.Brand : Return (Theme.Brand700, Theme.Brand50, Theme.Brand500)
            Case Else : Return (Theme.N700, Theme.N100, Theme.N500)
        End Select
    End Function

    ' ── Painting (shared with hand-painted tables) ───────────────────────────
    Public Shared Function Measure(text As String, Optional withDot As Boolean = True) As Size
        Dim tw As Integer = TextRenderer.MeasureText(If(text, ""), Theme.Semibold(8.5F)).Width
        Return New Size(tw + 12 + If(withDot, 10, 0), Theme.BadgeH)
    End Function

    ''' <summary>Paints a badge with its top-left at pt; returns its width.</summary>
    Public Shared Function Draw(g As Graphics, pt As Point, text As String,
                                Optional toneOverride As Tone? = Nothing,
                                Optional withDot As Boolean = True,
                                Optional pulse As Boolean = False) As Integer
        Dim t As Tone = If(toneOverride, ToneFor(text))
        Dim c = Colors(t)
        Dim sz = Measure(text, withDot)
        Dim rect As New Rectangle(pt, sz)
        Dim oldMode = g.SmoothingMode
        Surface.HighQuality(g)
        Surface.Fill(g, rect, Theme.RadiusPill, c.bg)
        Dim x As Integer = rect.X + 8
        If withDot Then
            Dim cy As Single = rect.Y + rect.Height / 2.0F
            If pulse AndAlso Motion.Enabled Then
                ' A soft ring that breathes out from the dot.
                Dim p As Double = Motion.Phase(1600)
                Dim r As Single = CSng(3 + 4 * p)
                Using br As New SolidBrush(Theme.Alpha(c.solid, CInt(110 * (1 - p))))
                    g.FillEllipse(br, x + 3 - r, cy - r, r * 2, r * 2)
                End Using
            End If
            Using br As New SolidBrush(c.solid)
                g.FillEllipse(br, x, cy - 3, 6, 6)
            End Using
            x += 10
        End If
        TextRenderer.DrawText(g, text, Theme.Semibold(8.5F), New Rectangle(x - 2, rect.Y, rect.Right - x, rect.Height),
                              c.text, Surface.TextCenter)
        g.SmoothingMode = oldMode
        Return sz.Width
    End Function

    ' ── Control properties ───────────────────────────────────────────────────
    ''' <summary>Set to override ToneFor(Text).</summary>
    Public Property BadgeTone As Tone
        Get
            Return If(_autoTone, ToneFor(Text), _tone)
        End Get
        Set(value As Tone)
            _tone = value
            _autoTone = False
            Invalidate()
        End Set
    End Property

    <DefaultValue(True)>
    Public Property ShowDot As Boolean
        Get
            Return _dot
        End Get
        Set(value As Boolean)
            _dot = value
            FitSize()
        End Set
    End Property

    ''' <summary>Breathing dot for live states ("Pending", "Open shift").</summary>
    Public Property Pulse As Boolean
        Get
            Return _pulse
        End Get
        Set(value As Boolean)
            _pulse = value
            If value Then Motion.Ticker(Me, 40) Else Motion.StopTicker(Me)
            Invalidate()
        End Set
    End Property

    Protected Overrides Sub OnTextChanged(e As EventArgs)
        MyBase.OnTextChanged(e)
        If IsLive(Text) AndAlso Not _pulse Then Pulse = True
        FitSize()
    End Sub

    Private Sub FitSize()
        Dim sz = Measure(Text, _dot)
        Size = New Size(sz.Width + 2, sz.Height + 2)
        Invalidate()
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Draw(e.Graphics, New Point(1, 1), Text, BadgeTone, _dot, _pulse)
    End Sub
End Class
