Imports System.Drawing

' =============================================================================
'  Theme  —  the single source of truth for colour, type, spacing, radii and
'  elevation. See docs/DESIGN_SYSTEM.md for the reasoning behind every value.
'
'  RULE: no Color.FromArgb and no New Font(...) outside this file and the UI/
'  controls. Every screen asks Theme for a named token instead, so the whole
'  app changes together when a value here changes.
'
'  HOW TO USE IT
'      btn.BackColor = Theme.Primary              ' the action green
'      lbl.ForeColor = Theme.N600                 ' secondary text
'      badge colours = Theme.WarningText / Theme.WarningBg
'      lbl.Font      = Theme.FontBody             ' or Theme.Semibold(11)
'      pad           = Theme.S4                   ' 16 px
'      shadow brush  = Theme.Alpha(Theme.Shadow, 20)
'
'  The older names (MintPrimary-era: Primary, Dark, SubText, Border...) are
'  kept as aliases onto the new scale so existing code reads the same way.
'
'  Contrast ratios quoted below are WCAG 2.x, computed, not estimated.
'
'  Fonts are cached: a Font holds a GDI handle, and the app used to build
'  over 1,400 of them per run. Never Dispose a font returned from here.
' =============================================================================
Public NotInheritable Class Theme

    Private Sub New()
    End Sub

    ' Must be the first field: fonts further down are built while the module
    ' initialises, in declaration order.
    Private Shared ReadOnly _fonts As New Dictionary(Of String, Font)(StringComparer.OrdinalIgnoreCase)

    Private Shared Function Hex(rgb As Integer) As Color
        Return Color.FromArgb(255, (rgb >> 16) And &HFF, (rgb >> 8) And &HFF, rgb And &HFF)
    End Function

    ' ═════════════════════════════════════════════════════════════════════════
    '  COLOUR
    ' ═════════════════════════════════════════════════════════════════════════

    ' ── Brand (built on the store's existing green #00A88E) ─────────────────
    Public Shared ReadOnly Brand50 As Color = Hex(&HE8F6F2)     ' selected row, active wash
    Public Shared ReadOnly Brand100 As Color = Hex(&HCDEDE5)    ' hover wash on brand surfaces
    Public Shared ReadOnly Brand200 As Color = Hex(&HA3DFD1)    ' soft brand border
    Public Shared ReadOnly Brand300 As Color = Hex(&H5FD3BC)    ' active nav on the dark sidebar (7.78:1)
    Public Shared ReadOnly Brand500 As Color = Hex(&HA88E)      ' THE brand green: logo, icons, charts (3.0:1 — not for text)
    Public Shared ReadOnly Brand600 As Color = Hex(&H866F)      ' primary button fill; white text 4.53:1
    Public Shared ReadOnly Brand700 As Color = Hex(&H6B59)      ' primary hover; brand text 6.47:1
    Public Shared ReadOnly Brand800 As Color = Hex(&HA4F42)     ' primary pressed; headings on tints
    Public Shared ReadOnly Brand900 As Color = Hex(&H6362D)     ' deepest brand ink

    ' ── Sidebar (dark forest) ───────────────────────────────────────────────
    Public Shared ReadOnly Sidebar As Color = Hex(&H12302A)
    Public Shared ReadOnly SidebarHover As Color = Hex(&H1B3F37)
    Public Shared ReadOnly SidebarActive As Color = Hex(&H21493F)
    Public Shared ReadOnly SidebarLine As Color = Hex(&H254A41)
    Public Shared ReadOnly SidebarText As Color = Hex(&HC9D6D2)    ' 9.47:1
    Public Shared ReadOnly SidebarMuted As Color = Hex(&H8FA39D)   ' section labels, 5.33:1

    ' ── Neutrals (faintly green, to sit with the brand) ─────────────────────
    Public Shared ReadOnly N0 As Color = Color.White
    Public Shared ReadOnly N25 As Color = Hex(&HFAFBFB)
    Public Shared ReadOnly N50 As Color = Hex(&HF5F7F6)         ' page background
    Public Shared ReadOnly N75 As Color = Hex(&HF0F5F3)         ' row hover
    Public Shared ReadOnly N100 As Color = Hex(&HEEF2F0)        ' table header band, secondary fill
    Public Shared ReadOnly N150 As Color = Hex(&HE6EBE9)        ' row divider, skeleton base
    Public Shared ReadOnly N200 As Color = Hex(&HDCE3E0)        ' card border, divider
    Public Shared ReadOnly N300 As Color = Hex(&HC3CDC9)        ' disabled border
    Public Shared ReadOnly N350 As Color = Hex(&HA7B4AF)        ' strong divider, secondary button border
    Public Shared ReadOnly N400 As Color = Hex(&H83918C)        ' input border (3.28:1 non-text)
    Public Shared ReadOnly N500 As Color = Hex(&H637069)        ' placeholder, captions (5.18:1)
    Public Shared ReadOnly N600 As Color = Hex(&H56645F)        ' secondary text (6.21:1)
    Public Shared ReadOnly N700 As Color = Hex(&H3D4A46)        ' body text (9.27:1)
    Public Shared ReadOnly N800 As Color = Hex(&H2A3532)        ' strong body text
    Public Shared ReadOnly N900 As Color = Hex(&H1A2421)        ' headings, figures (14.8:1)

    ' ── Semantic: solid (icons, bars) / text (AA on white AND tint) / tint ──
    Public Shared ReadOnly Success As Color = Hex(&H12895A)
    Public Shared ReadOnly SuccessText As Color = Hex(&HB7A4B)
    Public Shared ReadOnly SuccessBg As Color = Hex(&HE7F6EE)
    Public Shared ReadOnly SuccessBorder As Color = Hex(&HB5E2CB)

    Public Shared ReadOnly Warning As Color = Hex(&HE08A00)
    Public Shared ReadOnly WarningText As Color = Hex(&H9A5200)
    Public Shared ReadOnly WarningBg As Color = Hex(&HFFF4E5)
    Public Shared ReadOnly WarningBorder As Color = Hex(&HF5D29A)

    ' Caution sits between Normal and Warning: the "Low" stock tier, which must
    ' stay visibly different from "Critical" (Warning) and "Out" (Danger).
    Public Shared ReadOnly Caution As Color = Hex(&HD4A000)
    Public Shared ReadOnly CautionText As Color = Hex(&H7A5C00)
    Public Shared ReadOnly CautionBg As Color = Hex(&HFFF8DB)

    Public Shared ReadOnly Danger As Color = Hex(&HC8372D)
    Public Shared ReadOnly DangerText As Color = Hex(&HA82A22)
    Public Shared ReadOnly DangerBg As Color = Hex(&HFDECEA)
    Public Shared ReadOnly DangerBorder As Color = Hex(&HF2C4BF)
    Public Shared ReadOnly DangerHover As Color = Hex(&HA82A22)
    Public Shared ReadOnly DangerPressed As Color = Hex(&H8C221B)

    Public Shared ReadOnly Info As Color = Hex(&H2563B8)
    Public Shared ReadOnly InfoText As Color = Hex(&H1E4F94)
    Public Shared ReadOnly InfoBg As Color = Hex(&HEAF1FB)
    Public Shared ReadOnly InfoBorder As Color = Hex(&HBCD3F1)

    ' ── Categorical accents (chart series, payment-method and type tints) ───
    Public Shared ReadOnly Violet As Color = Hex(&H8E5CC4)
    Public Shared ReadOnly VioletText As Color = Hex(&H5B3A8C)
    Public Shared ReadOnly VioletBg As Color = Hex(&HF2ECFA)
    Public Shared ReadOnly Rose As Color = Hex(&HD2557A)
    Public Shared ReadOnly RoseText As Color = Hex(&H963C5A)
    Public Shared ReadOnly RoseBg As Color = Hex(&HFBECF1)
    Public Shared ReadOnly Olive As Color = Hex(&H5A7D2B)
    Public Shared ReadOnly OliveText As Color = Hex(&H40501A)
    Public Shared ReadOnly OliveBg As Color = Hex(&HEEF4E4)
    Public Shared ReadOnly Cyan As Color = Hex(&H1E8C96)
    Public Shared ReadOnly CyanText As Color = Hex(&H14646E)
    Public Shared ReadOnly CyanBg As Color = Hex(&HE6F4F5)
    Public Shared ReadOnly Amber As Color = Hex(&HE08A00)

    ' Chart series in order (docs/DESIGN_SYSTEM.md §2.5).
    Public Shared ReadOnly ChartSeries As Color() = {
        Brand500, Info, Amber, Violet, Rose, Olive}
    Public Shared ReadOnly ChartGrid As Color = Hex(&HE6EBE9)
    Public Shared ReadOnly ChartAxis As Color = Hex(&HDCE3E0)

    ' ── Elevation and overlays ──────────────────────────────────────────────
    Public Shared ReadOnly Shadow As Color = Hex(&H16302A)      ' green-black, never pure black
    Public Shared ReadOnly Black As Color = Color.Black
    Public Shared ReadOnly White As Color = Color.White
    Public Shared ReadOnly Clear As Color = Color.Transparent
    Public Shared ReadOnly Scrim As Color = Color.FromArgb(115, N900)
    Public Shared ReadOnly HoverOverlay As Color = Color.FromArgb(10, N900)
    Public Shared ReadOnly PressedOverlay As Color = Color.FromArgb(20, N900)
    Public Shared ReadOnly FocusRing As Color = Brand600
    Public Shared ReadOnly FocusGlow As Color = Color.FromArgb(51, Brand500)

    ' ── Window buttons (BorderlessWindow / ShellTopBar) ──────────────────────
    ' The Windows close-button red, so ✕ behaves like every other window.
    Public Shared ReadOnly WindowCloseHover As Color = Hex(&HE81123)
    Public Shared ReadOnly WindowClosePressed As Color = Hex(&HB20F1F)

    ' ── Interaction states ──────────────────────────────────────────────────
    Public Shared ReadOnly DisabledText As Color = N400
    Public Shared ReadOnly DisabledFill As Color = N100
    Public Shared ReadOnly DisabledBorder As Color = N200
    Public Shared ReadOnly SelectedFill As Color = Brand50
    Public Shared ReadOnly SelectedBar As Color = Brand600

    ' ── Printed pages (ReportPrinter) ───────────────────────────────────────
    ' Printouts must stay exactly as they were, so these keep their original
    ' greys instead of following the screen palette.
    Public Shared ReadOnly PrintInk As Color = Hex(&H141414)
    Public Shared ReadOnly PrintInkBody As Color = Hex(&H282828)
    Public Shared ReadOnly PrintInkMuted As Color = Hex(&H5F5F5F)
    Public Shared ReadOnly PrintInkFaint As Color = Hex(&H969696)
    Public Shared ReadOnly PrintRuleMedium As Color = Hex(&H3C3C3C)
    Public Shared ReadOnly PrintRuleLight As Color = Hex(&HC3C3C3)

    ' ── Legacy names (aliases onto the scale above) ─────────────────────────
    Public Shared ReadOnly Primary As Color = Brand600          ' was #00A88E (failed AA with white text)
    Public Shared ReadOnly BrandAccent As Color = Brand500
    Public Shared ReadOnly Dark As Color = Brand800
    Public Shared ReadOnly Deep As Color = Brand700
    Public Shared ReadOnly Forest As Color = Brand700
    Public Shared ReadOnly TextDark As Color = N800
    Public Shared ReadOnly SubText As Color = N600
    Public Shared ReadOnly FaintText As Color = N500            ' was 2.57:1, now 5.18:1
    Public Shared ReadOnly DeepInk As Color = N900
    Public Shared ReadOnly CardBg As Color = N0
    Public Shared ReadOnly PageBg As Color = N50
    Public Shared ReadOnly FieldBg As Color = N50
    Public Shared ReadOnly TileBg As Color = Brand50
    Public Shared ReadOnly Wash As Color = Brand100
    Public Shared ReadOnly RowHover As Color = N75
    Public Shared ReadOnly Border As Color = N200
    Public Shared ReadOnly RowDivider As Color = N150
    Public Shared ReadOnly BorderSoft As Color = N200
    Public Shared ReadOnly BorderMuted As Color = N300
    Public Shared ReadOnly Accent As Color = Info

    ' ── Colour helpers ──────────────────────────────────────────────────────
    ' The same colour at a given opacity (0-255).
    Public Shared Function Alpha(c As Color, a As Integer) As Color
        Return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c.R, c.G, c.B)
    End Function

    ' Each channel lowered by `amount` — used for the generic hover/pressed
    ' step on a colour that has no named hover token.
    Public Shared Function Darken(c As Color, amount As Integer) As Color
        Return Color.FromArgb(c.A, Math.Max(0, c.R - amount),
                              Math.Max(0, c.G - amount), Math.Max(0, c.B - amount))
    End Function

    Public Shared Function Lighten(c As Color, amount As Integer) As Color
        Return Color.FromArgb(c.A, Math.Min(255, c.R + amount),
                              Math.Min(255, c.G + amount), Math.Min(255, c.B + amount))
    End Function

    ' Linear blend: t = 0 gives a, t = 1 gives b.
    Public Shared Function Mix(a As Color, b As Color, t As Double) As Color
        t = Math.Max(0.0, Math.Min(1.0, t))
        Return Color.FromArgb(CInt(a.A + (CInt(b.A) - a.A) * t), CInt(a.R + (CInt(b.R) - a.R) * t),
                              CInt(a.G + (CInt(b.G) - a.G) * t), CInt(a.B + (CInt(b.B) - a.B) * t))
    End Function

    ' A colour from a stored "#RRGGBB" (paint swatches, formula colours). Data,
    ' not design: falls back to the given colour when the text is not a colour.
    Public Shared Function FromHex(text As String, fallback As Color) As Color
        Try
            Dim t As String = If(text, "").Trim().TrimStart("#"c)
            If t.Length <> 6 Then Return fallback
            Return Hex(Convert.ToInt32(t, 16))
        Catch
            Return fallback
        End Try
    End Function

    ' A colour from raw channels that come from data or a computation (a paint
    ' swatch, a blend). Not for design colours: those are named tokens above.
    Public Shared Function FromRgb(r As Integer, g As Integer, b As Integer) As Color
        Return Color.FromArgb(255, Clamp(r), Clamp(g), Clamp(b))
    End Function

    Private Shared Function Clamp(v As Integer) As Integer
        Return Math.Max(0, Math.Min(255, v))
    End Function

    ' Hover / pressed step for any fill: named tokens where they exist.
    Public Shared Function HoverOf(c As Color) As Color
        If c.ToArgb() = Brand600.ToArgb() Then Return Brand700
        If c.ToArgb() = Danger.ToArgb() Then Return DangerHover
        Return Darken(c, 10)
    End Function

    Public Shared Function PressedOf(c As Color) As Color
        If c.ToArgb() = Brand600.ToArgb() Then Return Brand800
        If c.ToArgb() = Danger.ToArgb() Then Return DangerPressed
        Return Darken(c, 20)
    End Function

    ' ═════════════════════════════════════════════════════════════════════════
    '  DENSITY
    ' ═════════════════════════════════════════════════════════════════════════
    ' The store's laptops are 1366x768 (or 1080p at 125%, which this
    ' DPI-unaware app also sees as ~864px tall). On a short screen everything
    ' uses the Compact sizes; on a tall one the comfortable sizes.
    '
    ' Set PAINTPOS_DENSITY=compact or =comfortable to force either layout.
    Public Shared ReadOnly Compact As Boolean = DetectCompact()

    Private Shared Function DetectCompact() As Boolean
        Dim forced As String = Environment.GetEnvironmentVariable("PAINTPOS_DENSITY")
        If String.Equals(forced, "compact", StringComparison.OrdinalIgnoreCase) Then Return True
        If String.Equals(forced, "comfortable", StringComparison.OrdinalIgnoreCase) Then Return False
        Try
            Return System.Windows.Forms.Screen.PrimaryScreen.WorkingArea.Height < 900
        Catch
            Return False
        End Try
    End Function

    ' Picks the comfortable or compact value for the current screen.
    Public Shared Function Dense(comfortable As Integer, compactValue As Integer) As Integer
        Return If(Compact, compactValue, comfortable)
    End Function

    ' ═════════════════════════════════════════════════════════════════════════
    '  SPACING (4/8 grid), RADII, SIZES
    ' ═════════════════════════════════════════════════════════════════════════
    Public Const S1 As Integer = 4
    Public Const S2 As Integer = 8
    Public Const S3 As Integer = 12
    Public Const S4 As Integer = 16
    Public Const S5 As Integer = 20
    Public Const S6 As Integer = 24
    Public Const S8 As Integer = 32
    Public Const S10 As Integer = 40

    Public Shared ReadOnly PagePad As Integer = Dense(S6, S4)
    Public Shared ReadOnly CardGap As Integer = Dense(S4, S3)
    Public Shared ReadOnly CardPad As Integer = Dense(S5, S4)

    Public Const RadiusXs As Integer = 4       ' progress bars, tiny chips, swatches
    Public Const RadiusSm As Integer = 6
    Public Const RadiusMd As Integer = 8
    Public Const RadiusLg As Integer = 12
    Public Const RadiusXl As Integer = 16
    Public Const RadiusPill As Integer = 999

    Public Shared ReadOnly ControlH As Integer = Dense(36, 32)      ' inputs, Md buttons
    Public Shared ReadOnly ButtonSmH As Integer = Dense(32, 28)
    Public Shared ReadOnly ButtonLgH As Integer = Dense(52, 46)     ' POS pay buttons
    ' POS-only touch targets (Transaction, Returns, Cash Drawer). Cashiers tap
    ' these all day, so they are taller than anything else in the app; the
    ' rest of the screens keep ControlH / ButtonLgH.
    Public Shared ReadOnly PosPayH As Integer = Dense(68, 62)       ' Cash / E-Wallet / Cheque
    Public Shared ReadOnly PosActionH As Integer = Dense(52, 48)    ' Void / Discount / Hold / ...
    Public Shared ReadOnly IconButton As Integer = 32
    Public Shared ReadOnly RowH As Integer = Dense(44, 36)          ' standard table row
    Public Shared ReadOnly RowHTall As Integer = Dense(56, 46)      ' row with thumbnail / two lines
    Public Shared ReadOnly HeaderRowH As Integer = Dense(36, 32)    ' table header band
    Public Shared ReadOnly BadgeH As Integer = Dense(22, 20)
    Public Shared ReadOnly TopBarH As Integer = Dense(56, 48)
    Public Shared ReadOnly NavItemH As Integer = Dense(40, 36)
    Public Shared ReadOnly SidebarW As Integer = Dense(240, 220)
    Public Const SidebarRailW As Integer = 64

    ' KPI ("stat") cards: caption, big figure, one-line note underneath.
    Public Shared ReadOnly KpiH As Integer = Dense(140, 96)
    Public Shared ReadOnly KpiSaved As Integer = 140 - KpiH          ' height freed vs. the full card
    Public Shared ReadOnly KpiCaptionTop As Integer = Dense(14, 9)
    Public Shared ReadOnly KpiValueTop As Integer = Dense(36, 27)
    Public Shared ReadOnly KpiSubTop As Integer = Dense(100, 67)
    Public Shared ReadOnly KpiValueSize As Single = If(Compact, 20.0F, 26.0F)

    ' Elevation: (offset Y, spread, peak alpha) for the layered soft shadow.
    Public Shared ReadOnly Elev1 As (OffsetY As Integer, Spread As Integer, PeakAlpha As Integer) = (2, 6, 14)
    Public Shared ReadOnly Elev2 As (OffsetY As Integer, Spread As Integer, PeakAlpha As Integer) = (4, 12, 20)
    Public Shared ReadOnly Elev3 As (OffsetY As Integer, Spread As Integer, PeakAlpha As Integer) = (8, 24, 28)

    ' ═════════════════════════════════════════════════════════════════════════
    '  TYPE  —  Segoe UI
    ' ═════════════════════════════════════════════════════════════════════════
    Public Const FamilyName As String = "Segoe UI"
    Public Const FamilySemibold As String = "Segoe UI Semibold"
    Public Const FamilyMono As String = "Consolas"

    ' Type scale (docs/DESIGN_SYSTEM.md §3).
    Public Shared ReadOnly FontDisplayKpi As Font = GetFont(FamilySemibold, If(Compact, 20.0F, 24.0F), FontStyle.Bold)
    Public Shared ReadOnly FontH1 As Font = GetFont(FamilySemibold, If(Compact, 14.0F, 16.0F))
    Public Shared ReadOnly FontH2 As Font = GetFont(FamilySemibold, If(Compact, 11.0F, 12.0F))
    Public Shared ReadOnly FontH3 As Font = GetFont(FamilySemibold, 8.5F)
    Public Shared ReadOnly FontBodyStrong As Font = GetFont(FamilySemibold, 9.5F)
    Public Shared ReadOnly FontMono As Font = GetFont(FamilyMono, 9.5F)

    ' Named sizes that already appear across the codebase.
    Public Shared ReadOnly FontBody As Font = GetFont(FamilyName, 9.5F)          ' default control text
    Public Shared ReadOnly FontSmall As Font = GetFont(FamilyName, 8.5F)         ' hints, captions
    Public Shared ReadOnly FontTiny As Font = GetFont(FamilyName, 7.5F)          ' dense badges
    Public Shared ReadOnly FontMedium As Font = GetFont(FamilyName, 10.0F)
    Public Shared ReadOnly FontLarge As Font = GetFont(FamilyName, 11.0F)
    Public Shared ReadOnly FontHeading As Font = GetFont(FamilyName, 14.0F)
    Public Shared ReadOnly FontDisplay As Font = GetFont(FamilyName, 26.0F)      ' KPI figures

    Public Shared ReadOnly FontBodyBold As Font = GetFont(FamilySemibold, 9.5F)
    Public Shared ReadOnly FontMediumBold As Font = GetFont(FamilySemibold, 10.0F)
    Public Shared ReadOnly FontLargeBold As Font = GetFont(FamilySemibold, 11.0F)
    Public Shared ReadOnly FontHeadingBold As Font = GetFont(FamilySemibold, 14.0F)

    ' ── The font cache ──────────────────────────────────────────────────────
    ' Every font in the app comes from here, keyed by family + size + style,
    ' so a loop building 200 rows does not allocate 200 identical GDI handles.
    ' (declared at the top of the module: the font fields above use it while
    '  the module initialises, in declaration order)

    Public Shared Function GetFont(family As String, size As Single,
                            Optional style As FontStyle = FontStyle.Regular) As Font
        Dim key As String = family & "|" & size.ToString("0.###", Globalization.CultureInfo.InvariantCulture) & "|" & CInt(style).ToString()
        SyncLock _fonts
            Dim f As Font = Nothing
            If _fonts.TryGetValue(key, f) Then Return f
            f = New Font(family, size, style)
            _fonts(key) = f
            Return f
        End SyncLock
    End Function

    Public Shared Function GetFont(family As String, size As Single, style As FontStyle,
                            unit As GraphicsUnit) As Font
        If unit = GraphicsUnit.Point Then Return GetFont(family, size, style)
        Dim key As String = family & "|" & size.ToString("0.###", Globalization.CultureInfo.InvariantCulture) & "|" & CInt(style).ToString() & "|u" & CInt(unit).ToString()
        SyncLock _fonts
            Dim f As Font = Nothing
            If _fonts.TryGetValue(key, f) Then Return f
            f = New Font(family, size, style, unit)
            _fonts(key) = f
            Return f
        End SyncLock
    End Function

    ' The same family and size as `f` in another style (was New Font(f, style)).
    Public Shared Function WithStyle(f As Font, style As FontStyle) As Font
        Return GetFont(f.FontFamily.Name, f.Size, style, f.Unit)
    End Function

    ' The same family and style as `f` at another size.
    Public Shared Function WithSize(f As Font, size As Single) As Font
        Return GetFont(f.FontFamily.Name, size, f.Style, f.Unit)
    End Function

    Public Shared Function Regular(size As Single) As Font
        Return GetFont(FamilyName, size)
    End Function

    Public Shared Function Bold(size As Single) As Font
        Return GetFont(FamilyName, size, FontStyle.Bold)
    End Function

    Public Shared Function Semibold(size As Single) As Font
        Return GetFont(FamilySemibold, size)
    End Function

    ' Semibold + Bold (active nav item, selected tab).
    Public Shared Function SemiboldBold(size As Single) As Font
        Return GetFont(FamilySemibold, size, FontStyle.Bold)
    End Function

    Public Shared Function Mono(size As Single, Optional style As FontStyle = FontStyle.Regular) As Font
        Return GetFont(FamilyMono, size, style)
    End Function

End Class
