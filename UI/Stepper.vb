Imports System.ComponentModel
Imports System.Drawing
Imports System.Windows.Forms

Public Enum StepState
    Pending
    Current
    Done
    Blocked
End Enum

' =============================================================================
'  Stepper  —  horizontal steps: 24 px circle + label, joined by a line.
'  done = Brand600 with a check, current = Brand600 ring, pending = N300,
'  blocked/rejected = danger. When the current step moves forward, the
'  connecting line fills toward it (Motion.Slow).
'
'  It only SHOWS state the screen already knows; it never changes the flow.
'
'      Dim s As New Stepper With {.Steps = {"Request", "Quotation", "PO", "Receive", "Put Away", "Payment"}}
'      s.SetCurrent(2)                      ' 0, 1 done; 2 current
'      s.SetState(3, StepState.Blocked)     ' e.g. a rejected receive
' =============================================================================
<DesignerCategory("Code")>
Public Class Stepper
    Inherits Control

    Private _steps As String() = {}
    Private _states As StepState() = {}
    Private _fill As Double          ' animated: how far the line is filled, in steps

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or
                 ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw, True)
        BackColor = Theme.N0
        Height = 56
        TabStop = False
    End Sub

    Public Property Steps As String()
        Get
            Return _steps
        End Get
        Set(value As String())
            _steps = If(value, New String() {})
            ReDim _states(_steps.Length - 1)
            Invalidate()
        End Set
    End Property

    Public ReadOnly Property CurrentIndex As Integer
        Get
            For i As Integer = 0 To _states.Length - 1
                If _states(i) = StepState.Current Then Return i
            Next
            Return -1
        End Get
    End Property

    ''' <summary>Steps before index are Done, index is Current, after are Pending.</summary>
    Public Sub SetCurrent(index As Integer)
        For i As Integer = 0 To _states.Length - 1
            _states(i) = If(i < index, StepState.Done, If(i = index, StepState.Current, StepState.Pending))
        Next
        AnimateFill(Math.Max(0, Math.Min(index, _steps.Length - 1)))
    End Sub

    ''' <summary>All steps done (the flow finished).</summary>
    Public Sub SetAllDone()
        For i As Integer = 0 To _states.Length - 1
            _states(i) = StepState.Done
        Next
        AnimateFill(_steps.Length - 1)
    End Sub

    Public Sub SetState(index As Integer, state As StepState)
        If index < 0 OrElse index >= _states.Length Then Return
        _states(index) = state
        Invalidate()
    End Sub

    Private Sub AnimateFill(target As Double)
        Dim from As Double = _fill
        If Not IsHandleCreated Then
            _fill = target
            Invalidate()
            Return
        End If
        Motion.Run(Motion.Slow, Sub(t)
                                    _fill = Motion.Lerp(from, target, t)
                                    Invalidate()
                                End Sub, owner:=Me, key:="fill")
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.Clear(BackColor)
        If _steps.Length = 0 Then Return
        Surface.HighQuality(g)
        Const D As Integer = 24
        Dim n As Integer = _steps.Length
        Dim slot As Double = Width / CDbl(n)
        Dim cy As Integer = 4 + D \ 2

        ' Track, then the filled part up to _fill.
        If n > 1 Then
            Dim x0 As Single = CSng(slot / 2), x1 As Single = CSng(slot * (n - 0.5))
            Using track As New Pen(Theme.N200, 2.0F)
                g.DrawLine(track, x0, cy, x1, cy)
            End Using
            Dim xf As Single = CSng(slot / 2 + slot * _fill)
            Using done As New Pen(Theme.Brand600, 2.0F)
                g.DrawLine(done, x0, cy, Math.Min(xf, x1), cy)
            End Using
        End If

        For i As Integer = 0 To n - 1
            Dim cx As Integer = CInt(slot * (i + 0.5))
            Dim circle As New Rectangle(cx - D \ 2, cy - D \ 2, D, D)
            Dim st As StepState = _states(i)
            Dim labelClr As Color = Theme.N500
            Select Case st
                Case StepState.Done
                    Using br As New SolidBrush(Theme.Brand600)
                        g.FillEllipse(br, circle)
                    End Using
                    Icons.Draw(g, Icons.Check, circle, Theme.White, 12)
                    labelClr = Theme.N700
                Case StepState.Current
                    Using br As New SolidBrush(Theme.N0), pen As New Pen(Theme.Brand600, 2.0F)
                        g.FillEllipse(br, circle)
                        g.DrawEllipse(pen, circle)
                    End Using
                    TextRenderer.DrawText(g, (i + 1).ToString(), Theme.Semibold(8.5F), circle, Theme.Brand700, Surface.TextCenter)
                    labelClr = Theme.N900
                Case StepState.Blocked
                    Using br As New SolidBrush(Theme.Danger)
                        g.FillEllipse(br, circle)
                    End Using
                    Icons.Draw(g, Icons.Close, circle, Theme.White, 10)
                    labelClr = Theme.DangerText
                Case Else
                    Using br As New SolidBrush(Theme.N0), pen As New Pen(Theme.N300, 1.5F)
                        g.FillEllipse(br, circle)
                        g.DrawEllipse(pen, circle)
                    End Using
                    TextRenderer.DrawText(g, (i + 1).ToString(), Theme.FontSmall, circle, Theme.N500, Surface.TextCenter)
            End Select
            Dim f As Font = If(st = StepState.Current, Theme.Semibold(8.5F), Theme.FontSmall)
            TextRenderer.DrawText(g, _steps(i), f,
                New Rectangle(CInt(cx - slot / 2) + 2, circle.Bottom + 4, CInt(slot) - 4, 18), labelClr, Surface.TextCenter)
        Next
    End Sub
End Class
