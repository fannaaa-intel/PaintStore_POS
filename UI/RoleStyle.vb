Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

' =============================================================================
'  RoleStyle  -  one colour per staff role, and the round initials avatar.
'
'  The Activity Log and the Admin dashboard's Recent Activity both say WHO did
'  something: name, username and role. The role always prints as a word on a
'  chip; the colour only helps the eye group rows (Cashier rows read green,
'  Inventory blue, and so on). "System" covers rows with no signed-in user.
' =============================================================================
Public NotInheritable Class RoleStyle

    Private Sub New()
    End Sub

    Public Shared Function ToneOf(roleName As String) As Tone
        Select Case If(roleName, "").Trim().ToLowerInvariant()
            Case "admin" : Return Tone.Brand
            Case "cashier" : Return Tone.Success
            Case "inventory" : Return Tone.Info
            Case "accountant" : Return Tone.Warning
            Case "procurement" : Return Tone.Caution
            Case Else : Return Tone.Neutral
        End Select
    End Function

    ''' <summary>"Juan dela Cruz" -> "JC"; "admin" -> "AD"; "" -> "?".</summary>
    Public Shared Function Initials(fullName As String, Optional username As String = "") As String
        Dim parts = If(fullName, "").Split({" "c}, StringSplitOptions.RemoveEmptyEntries)
        If parts.Length >= 2 Then
            Return (parts(0).Substring(0, 1) & parts(parts.Length - 1).Substring(0, 1)).ToUpperInvariant()
        End If
        Dim s As String = If(parts.Length = 1, parts(0), If(username, ""))
        If s.Length >= 2 Then Return s.Substring(0, 2).ToUpperInvariant()
        If s.Length = 1 Then Return s.ToUpperInvariant()
        Return "?"
    End Function

    ''' <summary>A round avatar: role tint, initials in the role's ink.</summary>
    Public Shared Sub DrawAvatar(g As Graphics, rect As Rectangle, initialsText As String, roleName As String)
        Dim c = StatusBadge.Colors(ToneOf(roleName))
        Dim old = g.SmoothingMode
        g.SmoothingMode = SmoothingMode.AntiAlias
        Using br As New SolidBrush(c.bg)
            g.FillEllipse(br, rect)
        End Using
        Using pen As New Pen(Theme.Alpha(c.solid, 90), 1.2F)
            g.DrawEllipse(pen, rect)
        End Using
        ' Initials scale with the circle (8.5pt at 28px, ~20pt at 72px).
        Dim pt As Single = Math.Max(8.5F, rect.Height * 0.28F)
        TextRenderer.DrawText(g, initialsText, Theme.Semibold(pt), rect, c.text,
                              TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter Or
                              TextFormatFlags.NoPadding)
        g.SmoothingMode = old
    End Sub

    ''' <summary>A small control that paints one avatar (transparent background).</summary>
    Public Shared Function Avatar(fullName As String, username As String, roleName As String,
                                  size As Integer) As Control
        Dim ini As String = Initials(fullName, username)
        Dim p As New BufferedPanel With {.Size = New Size(size, size), .BackColor = Theme.Clear}
        AddHandler p.Paint,
            Sub(s, e)
                DrawAvatar(e.Graphics, New Rectangle(0, 0, size - 1, size - 1), ini, roleName)
            End Sub
        Return p
    End Function

    ''' <summary>The role printed on a chip in its colour (no dot).</summary>
    Public Shared Function Chip(roleName As String) As StatusBadge
        Return New StatusBadge With {
            .Text = If(String.IsNullOrWhiteSpace(roleName), "System", roleName),
            .BadgeTone = ToneOf(roleName), .ShowDot = False}
    End Function

End Class
