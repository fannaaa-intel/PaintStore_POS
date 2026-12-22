# PaintStore POS — Design System

Status: **proposal for approval (Phase 0)**. Once approved, `Modules/Theme.vb` implements every token below
and the `UI/` controls implement every component. No colour, font, spacing or radius is written anywhere
else.

Platform: WinForms + GDI+ on .NET Framework 4.7.2, DPI-unaware, Segoe UI. Targets: 1366×768 (compact) and
1920×1080 at 125% (seen as about 1536×864, also compact). `Theme.Compact` / `Theme.Dense()` stay.

## 1. Direction

**Calm, dense and trustworthy.** It is a till and a back office, not a marketing site, so data comes first:
white cards on a cool grey-green page, one brand green used sparingly for actions and the active state,
and colour reserved for meaning (paid, low stock, overdue). The sidebar goes dark forest green so the brand
reads at a glance and the content area stays neutral. Everything is drawn with one radius family, one
shadow recipe and one icon font, so all five roles feel like one product.

Contrast ratios in this document were computed with the WCAG 2.x formula, not estimated.

## 2. Colour

### 2.1 Brand (built on the existing green `#00A88E`)

| Token | Hex | Use | Contrast |
|---|---|---|---|
| `Brand50` | `#E8F6F2` | selected row, active nav wash, info tint | — |
| `Brand100` | `#CDEDE5` | hover wash on brand surfaces | — |
| `Brand300` | `#5FD3BC` | active nav text and icon on the dark sidebar | 7.78:1 on `Sidebar` |
| `Brand500` | `#00A88E` | **the existing brand green**: icons, chart series 1, progress, focus glow. Not for text on white | 3.00:1 (large or non-text only) |
| `Brand600` | `#00866F` | **primary button fill**, links, focus ring | white text 4.53:1 ✓ |
| `Brand700` | `#006B59` | primary hover; brand text on `Brand50` | white 6.47:1; on Brand50 5.82:1 |
| `Brand800` | `#0A4F42` | primary pressed; headings on tints (today's `Theme.Dark`) | 8.55:1 on Brand50 |
| `Sidebar` | `#12302A` | sidebar background | white 14.17:1 |
| `SidebarHover` | `#1B3F37` | nav item hover | — |
| `SidebarActive` | `#21493F` | nav item active fill (plus a 3 px `Brand300` bar) | — |

> Why primary moves from 500 to 600: white text on today's `#00A88E` is 3.00:1 and fails AA on every
> primary button. `#00866F` is the same hue, about one step deeper, and passes at 4.53:1. `#00A88E` stays
> the brand colour for logo, icons and charts.

### 2.2 Neutrals (slightly green-tinted, to sit with the brand)

| Token | Hex | Use | Contrast on white |
|---|---|---|---|
| `N0` | `#FFFFFF` | cards, inputs, modals | — |
| `N50` | `#F5F7F6` | page background | — |
| `N100` | `#EEF2F0` | table header band, secondary button, chip | — |
| `N150` | `#E6EBE9` | row divider, skeleton base | — |
| `N200` | `#DCE3E0` | card border, divider | — |
| `N300` | `#C3CDC9` | disabled border, skeleton highlight | — |
| `N400` | `#83918C` | **input border** (rest), disabled icon | 3.28:1 (non-text ✓) |
| `N500` | `#637069` | placeholder, captions, hints, axis labels | 5.18:1 ✓ (4.68 on `N100`) |
| `N600` | `#56645F` | secondary text | 6.21:1 ✓ |
| `N700` | `#3D4A46` | body text | 9.27:1 ✓ |
| `N900` | `#1A2421` | headings, figures | 14.8:1 ✓ |

Today's `FaintText` (2.57:1) is retired. Its uses move to `N500`.

### 2.3 Semantic

Each has a solid tone (icons, bars, borders), a text tone (passes AA on white **and** on its own tint) and a
tint background (badges, banners, row highlight).

| Meaning | Solid | Text | Tint | Text on tint |
|---|---|---|---|---|
| Success (paid, completed, normal) | `#12895A` | `#0B7A4B` | `#E7F6EE` | 4.82:1 ✓ |
| Warning (low, partial, due today) | `#E08A00` | `#9A5200` | `#FFF4E5` | 5.40:1 ✓ |
| Danger (out, void, overdue, error) | `#C8372D` | `#A82A22` | `#FDECEA` | 6.08:1 ✓ (white on solid 5.20:1) |
| Info (ordered, sent, draft notes) | `#2563B8` | `#1E4F94` | `#EAF1FB` | 7.10:1 ✓ |
| Neutral (cancelled, inactive, read-only) | `N500` | `N700` | `N100` | 8.20:1 ✓ |

Rule: status is **never colour alone**. Every badge carries its word ("Low", "Overdue"), and charts keep the
existing word labels.

### 2.4 Interaction states (derived, exposed as tokens)

| Token | Value |
|---|---|
| `HoverOverlay` | `N900` at 4% alpha over any surface |
| `PressedOverlay` | `N900` at 8% alpha |
| `FocusRing` | 2 px `Brand600`, 2 px offset, drawn outside the control |
| `FocusGlow` | `Brand500` at 20% alpha, 4 px, behind the ring on inputs |
| `Disabled` | text `N400`, fill `N100`, border `N200`; icons `N300` |
| `Selected` | `Brand50` fill + `Brand600` 3 px leading bar (rows, nav, tabs) |
| `Scrim` | `N900` at 45% alpha behind modals and the idle lock |

### 2.5 Chart palette (categorical, in order)

`#00A88E` brand · `#2563B8` blue · `#E08A00` amber · `#8E5CC4` violet · `#D2557A` rose · `#5A7D2B` olive.
Gridlines `N150`, axis `N200`, labels `N500` 8 pt. Positive or negative series use Success or Danger solids.

## 3. Typography — Segoe UI

One family; weight carries hierarchy. Sizes are points (the app is DPI-unaware). Compact values apply when
`Theme.Compact`.

| Token | Face | Size (comfortable / compact) | Use |
|---|---|---|---|
| `Display` | Semibold | 24 / 20 | KPI figures, sale total |
| `H1` | Semibold | 16 / 14 | page title (top bar) |
| `H2` | Semibold | 12 / 11 | card title, modal title |
| `H3` | Semibold | 10 / 10 | section label, table header (uppercase, +0.5 tracking) |
| `Body` | Regular | 9.5 / 9.5 | default text, table cells, inputs |
| `BodyStrong` | Semibold | 9.5 / 9.5 | emphasised cell, button label |
| `Small` | Regular | 8.5 / 8.5 | captions, helper text, badges |
| `Tiny` | Semibold | 7.5 / 7.5 | nav badge counts, dense chips |
| `Mono` | Consolas | 9.5 | receipt preview, codes (receipt printout unchanged) |
| `Icon` | Segoe Fluent Icons → Segoe MDL2 Assets | 10 / 12 / 16 / 20 | glyph icons |

All fonts are created once and cached in `Theme`. `Theme.Regular()`, `Semibold()` and `SemiboldBold()`
remain for the rare odd size. **Bold** (`FontStyle.Bold`) is reserved for the sale total and KPI figures; all
other emphasis is Semibold. Numbers in tables use `Body` with right alignment. Label case is Title Case
for buttons and headings, sentence case for helper text and messages, and UPPERCASE only for table headers
and sidebar section labels.

## 4. Spacing, radii, elevation

### 4.1 Spacing (4/8 px grid)

`S1 4` · `S2 8` · `S3 12` · `S4 16` · `S5 20` · `S6 24` · `S8 32` · `S10 40`

- Page padding: `S6` (compact `S4`). Gap between cards: `S4` (compact `S3`).
- Card padding: `S5` (compact `S4`). Header to body: `S3`.
- Form: label to field `S1`; field to field `S4`; field to helper text `S1`.
- Control heights: input and button 36 (compact 32); large POS button 52 (compact 46); icon button 32.
- Table row: **44 (compact 36)** for standard lists, **56 (compact 46)** for rows with a thumbnail or two
  lines. The 17 current heights collapse to these two. Header row 36 (compact 32).

### 4.2 Radii

`RadiusXs 4` (progress bars, swatches) · `RadiusSm 6` (badges, chips, checkboxes) · `RadiusMd 8` (buttons, inputs, menu items) ·
`RadiusLg 12` (cards, table containers, popovers) · `RadiusXl 16` (modals, login card) · `RadiusPill 999`

### 4.3 Elevation (soft shadows, drawn with the layered recipe already in `PanelRenderer`)

| Token | Offset Y | Spread | Peak alpha | Use |
|---|---|---|---|---|
| `Elev0` | — | — | — | flat; border `N200` only (tables inside cards, inputs) |
| `Elev1` | 2 | 6 | 14 | cards on the page |
| `Elev2` | 4 | 12 | 20 | hovered clickable card, dropdowns, toasts |
| `Elev3` | 8 | 24 | 28 | modals, login card, idle lock card |

Shadow colour is `#16302A` (a green-black), never pure black. Elevated cards keep a hairline `N200` border.

### 4.4 Motion — minimalist, but alive

Updated Dec 2026 (owner + adviser): the UI stays minimalist (no decoration, gradients or extra widgets) but
must not feel "dead". Motion is used only as feedback, through one shared engine (`UI/Motion.vb`):

- hover / press colour fades 120 ms; clickable cards lift Elev1 → Elev2 over 150 ms
- sidebar active indicator slides 150 ms; collapse to the icon rail animates its width 250 ms
- KPI figures count up from 0 when a dashboard opens (400 ms, the one longer tween), trend arrows fade in after
- toasts slide 24 px + fade in 150 ms, fade out 250 ms; success check pops and draws in
- skeleton shimmer 1.2 s while a read-only list loads, then rows fade in 150 ms; spinner 1 s/turn
- charts grow in once (400 ms); hover tooltips and point highlights
- live signals: clock, pulsing dot on "open shift" / "pending" badges, the low-stock bell counts up and shakes
  once when new alerts appear

Rules: ease-out, 120–250 ms; one ~60 fps WinForms timer for everything; double-buffered; never on
data-entry fields; never blocks the cashier (POS stays instant); no motion on screen switches (they swap in
one paint with layout suspended). Off with `PAINTPOS_MOTION=off`, and automatically when Windows
"Animation effects" is off. When unsure whether something is too much, it is left out.

## 5. Icons

- Font: **Segoe Fluent Icons** (Windows 11, present on the dev PC), falling back to **Segoe MDL2 Assets**
  (Windows 10). The codepoints below exist in both fonts, so the fallback renders the same icon.
- One style: outline, 1 px stroke as designed by the font, drawn with `TextRenderer` in the token colour.
  Sizes: 12 (inline), 16 (buttons, nav), 20 (top bar), 32 (empty states).
- `UI/Icons.vb` exposes names, not codepoints: `Icons.Home`, `Icons.Cart`, …
- The PNG icons are retired from the UI. The brand logo `paint.png` stays as the only bitmap.
- Every icon-only button has a tooltip.

| Name | Glyph | Replaces |
|---|---|---|
| Home | `E80F` | home.png |
| Cart / New sale | `E7BF` | cart.png, transaction.png |
| Sales history | `E81C` | sales.png, recent.png, time-past.png |
| Returns | `E7A7` (undo) | return.png |
| Cash drawer | `E8C7` (payment card) / `E825` (bank) | coins.png, wallet-income.png |
| Inventory / box | `E7B8` | inventory.png |
| Low stock / alert | `E7BA` (warning) | — |
| Requests / clipboard | `E9D5` (checklist) | clipboard.png, task-checklist.png |
| Quotation / document | `E8A5` | quotation.png, newspaper.png |
| Purchase order | `E8F1` (library) | — |
| Receive / delivery | `E806` (delivery truck) | received.png, express-delivery.png |
| Suppliers / people | `E716` | group.png, user.png |
| Reports / chart | `E9D9` | bar-chart.png, report.png, diagram.png |
| Ledger / money | `E8EF` (calculator) | — |
| Settings | `E713` | settings.png, setting.png |
| Notifications | `EA8F` (ringer) | notification.png |
| Logout | `F3B1` (sign out) | logout.png |
| Menu | `E700` | burger-menu.png |
| Search | `E721` | — |
| Add | `E710` | add.png |
| Edit | `E70F` | — |
| Delete | `E74D` | delete.png |
| Close | `E711` | "×", "✕" |
| Check | `E73E` | "✓" |
| Chevron right / down | `E76C` / `E70D` | right-chevron.png, down-arrow.png |
| Back | `E72B` | previous.png |
| Trend up / down | `E70E` / `E70D` (in Success/Danger) | up-arrow.png, arrow.png |
| Show / hide password | `E7B3` / `ED1A` | eyeopen.png, eyeclose.png, "👁" |
| Print | `E749` | — |
| PDF / save | `E74E` | — |
| Phone / mail / location | `E717` / `E715` / `E707` | phone.png, mail.png, location.png |
| Lock | `E72E` | — |
| Clock | `E823` | clock.png |
| Info / error / success | `E946` / `EA39` / `E930` | — |

(Glyph codepoints are verified against both fonts during Phase 1; any that differ get a per-font mapping.)

## 6. Components (`UI/` folder)

Every control is double-buffered, owner-painted, takes its colours and fonts only from `Theme`, disposes its
GDI objects in `Using` blocks, and implements **normal / hover / pressed / focused / disabled**.

### AppButton
- Variants: **Primary** (`Brand600`, white text), **Secondary** (`N0` fill, `N400` border → `N700` text),
  **Ghost** (no fill; `Brand700` text; hover `N100`), **Danger** (`Danger` solid, white text),
  **DangerGhost** (danger text, tint hover).
- Sizes: Sm 32, Md 36, Lg 52 (POS pay buttons). Compact: 28 / 32 / 46.
- Optional leading icon; icon-only form (square, requires a tooltip).
- States: hover darkens one step (`Brand700`); pressed two steps (`Brand800`); focus = `FocusRing`;
  disabled = `Disabled` tokens and no hand cursor.
- `IsLoading`: label replaced by a spinner plus an optional "Saving…" caption; clicks are ignored; width
  is kept so the layout does not jump.
- Optional shortcut hint: right-aligned key cap ("F9") in `Small`, 60% opacity.

### AppTextBox (and matching inputs)
- Layout: label (`Small` Semibold, `N700`) / 36 px field / helper or error (`Small`).
- Field: `N0` fill, 1 px `N400` border, `RadiusMd`. Hover border `N500`. Focus border `Brand600` + `FocusGlow`.
  Error border `Danger`, with the error text in `DangerText` and an `EA39` icon. Disabled: `N100` fill.
- Placeholder in `N500`. Optional leading icon (search) and trailing action (clear ×, show password).
- Matching: **AppComboBox** (built on the existing `FilterFields` popup approach: painted face plus a
  borderless popup list); **AppDatePicker** (same, with the calendar popup); **AppCheckBox** and
  **AppRadio** (16 px box, `RadiusSm`, `Brand600` when checked); **AppNumeric** (field plus −/+ steppers,
  arrow keys and mouse wheel; min/max enforced only where the screen already enforces them).

### Card
- `N0` fill, `RadiusLg`, `Elev1`, `N200` hairline. Optional header: title `H2`, subtitle `Small` `N500`, and
  right-aligned action slot. Optional footer strip (`CardFooterPanel`). Clickable cards rise to `Elev2` on hover.

### StatusBadge
- Pill, `RadiusPill`, height 22 (compact 20), `Small` Semibold, tint fill + text tone + optional 6 px dot.
- One central mapping `StatusBadge.ToneFor(status As String)` so "Paid", "Completed", "Normal" are
  always success; "Low", "Partial", "Pending", "Due today" warning; "Out of stock", "Overdue", "Voided",
  "Rejected" danger; "Ordered", "Sent", "Approved" info; "Draft", "Cancelled", "Inactive" neutral.

### KpiCard
- Card with icon chip (32 px, tinted), caption (`Small` `N600`), value (`Display`, `TextFit.FitWidth` kept),
  footnote or trend (`E70E`/`E70D` in success or danger, plus the percentage). Height `Theme.KpiH`.
  Optional selected state (for the KPI cards that already act as filters).

### EmptyState
- Centred: 32 px icon in `N300`, title `BodyStrong` `N700`, one-line hint `Small` `N500`, optional action
  button. `CardTableBody.EmptyText` is routed through it.

### Loading
- **Spinner** (arc, `Brand500`) for buttons and small areas.
- **SkeletonLoader** rows (`N150` bars with an `N100` shimmer) for tables and KPI values while a list loads.
- **BusyOverlay** (`Scrim` at 20% plus spinner) over a card during a write that must stay synchronous.

### Toast
- Bottom-right of the shell, stacked, max 3. Card with `Elev2`, a 4 px tone bar, icon, message, optional
  action ("Undo" is **not** offered, because no write is reversible). Success and info auto-dismiss after
  3.5 s; warning and error stay until closed.
- API: `Toast.Success(owner, "PO-0042 created as Draft")`.

### Stepper
- Horizontal steps: circle (24 px) + label; done = `Brand600` with a check; current = `Brand600` ring;
  pending = `N300`; blocked or rejected = danger. Used for Procurement (Request → Quotation → PO →
  Receive → Put Away → Payment), Change Password (Verify → Code), and POS payment (Method → Tender → Done).
  The stepper only **shows** state that the screen already knows; it never changes the flow.

### Tables (`UI/TableStyle` applied to every hand-built table and `CardTableBody`)
- Header band `N100`, `H3` uppercase `N600`, 36 px, docked top (so it stays when rows scroll).
- Rows 44 / 56 (compact 36 / 46), divider `N150`, hover `HoverOverlay`, selected `Selected`.
- Columns: text left, numbers and money right (tabular), status centred as `StatusBadge`, actions right as
  icon buttons with tooltips.
- Formatting helpers in `UI/Fmt.vb`: `Fmt.Peso(1234.5)` → **₱1,234.50** (negative: −₱1,234.50 in danger),
  `Fmt.Qty`, `Fmt.Date` → **Dec 8, 2026**, `Fmt.DateTime` → **Dec 8, 2026 · 2:05 PM**, `Fmt.Time`.
  These replace the 10 date format strings and the mixed ₱ spellings. **Printed reports and receipts keep
  their current formats.**
- Sort indicators: shown only on columns the screen already sorts by, so the indicator never implies a
  sort that the paged SQL does not perform.
- Pager: one `UI/Pager` ("Showing 51–100 of 1,234" · ‹ 1 2 3 … › ), replacing the per-screen pagers with
  the same page size and queries.

### Charts (`UI/ChartStyle`)
- One helper for the GDI charts (Admin trend, Inventory low-stock and movement, Accountant, POS Sales):
  palette 2.5, `N150` horizontal gridlines only, `N500` 8 pt axis labels, legend as dots above the plot,
  hover tooltip as a small `Elev2` card, and a "No data for this period" empty state.

### AppModal (refresh; signature unchanged so the ~380 call sites keep working)
- Layout: header (icon chip in the tone colour + `H2` title), body (`Body` `N700`), footer (right-aligned
  buttons, Secondary then Primary). `RadiusXl`, `Elev3`, `Scrim` behind.
- Tone from `MessageBoxIcon`: Information → info, Warning → warning, Error → danger.
- New overload `AppModal.Confirm(text, title, confirmText, danger:=True)` for destructive actions: danger
  icon and button, **Cancel focused by default**, Enter confirms only after Tab moves to the danger
  button, Esc cancels.
- Enter = primary (non-destructive), Esc = cancel. Visible focus ring on buttons.
- Every custom modal (Payment, Receive, Request…) reuses the same header, footer and scrim through a
  shared `UI/ModalFrame`.

### Shell (all five roles)
- **Sidebar** 240 px (compact 220), collapsible to a 64 px icon rail (state kept per session):
  `Sidebar` background, logo and store name at the top, grouped sections with UPPERCASE `N500`-on-dark
  labels, items 40 px (compact 36) with a 16 px icon and label, hover `SidebarHover`, active `SidebarActive`
  plus a `Brand300` bar. Low-stock count as a danger pill on the item. Settings and Logout are pinned at the
  bottom. Nav buttons stay non-focusable (barcode Enter); **Ctrl+1…9** switches screens and the
  collapsed rail shows tooltips.
- **Top bar** 56 px (compact 48): page title `H1` (and breadcrumb for inline detail views such as
  "Purchase Orders › PO-0042"), right side: bell (opens the existing low-stock list; badge count from
  `LowStockAlert`), user avatar circle (initials on the role colour) with name and role, and a Logout icon
  button that confirms as before.
- The design-time controls in each `*.Designer.vb` stay; they are restyled at `Load`.

### Login and Idle Lock
- Log-in is a full-window, two-column page. Left (~56%): `LoginCanvas`, the `Sidebar` green coat with the logo, store
  name, one headline and the paint artwork (one brush stroke, a brush, ink drops, a paint can, a color wheel of drops). Right: the form on
  white (username, password with show/hide, Caps Lock warning, inline errors, Log In as a Primary Lg button with a
  loading state, "Forgot password?" as a link), date and time at the bottom. The artwork is the one place besides the
  live signals where motion loops; it stops while the page is hidden and is a still picture with motion off.
- Idle Lock is a centred `RadiusXl` card at `Elev3` over a `Scrim`, showing the signed-in user's avatar and name.

## 7. Keyboard and accessibility

- Logical `TabIndex` on every form; Enter submits the form's primary action; Esc closes or cancels.
- Visible focus ring on every focusable custom control.
- POS shortcuts shown as key caps on their buttons and in a hint strip under the cart.
- Minimum target size 32×32 (POS pay buttons 52 high).
- Text contrast ≥ 4.5:1 and UI-component contrast ≥ 3:1, per the tables above.

## 8. What does not change

Business logic, SQL, permissions, schema, the printed receipt and printed report layouts, the
`LowStockAlert` rule, and the owner's earlier decisions (no sign-up, no Refresh buttons, PDF/Print only).
