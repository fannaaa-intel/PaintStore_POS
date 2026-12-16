Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

' =============================================================================
'  LiveKit  -  the two small pieces every role dashboard shares (Dec 2026).
'
'  WaitTile  "Waiting on you": a slim clickable card with an icon chip, one
'            line saying what is waiting, a grey hint, and a breathing dot
'            while there is work (a grey check when there is none).
'  LiveNote  "● Live · updated 11:20 AM" for the page header; the dot breathes
'            so the page never looks frozen.
'
'  Same look as the Inventory (TodoTile) and Procurement (WaitTile) strips.
'  Used by the Cashier Home and the Accountant Dashboard.
' =============================================================================
Public Module LiveKit

    Public Const TileH As Integer = 64

    Public Function WaitTile(glyph As String, tone As Tone, title As String, hint As String,
                             pending As Boolean, onClick As Action) As Card
        Dim card As New Card With {.Dock = DockStyle.Fill, .Margin = New Padding(0), .Clickable = True}
        Dim c = StatusBadge.Colors(If(pending, tone, Tone.Neutral))
        Dim ic As New BufferedPanel With {.Size = New Size(36, 36), .BackColor = Theme.Clear}
        AddHandler ic.Paint,
            Sub(sn, ev)
                ev.Graphics.SmoothingMode = SmoothingMode.AntiAlias
                Using br As New SolidBrush(c.bg)
                    ev.Graphics.FillRoundedRectangle(br, New Rectangle(0, 0, 35, 35), Theme.RadiusMd)
                End Using
                TextRenderer.DrawText(ev.Graphics, If(pending, glyph, Icons.Check), Icons.IconFont(16),
                                      New Rectangle(0, 0, 36, 36), c.text,
                                      TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            End Sub
        Dim lblTitle As New Label With {
            .Text = title, .Font = Theme.Semibold(10.5F), .ForeColor = If(pending, Theme.N900, Theme.N600),
            .AutoSize = False, .AutoEllipsis = True, .Height = 20, .BackColor = Theme.Clear, .UseMnemonic = False}
        Dim lblHint As New Label With {
            .Text = hint, .Font = Theme.Regular(8.5F), .ForeColor = Theme.N500,
            .AutoSize = False, .AutoEllipsis = True, .Height = 16, .BackColor = Theme.Clear, .UseMnemonic = False}
        Dim dot As New BufferedPanel With {.Size = New Size(16, 16), .BackColor = Theme.Clear, .Visible = pending}
        AddHandler dot.Paint,
            Sub(sn, ev)
                Dim g = ev.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim solid As Color = StatusBadge.Colors(tone).solid
                If Motion.Enabled Then
                    Dim ph As Double = Motion.Phase(1600)
                    Dim r As Single = CSng(3 + 4 * ph)
                    Using br As New SolidBrush(Theme.Alpha(solid, CInt(110 * (1 - ph))))
                        g.FillEllipse(br, 8 - r, 8 - r, r * 2, r * 2)
                    End Using
                End If
                Using br As New SolidBrush(solid)
                    g.FillEllipse(br, 4.0F, 4.0F, 8, 8)
                End Using
            End Sub
        If pending Then Motion.Ticker(dot, 60)
        card.Controls.AddRange({ic, lblTitle, lblHint, dot})
        AddHandler card.Resize,
            Sub()
                Dim pad = card.Padding
                Dim h As Integer = card.Height - pad.Vertical
                ic.Location = New Point(pad.Left, pad.Top + (h - ic.Height) \ 2)
                Dim tx As Integer = ic.Right + 12
                Dim w As Integer = Math.Max(40, card.Width - pad.Right - tx - 22)
                lblTitle.SetBounds(tx, pad.Top + (h - 36) \ 2, w, 20)
                lblHint.SetBounds(tx, lblTitle.Bottom, w, 16)
                dot.Location = New Point(card.Width - pad.Right - dot.Width, pad.Top + (h - dot.Height) \ 2)
            End Sub
        AddHandler card.Click, Sub(sn, ev) onClick()
        Tips.Set(card, title & " - click to open")
        Return card
    End Function

    ''' <summary>A row of three wait tiles, equal widths.</summary>
    Public Function WaitRow(tiles As Card()) As TableLayoutPanel
        Dim row As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = tiles.Length, .RowCount = 1, .BackColor = Theme.PageBg,
            .Margin = New Padding(0), .Padding = New Padding(0)}
        For i = 0 To tiles.Length - 1
            row.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F / tiles.Length))
        Next
        row.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
        For i = 0 To tiles.Length - 1
            row.Controls.Add(tiles(i), i, 0)
        Next
        Return row
    End Function

    ''' <summary>"● Live · updated h:mm tt", right-aligned in its box.</summary>
    Public Function LiveNote(updatedAt As DateTime, Optional back As Color = Nothing) As BufferedPanel
        Dim live As New BufferedPanel With {.Size = New Size(200, 18), .BackColor = If(back.IsEmpty, Theme.Clear, back)}
        Dim txt As String = "Live  " & ChrW(183) & "  updated " & updatedAt.ToString("h:mm tt")
        AddHandler live.Paint,
            Sub(sn, ev)
                Dim g = ev.Graphics
                g.SmoothingMode = SmoothingMode.AntiAlias
                Dim tw As Integer = TextRenderer.MeasureText(txt, Theme.Regular(8.5F)).Width
                Dim tx As Integer = live.Width - tw
                TextRenderer.DrawText(g, txt, Theme.Regular(8.5F), New Point(tx, 1), Theme.N500)
                If Motion.Enabled Then
                    Dim ph As Double = Motion.Phase(1800)
                    Dim r As Single = CSng(3 + 4 * ph)
                    Using br As New SolidBrush(Theme.Alpha(Theme.Success, CInt(120 * (1 - ph))))
                        g.FillEllipse(br, tx - 9 - r, 9 - r, r * 2, r * 2)
                    End Using
                End If
                Using br As New SolidBrush(Theme.Success)
                    g.FillEllipse(br, tx - 13.0F, 5.0F, 8, 8)
                End Using
            End Sub
        Motion.Ticker(live, 60)
        Return live
    End Function

    ''' <summary>
    ''' The live check for a screen: every intervalMs, unless the window is idle
    ''' or the user is typing on the page, reads signature(); when it differs
    ''' from the last one, runs onChange. Stops itself once root has left the
    ''' container. The caller keeps the returned timer and disposes the old
    ''' one before starting another (nothing when the first read fails).
    ''' </summary>
    Public Function Watch(container As Control, root As Control, signature As Func(Of String),
                          onChange As Action, Optional intervalMs As Integer = 30000) As Timer
        Dim seen As String = signature()
        If seen = "" Then Return Nothing
        Dim t As New Timer With {.Interval = intervalMs}
        AddHandler t.Tick,
            Sub()
                If PageGone(container, root) Then
                    t.Stop()
                    Return
                End If
                If WindowIdle(container) OrElse UserIsTyping(container) Then Return
                Dim now As String = signature()
                If now = "" OrElse now = seen Then Return
                seen = now
                onChange()
            End Sub
        t.Start()
        Return t
    End Function

    Public Sub Unwatch(ByRef t As Timer)
        If t Is Nothing Then Return
        t.Stop()
        t.Dispose()
        t = Nothing
    End Sub

    ''' <summary>True while a text box on the page has the keyboard focus.</summary>
    Public Function UserIsTyping(container As Control) As Boolean
        Dim f As Form = container.FindForm()
        If f Is Nothing Then Return False
        Dim c As Control = f.ActiveControl
        While TypeOf c Is ContainerControl AndAlso CType(c, ContainerControl).ActiveControl IsNot Nothing
            c = CType(c, ContainerControl).ActiveControl
        End While
        Return c IsNot Nothing AndAlso TypeOf c Is TextBoxBase AndAlso container.Contains(c)
    End Function

    ''' <summary>
    ''' The strip's home on a list screen (Dock = Top): a slim row with the
    ''' "Live - updated" note at the right, then the three tiles. sidePad is the
    ''' screen's side margin (the tiles' card shadows sit inside it).
    ''' </summary>
    Public Function StripHost(sidePad As Integer, tiles As Card(), back As Color) As Panel
        Dim host As New Panel With {
            .Dock = DockStyle.Top, .Height = 20 + TileH + Card.Inset * 2 + Theme.S2, .BackColor = back,
            .Padding = New Padding(sidePad - Card.Inset, 0, sidePad - Card.Inset, Theme.S2)}
        Dim noteRow As New Panel With {.Dock = DockStyle.Top, .Height = 20, .BackColor = back}
        Dim note = LiveNote(DateTime.Now)
        noteRow.Controls.Add(note)
        AddHandler noteRow.Resize, Sub() note.Location = New Point(noteRow.Width - note.Width - Card.Inset, 0)
        host.Controls.Add(WaitRow(tiles))
        host.Controls.Add(noteRow)
        Return host
    End Function

    ''' <summary>Height StripHost takes, for screens that size their list from it.</summary>
    Public ReadOnly Property StripH As Integer
        Get
            Return 20 + TileH + Card.Inset * 2 + Theme.S2
        End Get
    End Property

    ''' <summary>
    ''' A signature query's result as text. MariaDB returns CONCAT/CONCAT_WS of
    ''' numbers as binary, which Convert.ToString turns into "System.Byte[]" -
    ''' the same every time, so a live page never saw a change.
    ''' </summary>
    Public Function SigText(value As Object) As String
        If value Is Nothing OrElse IsDBNull(value) Then Return ""
        Dim b = TryCast(value, Byte())
        If b IsNot Nothing Then Return System.Text.Encoding.UTF8.GetString(b)
        Return Convert.ToString(value, Globalization.CultureInfo.InvariantCulture)
    End Function

    ''' <summary>
    ''' True when a live timer should skip this tick: the page is gone (the
    ''' caller then stops), or its window is not the active, visible one.
    ''' </summary>
    Public Function PageGone(container As Control, root As Control) As Boolean
        Return root.IsDisposed OrElse container.IsDisposed OrElse Not container.Contains(root)
    End Function

    ''' <summary>
    ''' True when a redraw now would get in the way: the window is hidden or
    ''' minimized, or a dialog is open over it (a modal dialog disables its
    ''' owner window). A page left on screen behind another program still
    ''' stays current.
    ''' </summary>
    Public Function WindowIdle(container As Control) As Boolean
        Dim f As Form = container.FindForm()
        If f Is Nothing OrElse Not f.Visible OrElse f.WindowState = FormWindowState.Minimized Then Return True
        Return Not f.IsHandleCreated OrElse Not IsWindowEnabled(f.Handle)
    End Function

    <System.Runtime.InteropServices.DllImport("user32.dll")>
    Private Function IsWindowEnabled(hWnd As IntPtr) As <System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)> Boolean
    End Function

End Module
