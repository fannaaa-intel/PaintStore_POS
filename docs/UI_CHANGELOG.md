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

## Phase 2 — Shell chrome and sign-in screens

### One frame for all five dashboards (`UI/ShellChrome.vb`, new)
Each role shell (`POS_STAFF`, `INVENTORY_STAFF`, `PROCUREMENT_STAFF`, `ACCOUNTANT_STAFF`, `ADMIN_STAFF`)
now calls `ShellChrome.Install(...)` with its menu instead of building its own nav.

- **Sidebar** (dark brand colour, 240 px; 220 px on a 768 px screen): store logo and name, menu items grouped
  under small uppercase section labels, Settings and Log out pinned at the bottom. Icons are drawn from
  the icon font instead of the old PNG files.
- **Active item**: a pill with a green left bar that **slides** from the old item to the new one (150 ms).
  Hover fades in over 120 ms. Log out shows a soft red when hovered.
- **Collapse**: the chevron in the logo row folds the sidebar to a 64 px icon rail over 250 ms. Captions
  fade out, icons stay in place, and the screen re-lays itself out once at the end rather than on every
  frame. On the rail, hovering an icon shows its name (and its badge count) as a tooltip. The menu
  button expands it again.
- **Badges**: the red low-stock count sits on Low Stock Alerts (Inventory), Stock Level (Procurement)
  and Inventory Overview (Admin). On the rail it shrinks to a small count on the icon's corner.
- **Short screens**: if a menu is taller than the space, it scrolls with the mouse wheel and a soft fade
  at the top or bottom shows that more items are hidden. This replaces Admin's "More ▾" label.
- **Keyboard**: Ctrl+1 … Ctrl+9 open the first nine menu items. The menu never takes keyboard focus, as
  before, so a shortcut or a scanner never lands on a nav button.
- **Top bar** (56 px; 48 px on a 768 px screen): breadcrumb "Area › Screen", a live clock
  ("Tue, Dec 8 · 3:31 PM", updates every second even with motion off), a low-stock **bell** (the
  same count as the badge; when the count rises it counts up and shakes once; click opens the
  low-stock screen), the user's initials avatar with name and role, and a log-out icon. Log out still
  asks "Are you sure?" as before.
- **Unchanged**: the designer files still hold the original nav buttons (Visual Studio still opens them).
  The buttons are hidden, and the sidebar presses them through `ScreenHost.Press`, so every screen still
  loads through its existing Click handler. The dashboards' public "open screen X" helpers are unchanged.
- **Removed from the shells**: the hamburger button, the PNG icon loading, the per-shell
  rail/collapse/tooltip code, and the per-shell button styling. POS also lost its Start/End Shift
  overlays, which nothing called (the shift is opened by `EnsureShiftOpen`, which is unchanged).
  Shell files shrank by 1,700 lines (POS 1,020 → 456, Admin 853 → 256).

### Log in (`Auth/LogIn.vb`)
- Same split card (brand side in the sidebar colour, form side white), now with RadiusXl corners and the
  Elev3 shadow. It fades in once when the screen opens. The welcome line greets by time of day.
- Username and password are `AppTextBox` fields with icons. The password field has the **show/hide eye**.
  "Forgot password?" sits at the right end of the Password label row.
- **Caps Lock** warning appears under the password while it is focused.
- **Inline errors**: an empty username or password is flagged under that field, not in a pop-up.
  "Invalid credentials" (with "N attempts left" in the last two tries, as before) appears under the
  password, which is cleared and focused for a retry. Lock-out, disabled-account and database
  messages are still dialogs.
- **Log In button** shows a spinner and "Logging in..." while the check runs, and ignores clicks.
- Sign-in logic, throttle, lock-out and the forced password change are unchanged.

### Forgot password
- Now the standard dialog: `AppModal.Prompt` with a placeholder, a "Send request" button and a "Please
  enter your username." message under the field when it is empty. Same request, same neutral reply.
  (`Prompt` gained optional `placeholder`, `okText` and `requiredMessage` parameters; the existing
  calls are unchanged.)

### Change password (`Modules/ChangePasswordModal.vb`)
- **Stepper** across the top of the two-step flow: "Verify it's you" → "Code & new password". On step 2
  the first step shows as done and the line fills toward it.
- Fields are `AppTextBox` (eye toggle on password fields), buttons are `AppButton`, with the same card,
  footer band, rounded corners and scrim as every other dialog. "Send code" shows a spinner while the email
  is sent. All checks and the email/OTP flow are unchanged.

### Lock screen (`Modules/IdleLock.vb`)
- Same backdrop and card style as Log in: dark brand background, white RadiusXl card, a lock icon chip,
  `AppTextBox` fields with the eye toggle, and an `AppButton` that spins while it checks. In Admin
  sign-out mode the button turns red (Danger), because it ends the other person's session. Alt+F4
  is still blocked and the logic is unchanged.

### Verified
- Build: 0 errors, 0 warnings. `test-checks.sh`: 35 passed, 0 failed.
- Hidden-desktop harness at 1366×768 (compact) for every menu item of Inventory, Procurement,
  Accountant and Admin, plus the collapsed rail; Inventory again at ~1386×788; Log in (normal and
  inline errors), Forgot password, Lock screen, and all three Change Password dialogs.
- **Not captured: the POS dashboard.** The test cashier has no counted opening cash, so the POS asks for the
  drawer count on open, and the harness can only cancel that dialog (it reopens). Counting the drawer
  from the harness would write a shift count to the database, so it was not done. POS uses the same
  `ShellChrome` code path as the other four, and it builds and runs its Load without errors.
