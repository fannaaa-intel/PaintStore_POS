Imports System.Drawing
Imports System.Runtime.CompilerServices
Imports System.Runtime.InteropServices
Imports System.Windows.Forms

' =============================================================================
'  Motion  —  the one tween engine every animated control uses.
'
'  Rules (docs/DESIGN_SYSTEM.md §4.4):
'    * short: 120-250 ms, easing out. Nothing loops except the live signals
'      (spinner, shimmer, pulse dot), which are tiny and off with motion.
'    * one shared WinForms Timer (UI thread, ~60 fps) drives every tween, so
'      a frame is one pass over a short list, never a timer per control.
'    * never on data-entry fields and never in the way of the cashier: a
'      tween only changes what is painted, never what the user can do.
'    * off when PAINTPOS_MOTION=off, or when Windows "Animation effects" /
'      "Show animations in Windows" is turned off. Then every tween jumps
'      straight to its end value in the same call.
'
'  HOW TO USE IT
'      Motion.FadeBack(btn, Theme.Brand700)            ' hover colour fade
'      Motion.Run(Motion.Base, Sub(t) x = t, owner:=me) ' 0 -> 1 eased
'      Motion.Ticker(me)                                ' repaint ~20 fps while alive
' =============================================================================
Public NotInheritable Class Motion

    Private Sub New()
    End Sub

    ' ── Durations (ms) ───────────────────────────────────────────────────────
    Public Const Fast As Integer = 120      ' hover / press colour
    Public Const Base As Integer = 150      ' toast, lift, indicator, fade-in
    Public Const Slow As Integer = 250      ' sidebar collapse, chart grow-in
    Public Const CountUpMs As Integer = 400 ' KPI figures (see UI_CHANGELOG: the one longer tween)

    ' ── On / off ─────────────────────────────────────────────────────────────
    <DllImport("user32.dll", SetLastError:=True)>
    Private Shared Function SystemParametersInfo(uiAction As Integer, uiParam As Integer,
                                                 ByRef pvParam As Boolean, fWinIni As Integer) As Boolean
    End Function
    Private Const SPI_GETCLIENTAREAANIMATION As Integer = &H1042

    Private Shared _enabled As Boolean = DetectEnabled()
    Private Shared _watching As Boolean

    ''' <summary>False when PAINTPOS_MOTION=off or Windows animations are off.</summary>
    Public Shared ReadOnly Property Enabled As Boolean
        Get
            If Not _watching Then
                _watching = True
                Try
                    AddHandler Microsoft.Win32.SystemEvents.UserPreferenceChanged,
                        Sub(s, e) _enabled = DetectEnabled()
                Catch
                End Try
            End If
            Return _enabled
        End Get
    End Property

    Private Shared Function DetectEnabled() As Boolean
        Dim env As String = Environment.GetEnvironmentVariable("PAINTPOS_MOTION")
        If env IsNot Nothing Then
            Select Case env.Trim().ToLowerInvariant()
                Case "off", "0", "false", "no" : Return False
                Case "on", "1", "true", "yes" : Return True
            End Select
        End If
        Try
            Dim animOn As Boolean = True
            If SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, animOn, 0) AndAlso Not animOn Then Return False
        Catch
        End Try
        Try
            If Not SystemInformation.UIEffectsEnabled Then Return False
        Catch
        End Try
        Return True
    End Function

    ' ── Easing ───────────────────────────────────────────────────────────────
    Public Shared Function Linear(t As Double) As Double
        Return t
    End Function

    Public Shared Function EaseOut(t As Double) As Double      ' cubic ease-out
        Dim u As Double = 1.0 - t
        Return 1.0 - u * u * u
    End Function

    Public Shared Function EaseInOut(t As Double) As Double
        If t < 0.5 Then Return 4 * t * t * t
        Dim u As Double = -2 * t + 2
        Return 1 - u * u * u / 2
    End Function

    ' A small overshoot: the success check "pops" in.
    Public Shared Function EaseOutBack(t As Double) As Double
        Const c1 As Double = 1.70158
        Const c3 As Double = c1 + 1
        Dim u As Double = t - 1
        Return 1 + c3 * u * u * u + c1 * u * u
    End Function

    Public Shared Function Lerp(a As Double, b As Double, t As Double) As Double
        Return a + (b - a) * t
    End Function

    Public Shared Function LerpInt(a As Integer, b As Integer, t As Double) As Integer
        Return CInt(Math.Round(a + (b - a) * t))
    End Function

    ' ── The tween ────────────────────────────────────────────────────────────
    Public NotInheritable Class Tween
        Friend Owner As Control
        Friend Key As String
        Friend Duration As Integer
        Friend Started As Long
        Friend Ease As Func(Of Double, Double)
        Friend OnStep As Action(Of Double)
        Friend OnDone As Action
        Private _finished As Boolean

        Public ReadOnly Property IsFinished As Boolean
            Get
                Return _finished
            End Get
        End Property

        ' Jump to the end (or just stop) and leave the list.
        Public Sub Cancel(Optional jumpToEnd As Boolean = False)
            If _finished Then Return
            _finished = True
            If jumpToEnd Then
                SafeStep(1.0)
                SafeDone()
            End If
        End Sub

        Friend Function Advance(now As Long) As Boolean
            If _finished Then Return False
            If Owner IsNot Nothing AndAlso (Owner.IsDisposed OrElse Owner.Disposing) Then
                _finished = True
                Return False
            End If
            Dim raw As Double = If(Duration <= 0, 1.0, (now - Started) / CDbl(Duration))
            If raw >= 1.0 Then
                _finished = True
                SafeStep(1.0)
                SafeDone()
                Return False
            End If
            SafeStep(Ease(Math.Max(0.0, raw)))
            Return True
        End Function

        Friend Sub SafeStep(t As Double)
            Try
                If OnStep IsNot Nothing Then OnStep(t)
            Catch ex As Exception
                ' A failing frame must never take the app down: stop this tween.
                _finished = True
                Debug.WriteLine("Motion step failed: " & ex.Message)
            End Try
        End Sub

        Friend Sub SafeDone()
            Try
                If OnDone IsNot Nothing Then OnDone()
            Catch ex As Exception
                Debug.WriteLine("Motion done failed: " & ex.Message)
            End Try
        End Sub
    End Class

    Private Shared ReadOnly _clock As Stopwatch = Stopwatch.StartNew()
    Private Shared ReadOnly _tweens As New List(Of Tween)
    Private Shared _timer As Timer

    Public Shared ReadOnly Property Now As Long
        Get
            Return _clock.ElapsedMilliseconds
        End Get
    End Property

    ''' <summary>
    ''' Runs onStep(t) with t eased from 0 to 1 over durationMs, then onDone.
    ''' With owner + key, a new tween replaces the running one for the same
    ''' pair (hovering in and out quickly never stacks two fades). The tween
    ''' stops by itself when the owner is disposed. With motion off, onStep(1)
    ''' and onDone run immediately.
    ''' </summary>
    Public Shared Function Run(durationMs As Integer, onStep As Action(Of Double),
                               Optional onDone As Action = Nothing,
                               Optional ease As Func(Of Double, Double) = Nothing,
                               Optional owner As Control = Nothing,
                               Optional key As String = Nothing) As Tween
        Dim tw As New Tween With {
            .Owner = owner, .Key = key, .Duration = durationMs, .Started = Now,
            .Ease = If(ease, AddressOf EaseOut), .OnStep = onStep, .OnDone = onDone
        }
        If owner IsNot Nothing AndAlso key IsNot Nothing Then Cancel(owner, key)

        If Not Enabled OrElse durationMs <= 0 Then
            tw.Cancel(jumpToEnd:=True)
            Return tw
        End If

        tw.SafeStep(0.0)
        _tweens.Add(tw)
        EnsureTimer()
        Return tw
    End Function

    ''' <summary>Stops the tween running for owner + key, if any.</summary>
    Public Shared Sub Cancel(owner As Control, key As String, Optional jumpToEnd As Boolean = False)
        For i As Integer = _tweens.Count - 1 To 0 Step -1
            Dim tw = _tweens(i)
            If tw.Owner Is owner AndAlso String.Equals(tw.Key, key) Then
                _tweens.RemoveAt(i)
                tw.Cancel(jumpToEnd)
            End If
        Next
    End Sub

    Public Shared Function IsRunning(owner As Control, key As String) As Boolean
        For Each tw In _tweens
            If tw.Owner Is owner AndAlso String.Equals(tw.Key, key) AndAlso Not tw.IsFinished Then Return True
        Next
        Return False
    End Function

    Private Shared Sub EnsureTimer()
        If _timer Is Nothing Then
            _timer = New Timer With {.Interval = 15}
            AddHandler _timer.Tick, AddressOf OnFrame
        End If
        If Not _timer.Enabled Then _timer.Start()
    End Sub

    Private Shared Sub OnFrame(sender As Object, e As EventArgs)
        Dim t As Long = Now
        ' Snapshot: a step may start or cancel other tweens.
        Dim live = _tweens.ToArray()
        For Each tw In live
            If Not tw.Advance(t) Then _tweens.Remove(tw)
        Next
        TickTickers(t)
        If _tweens.Count = 0 AndAlso _tickers.Count = 0 Then _timer.Stop()
    End Sub

    ' ── Colour fades for existing controls ───────────────────────────────────
    ' Many screens set BackColor in MouseEnter/MouseLeave. FadeBack does the
    ' same, but over Motion.Fast. If anything else sets BackColor directly
    ' while a fade runs (e.g. a nav button becoming "active"), the fade stops
    ' so the direct value wins.
    Private Shared _applying As Integer
    Private Shared ReadOnly _watched As New ConditionalWeakTable(Of Control, Object)

    Public Shared Sub FadeBack(c As Control, target As Color, Optional durationMs As Integer = Fast)
        If c Is Nothing OrElse c.IsDisposed Then Return
        If Not Enabled OrElse Not c.IsHandleCreated OrElse Not c.Visible Then
            Cancel(c, "back")
            c.BackColor = target
            Return
        End If
        If c.BackColor.ToArgb() = target.ToArgb() AndAlso Not IsRunning(c, "back") Then Return
        WatchDirectSets(c)
        Dim from As Color = c.BackColor
        ' Transparent / alpha colours cannot be blended per frame on a Control.
        If from.A < 255 OrElse target.A < 255 Then
            Cancel(c, "back")
            c.BackColor = target
            Return
        End If
        Run(durationMs,
            Sub(t)
                _applying += 1
                Try
                    c.BackColor = Theme.Mix(from, target, t)
                Finally
                    _applying -= 1
                End Try
            End Sub,
            owner:=c, key:="back")
    End Sub

    Public Shared Sub FadeFore(c As Control, target As Color, Optional durationMs As Integer = Fast)
        If c Is Nothing OrElse c.IsDisposed Then Return
        If Not Enabled OrElse Not c.IsHandleCreated OrElse Not c.Visible Then
            Cancel(c, "fore")
            c.ForeColor = target
            Return
        End If
        Dim from As Color = c.ForeColor
        If from.A < 255 OrElse target.A < 255 Then
            c.ForeColor = target
            Return
        End If
        Run(durationMs, Sub(t) c.ForeColor = Theme.Mix(from, target, t), owner:=c, key:="fore")
    End Sub

    Private Shared Sub WatchDirectSets(c As Control)
        Dim dummy As Object = Nothing
        If _watched.TryGetValue(c, dummy) Then Return
        _watched.Add(c, Nothing)
        AddHandler c.BackColorChanged,
            Sub(s, e)
                If _applying = 0 Then Cancel(c, "back")
            End Sub
    End Sub

    ' ── Tickers: live signals that repaint while visible ─────────────────────
    ' A spinner, shimmer or pulse dot asks to be repainted every ~50 ms. It
    ' paints from Motion.Phase, so all pulses stay in step and no control
    ' owns a timer. Removed automatically when the control is disposed.
    Private Class TickerEntry
        Public Ctrl As Control
        Public Interval As Integer
        Public LastTick As Long
    End Class

    Private Shared ReadOnly _tickers As New List(Of TickerEntry)

    Public Shared Sub Ticker(c As Control, Optional intervalMs As Integer = 50)
        If c Is Nothing OrElse Not Enabled Then Return
        For Each te In _tickers
            If te.Ctrl Is c Then
                te.Interval = intervalMs
                Return
            End If
        Next
        _tickers.Add(New TickerEntry With {.Ctrl = c, .Interval = intervalMs})
        EnsureTimer()
    End Sub

    Public Shared Sub StopTicker(c As Control)
        _tickers.RemoveAll(Function(te) te.Ctrl Is c)
    End Sub

    Private Shared Sub TickTickers(t As Long)
        For i As Integer = _tickers.Count - 1 To 0 Step -1
            Dim te = _tickers(i)
            If te.Ctrl.IsDisposed Then
                _tickers.RemoveAt(i)
                Continue For
            End If
            If t - te.LastTick < te.Interval Then Continue For
            te.LastTick = t
            ' Not on screen: skip the paint but keep the entry.
            If te.Ctrl.Visible AndAlso te.Ctrl.IsHandleCreated Then te.Ctrl.Invalidate()
        Next
    End Sub

    ''' <summary>0..1 position in a repeating cycle of periodMs (shared clock).</summary>
    Public Shared Function Phase(periodMs As Integer) As Double
        If Not Enabled OrElse periodMs <= 0 Then Return 0
        Return (Now Mod periodMs) / CDbl(periodMs)
    End Function

    ''' <summary>0..1..0 smooth pulse over periodMs; 1 when motion is off.</summary>
    Public Shared Function Pulse(periodMs As Integer) As Double
        If Not Enabled Then Return 1.0
        Return 0.5 - 0.5 * Math.Cos(Phase(periodMs) * 2 * Math.PI)
    End Function

    ' ── Reveal: fade freshly loaded content in from its background ──────────
    ' WinForms child controls have no opacity, so the new content is captured
    ' once into a bitmap and a cover control fades from the background colour
    ' to that picture, then removes itself. Only for read-only lists and
    ' dashboards, never over a form the user is typing in.
    Public Shared Sub Reveal(host As Control, Optional durationMs As Integer = Base)
        If host Is Nothing OrElse host.IsDisposed OrElse Not Enabled Then Return
        If Not host.IsHandleCreated OrElse Not host.Visible Then Return
        If host.Width <= 0 OrElse host.Height <= 0 OrElse host.Width * host.Height > 4000000 Then Return
        Dim shot As Bitmap = Nothing
        Try
            host.PerformLayout()
            shot = New Bitmap(host.Width, host.Height)
            host.DrawToBitmap(shot, New Rectangle(0, 0, host.Width, host.Height))
        Catch
            If shot IsNot Nothing Then shot.Dispose()
            Return
        End Try
        Dim cover As New RevealCover(shot, BackOf(host)) With {.Bounds = New Rectangle(0, 0, host.Width, host.Height)}
        host.Controls.Add(cover)
        cover.BringToFront()
        Run(durationMs,
            Sub(t)
                cover.Progress = t
                cover.Invalidate()
                cover.Update()
            End Sub,
            Sub()
                If Not cover.IsDisposed Then
                    host.Controls.Remove(cover)
                    cover.Dispose()
                End If
            End Sub,
            owner:=cover, key:="reveal")
    End Sub

    ' The first solid background up the parent chain.
    Public Shared Function BackOf(c As Control) As Color
        Dim p As Control = c
        While p IsNot Nothing
            If p.BackColor.A = 255 Then Return p.BackColor
            p = p.Parent
        End While
        Return Theme.N0
    End Function

    Private NotInheritable Class RevealCover
        Inherits Control
        Private ReadOnly _shot As Bitmap
        Private ReadOnly _bg As Color
        Public Progress As Double

        Public Sub New(shot As Bitmap, bg As Color)
            _shot = shot
            _bg = bg
            SetStyle(ControlStyles.AllPaintingInWmPaint Or ControlStyles.OptimizedDoubleBuffer Or
                     ControlStyles.UserPaint Or ControlStyles.Opaque, True)
            TabStop = False
        End Sub

        Protected Overrides Sub OnPaint(e As PaintEventArgs)
            e.Graphics.DrawImageUnscaled(_shot, 0, 0)
            Dim a As Integer = CInt(255 * (1.0 - Progress))
            If a > 0 Then
                Using br As New SolidBrush(Color.FromArgb(a, _bg))
                    e.Graphics.FillRectangle(br, ClientRectangle)
                End Using
            End If
        End Sub

        ' Clicks fall through to the real content (it is only on screen ~150 ms).
        Protected Overrides Sub WndProc(ByRef m As Message)
            Const WM_NCHITTEST As Integer = &H84
            Const HTTRANSPARENT As Integer = -1
            If m.Msg = WM_NCHITTEST Then
                m.Result = New IntPtr(HTTRANSPARENT)
                Return
            End If
            MyBase.WndProc(m)
        End Sub

        Protected Overrides Sub Dispose(disposing As Boolean)
            If disposing Then _shot.Dispose()
            MyBase.Dispose(disposing)
        End Sub
    End Class

End Class
