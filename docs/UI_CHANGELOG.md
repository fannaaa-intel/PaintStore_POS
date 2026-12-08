# PaintStore POS — UI changelog

What changed on screen, phase by phase, for the Dec 2026 UI modernization (branch `ui-modernization`).
The plan is in `docs/DESIGN_SYSTEM.md` and `docs/UI_AUDIT.md`. Business logic, SQL, permissions, the schema,
printed receipts and printed report pages are not changed by any item here.

Motion is short (120–250 ms, easing out), driven by one shared timer, and never on data-entry fields.
Turn it off with the environment variable `PAINTPOS_MOTION=off`; it is also off automatically when Windows
"Animation effects" is turned off.

---

## Phase 1 — Foundation (tokens, UI library, AppModal)

### Tokens (`Modules/Theme.vb`)
- `Theme` is now a class with shared members. As a Module it leaked short names into every file
  (`Theme.Info` was captured by a `For Each info` loop variable).
- The full token set from DESIGN_SYSTEM.md: Brand 50–900, the dark Sidebar set, Neutrals N0–N900,
  Success / Warning / Caution / Danger / Info (solid, text, tint, border), categorical accents,
  `ChartSeries`, Shadow / Scrim / HoverOverlay / FocusRing / FocusGlow, Disabled and Selected states,
  spacing S1–S10, radii `RadiusXs 4` (new: progress bars, swatches) / Sm 6 / Md 8 / Lg 12 / Xl 16 / Pill,
  control heights, two table row heights (`RowH`, `RowHTall`), Elev1–3, the type scale and a font cache.
- `Caution` keeps the stock tier "Low" visibly different from "Critical" (Warning) and "Out" (Danger).
- `Print*` inks keep the exact old greys, so printed report pages do not change.
- Legacy names (`Primary`, `SubText`, `Dark`…) stay as aliases. `Primary` is now `Brand600 #00866F`
  (white text 4.53:1, was 3.00:1 and failed AA); `#00A88E` stays the brand colour for icons and charts.

### Colour and font migration (every screen)
| Measure | Before | After |
|---|---|---|
| `Color.FromArgb` outside `Theme.vb` | 948 (973 in total) | **0** (11 in Theme, 1 in UI/Motion for the reveal fade) |
| Named colours (`Color.White`, `Transparent`, `Gray`, `Black`, `Gainsboro`) outside Theme | 1,609 uses | **0** (`Theme.White`, `Theme.Clear`…) |
| `New Font(...)` outside `Theme.vb` | 1,396 (1,411 in total) | **0** (4 in Theme's cache) |
| Literal corner radii in rounding helpers | 320 | **0** (mapped to RadiusXs/Sm/Md/Lg/Xl) |
| Fonts created per run | ~1,400 GDI handles | one per family/size/style (cached) |

- 52 `Using f As New Font` blocks became `Dim f As Font = Theme...` (a cached font is never disposed).
  In `ReportPrinter` the hoisted names were made distinct (`fGen`, `fCompany`, `fTitle`, `fPeriod`,
  `fLabel`/`fValue`); printed output is identical. Its 17 undisposed inline `New SolidBrush(...)` now go
  through one `DrawInk` helper that disposes the brush.
- Chart palettes (POS Sales "Top Products" and "Sales by Category") use `Theme.ChartSeries`; the old
  palette had the same green twice. A POS payment-method fallback colour had the same hover and rest colour.
- `PanelRenderer`, `CardTableBody`, `CardFooterPanel` corner radius 14 → `RadiusLg`; `FilterFields`
  radii → `RadiusMd` / `RadiusLg`, field border at rest → `N400` (3.28:1, was 1.4:1).
- The rounded-rectangle helper clamps its radius, so a pill radius no longer breaks the shape.
- Paddings: the UI/ controls, AppModal and the refreshed shells use the S1–S10 tokens. The ~1,900
  hand-placed paddings inside the screen builders were **not** bulk-snapped to the grid: snapping them
  changes layouts that were tuned for 1366×768, so they move to tokens as each screen is restyled.

### Shared UI library (`UI/`, all new)
| File | What it gives every screen |
|---|---|
| `Motion.vb` | One tween engine (shared ~60 fps timer, ease-out / in-out / back), `FadeBack` colour fades, tickers for live signals, `Reveal` fade-in for loaded lists, `PAINTPOS_MOTION=off` + Windows setting |
| `Icons.vb` | Segoe Fluent Icons → Segoe MDL2 Assets fallback; 59 named icons. All 76 codepoints checked present in **both** fonts with `GetGlyphIndicesW` |
| `Surface.vb` | One radius family, layered soft shadow for any elevation level (continuous, so cards can lift), focus ring, text helpers |
| `AppButton.vb` | Primary / Secondary / Ghost / Danger / DangerGhost; Sm / Md / Lg; icon; icon-only (tooltip required); key-cap hint ("F9"); loading spinner (width kept, clicks ignored); hover and press fade over 120 ms; focus ring; disabled |
| `Inputs.vb` | `AppTextBox` (label, placeholder, helper, inline error with icon, leading icon, show/hide password), `AppCheckBox`, `AppRadio`, `AppNumeric` (−/+, arrows, wheel), `AppSelect` / `AppDatePicker` (on FilterFields). No motion on these (data entry) |
| `Card.vb` | `Card` (Elev1, lifts to Elev2 on hover when clickable, selected outline) and `KpiCard` (icon chip, figure that counts up from 0, trend arrow that fades in after; `KpiCard.CountUp` for existing labels) |
| `StatusBadge.vb` | Pill with the word always printed; one central `ToneFor(status)`; breathing dot for live states ("Pending", "Open shift") |
| `EmptyState.vb` | Icon + title + hint + optional action. Every `CardTableBody` empty message now draws through it |
| `Loading.vb` | `Spinner`, `SkeletonLoader` (shimmer, then rows fade in), `BusyOverlay` (scrim + spinner over a card during a synchronous write) |
| `Toast.vb` | Bottom-right toasts: slide + fade in, success/info leave after 3.5 s (paused on hover), warning/error stay; max 3; never take focus. `SuccessCheck`: circle pops, check draws in |
| `Stepper.vb` | Done / current / pending / blocked steps; the line fills toward the current step |
| `TableStyle.vb` | Header band, row hover fade that follows the pointer across child labels, selected row bar, divider, `Pager` ("Showing 101–150 of 1,234" ‹ 1 2 3 … ›) |
| `Fmt.vb` | `₱1,234.50` (true minus sign for negatives), `Dec 8, 2026`, `Dec 8, 2026 · 2:05 PM`, greeting by time of day, initials |
| `ChartStyle.vb` | Palette, gridlines, legend dots, grow-in progress, hover index tracking, tooltip card, point highlight, empty chart |
| `ModalFrame.vb` | Scrim behind any dialog (fades in), Windows 11 rounded corners (region fallback on Windows 10), header chip recipe |

### App-wide motion that needs no screen changes
- **Hover and press fades**: 114 existing `MouseEnter` / `MouseLeave` / `MouseDown` / `MouseUp` colour
  snaps across 38 files (nav items, buttons, rows, cards) now fade over 120 ms through `Motion.FadeBack`.
  If a screen sets the colour directly (for example a nav item becoming active), the fade stops and the
  direct value wins, so no state is ever overwritten by a late animation frame.

### AppModal (`Modules/AppModal.vb`)
- Same signatures, so all 380 `Show` and 5 `Prompt` call sites are unchanged.
- New look: tone icon chip (info / warning / danger / brand) + H2 title that wraps to two lines,
  N700 body, footer band with Secondary then Primary `AppButton`s, RadiusXl card, scrim behind.
- Enter = primary, Esc = cancel (No for Yes/No), visible focus ring on the focused button.
- New `AppModal.Confirm(text, title, confirmText, danger:=True)`: danger icon and button, **Cancel focused
  by default**, no AcceptButton, so Enter confirms only after Tab moves to the danger button.
- `Prompt` uses `AppTextBox`. Default caption is the store name, "Rainbow Paint Center".

### Removed (unreachable, owner decision 2)
`Resources/Dashboard.vb` (+ Designer, resx), `Dashboard/{Analytics, Categories, DashboardCards, FastMoving,
Mix, Payment, Recent, TopSelling}PanelBuilder.vb`, `Auth/CreateAccountForm.resx`.

### Verified
- Build: 0 errors, 0 warnings. `test-checks.sh`: 35 passed, 0 failed.
- Hidden-desktop harness render of every UI/ control at 1366×768 (compact): no clipped labels after
  fixing two bugs it found (labels were measured with the ellipsis flag; `AppNumeric` laid itself out
  before its parts existed).
