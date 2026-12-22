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

## Phase 3 — POS (cashier)

Every POS screen and dialog now uses the shared tokens and UI library. The local colour palettes and PNG icon
loading were removed from each builder. Queries, timers, sale/refund/shift logic and the printed slips
are unchanged. All POS keys are kept as before, and **F8** was added as a second key for Void.

### New shared pieces (`UI/`)
- **`DialogShell`** (new): the AppModal frame (chip, title, optional subtitle, body, footer buttons,
  scrim, rounded corners) for dialogs that need their own fields. The first Primary button is Enter and
  Cancel is Esc. Each POS dialog below is built on it.
- **`FilterTabs`** (new): a row of chips with one selected (Brand fill). Hover fades in, and it never
  takes focus, so a barcode scan keeps its target.
- **`CardHeader`** (new): a card title row with an icon chip, a title, an optional subtitle and a hairline.
- **Icons**: `Tag` and `Pause` glyphs added.

### Transaction (the sale screen)
- Catalog and cart keep their layout, restyled with the card, table and media-chip styles. The search
  box is an `AppTextBox`, and an empty catalog or cart shows an empty-state picture with a hint.
- **Payment bar**: large buttons. The first method is Primary and shows its **F9** key cap.
- **Action bar**: buttons with key caps: Void **F6** (tooltip "F6 or F8"), Discount **F2**, Hold **F4**,
  Retrieve **F5**, Reprint **F7**.
- Toasts confirm "Sale held", "Held sale loaded" and a voided held sale. Voiding a held sale asks with a
  red (danger) confirm.
- The Discount dialog and the held-sale picker are DialogShell dialogs. Senior/PWD ID and name errors
  appear under the field instead of in a pop-up.

### Home
- Rebuilt on KPI cards and cards: today's figures, shift status badges, icon chips and a progress bar
  that fills in. Same queries and refresh timers.

### Sales
- KPI cards across the top, FilterTabs for the status filter, an `AppTextBox` search, the table header
  band, row hover, and status badges in each row. Rows reveal in a short cascade. Charts grow in and
  show a tooltip on hover. CSV export is kept.

### Cash Drawer
- The dark top bar is now a slim info strip: an **Open shift** badge (pulsing) or **No shift** (amber),
  then session, cashier and opening time. The clock is gone, since the top bar already shows one. With no
  shift, an amber banner sits above the screen instead of covering the strip.
- **Cash Count** card: table header band. Each denomination row is a full row height with a green chip,
  − / + buttons that never take Tab focus, and a count field. Tab moves down the counts in reading order.
  The total is in the large KPI font.
- **Reconciliation** card: title-case labels and peso formatting. The variance band shows an icon and
  turns green (balanced), amber (over) or red (short).
- **Cash In / Cash Out / Drop to Safe** are large Secondary buttons with icons. Their amount dialog is a
  DialogShell in the matching colour (green, amber, grey) with the shift number as subtitle. An invalid
  or zero amount is flagged under the field.
- **Reset Count** is a red ghost button and asks first. **Print Count** is Secondary and **Close Drawer** is
  Primary. Closing asks with a red confirm. Toasts confirm "₱x recorded" and "Shift closed. Variance ₱x".

### Returns
- Receipt lookup is an `AppTextBox` with a **Look up** button. "Enter a receipt number first." and "No
  completed sale with that number." appear under the box, not in a pop-up.
- The items card has a card header and empty-state pictures. Rows have a painted checkbox, the
  price paid, and − / + buttons.
- Summary card: the reason is an `AppSelect`, and the restocking fee is an `AppNumeric` (0–50 %). The
  total refund sits on a green band in the large KPI font.
- Refund method buttons: the selected one is Primary and the others are Secondary. Actions: Cancel (red ghost),
  Clear, Print Slip, Process Refund (Primary). Processing asks with a red confirm, and "Refund complete" is
  now a toast. Admin approval is unchanged.

### Payment dialogs (`Modules/POS/`)
- **Payment amount** (Cash, E-wallet and other methods): a large amount field with a focus glow. The
  icon and colour follow the method. A live line under it reads "Change due ₱x" or "Short by ₱x".
- **Add / request payment method**: DialogShell with `AppTextBox`, `AppRadio` and `AppCheckBox`. Missing
  fields are flagged under the field.
- **Cheque details**: two `AppTextBox` fields with their own inline errors.
- **Confirm sale**: summary rows and a green band with "Change due" (cash) or "Amount charged". Confirm
  Sale has focus, so Enter confirms.
- **Sale complete**: a check mark that pops in and draws itself, the big total, the sale rows and a
  full-width **Done** button (Enter or Esc).
- **Start of Shift** (opening cash count): DialogShell with the last shift's amount on a green band, then
  bills and coins in two columns of chips and count fields. Enter moves to the next box. The counted total
  is in the large font, with a green, amber or red comparison line. The "cannot start" message is a red
  banner inside the dialog. It still cannot be cancelled, as before.
- **Print preview** (receipt and drawer count): only the frame changed. It now has rounded corners, a white
  header with the print icon, the document name and "This is exactly how it will print", an icon close
  button, and a footer with Close and **Print**. The slip itself is unchanged.

### Size
- POS files: 2,207 lines added, 4,721 removed (−2,514 net across 12 files). New UI files: 373 lines.

### Verified
- Build: 0 errors, 0 warnings. `test-checks.sh`: 35 passed, 0 failed.
- Hidden-desktop harness at 1146×720 for Transaction, Home, Sales, Cash Drawer (open shift and no
  shift), Returns (empty, loaded and not found), all six payment dialogs, Start of Shift, the cash-amount
  dialog and the print preview.

## Phase 3 — Inventory

All Inventory pages follow the POS page pattern. There is no big page title, because the breadcrumb already
shows it. Each page has an action row with a one-line summary and the buttons on the right, then a row of
KPI cards, then the content card. Queries, rules and permissions are unchanged.

### Shared piece
- `CardHeader.Create` takes an optional `reserveRight`, so a header can leave room for a link button.

### Home
- A greeting line, plus a badge on the right: "All stocked", "N items need restocking" or "Figures
  unavailable". Clicking the badge opens Low Stock.
- Four clickable KPI cards (count-up) that open the Item List with that filter.
- Chart cards with a card header and a "View all" link. Empty charts show an empty-state picture
  ("All stocked up", "No stock movements"). The clock and the PNG icons are gone.

### Item List
- Action row: a search box and **Add Item**. The KPI cards act as status filters, and the selected card is
  outlined. Categories are `FilterTabs`.
- Table: grey header band, status badges in the rows, and an empty state when nothing matches.
- Add / Edit / View dialog: rounded frame with an outline, a white header with an icon chip and a close
  button, framed fields with a green focus ring, and a footer with Cancel, Save and Delete (red ghost).
  Delete asks with a red confirm. Save and delete show a toast.

### Stock Levels
- A summary strip shows total units and total value, with count-up. The four tier cards (Normal, Low,
  Critical, Out) filter the table. Category tabs, status badges and an empty state.

### Low Stock
- Actions: Copy order list, My Requests, New Request. Three KPI cards: items, units short, value to
  restock. "Copied" feedback is now a toast. Empty state: "Nothing to restock".

### Stock Adjustment
- Fields have a green focus ring. **Save Adjustment** and **Clear** are standard buttons. Saving asks
  first, and the confirm is red when stock goes down. Success is a toast. Fixed the clipped reorder hint.

### Put Away
- The list shows a "Pending" badge and a truck empty state. The form has an icon back button, a large
  heading and a **Confirm Stock In** primary button.

### Transaction History
- KPI cards (count, in, out, net; net turns red or green with its sign), one filter row with a debounced
  search box, the grey header band, an empty state, and icon pager buttons.

### Reports
- The report tabs are `FilterTabs` in the title row, with **PDF** and **Print** on the right. The
  From / To and filter labels match the rest of the app. The report output is unchanged.

### Size
- 10 files: 759 lines added, 1,605 removed (−846 net).

### Verified
- Build: 0 errors, 0 warnings. `test-checks.sh`: 35 passed, 0 failed.
- Hidden-desktop harness at 1146×720 for Home, Item List (plus the Add, Edit and View dialogs), Stock
  Levels, Low Stock (empty), Stock Adjustment (empty and selected), Put Away (list and form), History and
  Reports. Low Stock rows were not shot: the test database has no low-stock items, and it was kept
  read-only.

## Phase 3 — Procurement

Same page pattern as POS and Inventory: no big page title, a one-line summary with the page's buttons on
the right, KPI cards, then the content card. Queries, approvals, payments and permissions are unchanged.

### Shared pieces
- **`UI/PageKit.vb` (new).** The list pages written before the UI library (Procurement, Accountant, Admin)
  keep their own helper names, and those helpers now hand off to PageKit: summary line, action buttons
  (a leading "+" becomes the Add icon; PDF / Print / Export get their icons), KPI cards, search box,
  grey column band, icon pager buttons, empty states, and status chips. A status chip takes the
  badge tone nearest to its old colour.
- **`KpiCard.DisplayText`.** Lets a KPI card show text that is not a plain number. PageKit's summary
  cards follow a hidden label the page already updates, so pesos and counts still count up.

### Screens
- **Dashboard:** greeting with a "N requests to order" badge, four KPI cards (Active POs and Total PO
  value open Purchase Orders; Expected this week opens Delivery Tracking), and two list cards with
  grey column bands, status badges, a **Review** button and empty-state pictures.
- **Purchase Requests, Payment Records, Reports:** summary line, **New Request** / **Record Payment** /
  **PDF** / **Print** as standard buttons, an icon search box, KPI cards, a grey column band, status
  badges in rows, empty-state pictures, and icon pager buttons.
- **Purchase Orders:** summary line, **New PO**, and `FilterTabs` for All Active / Draft / Ordered /
  Partial / Received / Cancelled. Cards use status badges and a **View** button. The empty state is
  a picture card.
- **Suppliers:** summary line, **Add Supplier**, status badges, **View** buttons.
- **Price Quotations:** summary line, `FilterTabs`, a grey column band and an empty-state picture.
- **Receive Goods, Delivery Tracking:** summary line (Delivery adds a red "N overdue" badge), status
  badges and empty-state picture cards.
- Not changed in this pass: the inside of the New PO, PO detail, Receive and Quotation detail forms.
  They work as before and still use their older buttons.

### Size
- 9 Procurement files and `UI/Card.vb`: 533 lines added, 1,574 removed. New `UI/PageKit.vb`: 281 lines.

### Verified
- Build: 0 errors, 0 warnings. `test-checks.sh`: 35 passed, 0 failed.
- Hidden-desktop harness at 1146×720 for all nine Procurement pages. Rows on the Dashboard lists
  and Purchase Orders could not be shot: the test database has no approved requests or open POs, and
  it was kept read-only.

## Phase 3: Accountant screens (Dec 8 2026)
- Dashboard, Income & Expenses, Payables, Sales History: KPI tiles are now KpiCards (icon chip, count-up figure) through PageKit.SummaryCard.
- Income, Ledger, Payables, Sales History: column headers use TableStyle header labels; pager ‹ › are Secondary icon buttons; empty lists show an EmptyState with an icon.
- Ledger: KPI tiles stay as they are because they are clickable filters; DEBIT/CREDIT headers now match the other headers.
- Reports: PDF/Print are AppButtons.
- Fixes: the "Income & Expenses" title lost its "&"; the Sales History pager overlapped the page text until a resize.
- No SQL, permission or printout changes. test-checks.sh 35/35.

## Phase 3: Admin screens (Dec 8 2026)
- Categories, Color Formulas, Inventory/Sales Overview, Suppliers, User Management: summary tiles are KpiCards via PageKit.SummaryCard (a tile badge such as "Review" moves into the footnote).
- All list pages: PageKit column headers, EmptyState empties, icon pager buttons, AppButton actions.
- Admin Dashboard, Financial Reports and Procurement Overview KPI tiles keep their current look (delta/period layouts).
- Fixes: pager text overlapped the next button on Activity Log and the three Overview pages; "Store Information & Tax" lost its "&"; the Color Formulas empty state was clipped.
- No SQL, permission or printout changes. test-checks.sh 35/35.

## Shared: AdminApprovalModal (Dec 8 2026)
- Rebuilt on DialogShell: danger-tone lock header, AppTextBox fields (password with reveal), footer buttons, scrim. Esc cancels, Enter approves.
- The Approve button is disabled while the credentials are checked. Same checks, messages and activity-log entries as before.
- No longer uses PaymentMethodModal.MakeField/MakeButton/RoundedPath.

## Shared: Low-stock login notice (Dec 9 2026)
- `LowStockAlert.ShowLoginNotice` is now a DialogShell (warning tone): up to six items, lowest stock first, each with a status badge ("Out" in red, "N left" in amber), then "and N more" and the buttons **Later** / **Open Low Stock Alerts**.
- Same count, same restock rule (`NeedsRestockSql`), same result (True opens Low Stock Alerts). The item query is read-only and only logs on error.
- Verified with the empty list and with sample rows through the gallery harness.

## Shared: Procurement and Inventory dialogs on DialogShell (Dec 9 2026)
- **Review Purchase Request:** icon chip header with the request number, requester and date; status badge at the top right; table header band; reason field is an AppTextBox. Buttons: Cancel / **Reject** (red, danger) / Approve. Enter no longer approves; a decision is always a click. Read-only and rejected views keep the decision line.
- **My Purchase Requests:** DialogShell frame; rows use status badges ("Waiting for approval" pulses); **Edit** is a ghost button and **Remove** a red danger-ghost button; the empty list is an EmptyState picture.
- **Confirm goods receipt / Confirm stock-in:** AppTextBox fields with helper lines, AppRadio condition choices, AppCheckBox certification, password field with reveal. Fix: when problem lines pre-fill the remarks, only "discrepancy" shows as ticked (both radios used to look ticked).
- **Record Payment:** DialogShell frame; the PO list, dates and text fields sit in AppTextBox-style frames (`DialogShell.FieldHost`, new); sentence-case captions; facts tile and item list restyled; AppCheckBox for "Final payment".
- **PO details:** header with PO number, supplier and status badge; facts tile; table header band; footer buttons.
- **New / Edit Purchase Request:** DialogShell frame; framed purpose, search (search icon) and qty/cost fields; the per-line remove is a red icon button; the empty basket is an EmptyState. Cancel still asks before dropping a filled basket.
- **Report preview window:** white header band with an icon chip and "Print preview" / "PDF preview", grey page area, footer with AppButtons (**Print** / **Save as PDF** with icons). The printed and PDF page is drawn by the same unchanged routine.
- No SQL, permission, message or printout changes.
- Verified in the gallery harness: each dialog shot with real data from the test database and with sample rows for states the database lacks (pending request, rejected request, pending rows).

## Settings (Dec 9 2026)
- All Settings buttons are AppButtons (Primary / Secondary).
- Destructive actions are red danger buttons: **Restore** (folder and each backup row), **Delete Forever** (Recycle Bin), **Reject** (Payment Requests) and **Request Removal** (Payment Methods).
- The "Restore the database" and "Delete forever" questions are now the red danger confirmation (Cancel / Restore, Cancel / Delete forever) instead of a Yes/No box. Same wording; Restore still asks you to type RESTORE afterwards.
- Tabs, cards and texts unchanged. No SQL or permission changes.

## Admin KPI tiles (Dec 9 2026)
- **Admin Dashboard:** the four sales tiles and the four store-health tiles are KpiCards (icon chip, count-up figure). Sales tiles show the change against the previous period as a trend arrow and percentage; with no earlier sales the footnote says "new" or "no change". Health tiles keep their colour meaning through the chip (red low stock, amber pending POs / requests, green open shifts) and stay clickable to the same screens.
- **Financial Reports:** the six summary tiles are KpiCards through PageKit.SummaryCard.
- **Procurement Overview:** the four tiles are KpiCards; filters still update the figures in place and each tab keeps its own captions.
- No SQL or figure changes.

## Fix: two-line rows on the Admin overviews (Dec 9 2026)
- Inventory Overview (product + SKU), Procurement Overview (PO / request / quotation + sub-line) and Sales Overview (sale + time): the two lines are stacked by their real text heights, so the bold first line no longer covers the top of the second.

## Fix: Ledger column headers (Dec 9 2026)
- Journal Entries and General Ledger: DEBIT, CREDIT and BALANCE sat a few pixels lower than the other column headers. They are now centred in the header band like the rest.

## Bigger POS buttons (Dec 9 2026)
- Owner request: the cashier buttons were too thin for counter use. Two POS-only sizes, so the rest of the app keeps its heights:
  `AppButtonSize.PosPay` (`Theme.PosPayH`, 62 px at 768 / 68 px at full size, Semibold 12 pt, 22 px icon) and
  `AppButtonSize.PosAction` (`Theme.PosActionH`, 48 / 52 px, Semibold 11 pt, 20 px icon). Both draw a larger key cap
  (Semibold 9 pt, 24 px tall, 75% ink) so the F-key reads from arm's length.
- **Transaction:** Cash / Card / E-Wallet / Cheque use PosPay; Void / Discount / Hold / Retrieve / Reprint use PosAction.
- **Returns:** Cash / Card Reversal / E-Wallet use PosPay; Cancel / Clear / Print Slip / Process Refund use PosAction.
- **Cash Drawer:** Cash In / Cash Out / Drop to Safe use PosPay; Reset Count / Print Count / Close Drawer use PosAction.
- The button rows grew by 32 px in total; the space comes from the scrolling catalog / item / denomination lists.
  At 1366×768 the cart Total, the last catalog row, the Refund Summary total and Over / short stay in view.
- F-keys unchanged: F2 Discount, F3 Search, F4 Hold, F5 Retrieve, F6/F8 Void, F7 Reprint, F9 Pay.

## Paint-themed sign-in (Dec 9 2026)
- New `Auth/PaintArt.vb` draws the artwork in code (no image files):
  - three wide, overlapping diagonal brush strokes across the lower left panel (teal #00A88E, warm yellow #F2C14E,
    coral #E76F51) with wavy edges, bristle texture and streaked ends, and two drips under the coral stroke;
  - a flat brush (wooden handle, metal ferrule, teal-tipped bristles) resting at the end of the teal stroke;
  - a fan of five paint chips under the tagline.
- **Paint-in:** on load the strokes paint in left to right, one after another (600 ms each, the brush riding the teal
  stroke's leading edge), then the drips run (450 ms). Driven by `Motion.Run`; with motion off (Windows setting or
  `PAINTPOS_MOTION=off`) everything is drawn at once. The art is rendered once per frame into a cached bitmap, so the
  transparent labels over it only copy it (a repaint went from ~47 ms to ~13 ms).
- **Logo tile:** teal tile with a white brush glyph. It used to load `paint.png` from the working folder, which is only
  found when the program starts from the source folder, so on the store laptop the tile was a blank white square.
- Store name, tagline and the three check-mark lines are re-spaced between the chip fan and the strokes.
- Background: the two pale circles on the page are replaced by large, soft versions of the same three strokes
  (bottom left, and turned round at the top right; cached in a bitmap), and a very faint small set sits in the
  empty lower-right corner of the white form panel, below the fields (`PaintArt.DrawStrokeSet`).
- Right side: a short teal brush-stroke underline under "Welcome back". Fields, throttle, Forgot password, messages and
  tab order unchanged.

## Last dialogs and the idle lock (Dec 9 2026)
- **Categories → Merge:** the picker is a DialogShell (folder chip, "Merge <name>", count of targets as subtitle);
  the drop-down sits in a field frame and its list uses the selected-row tint. Same choices, same confirm, same result.
- **User Management → Add / Edit user:** DialogShell header (icon chip, title, subtitle) and footer band with
  Cancel / **Create user** or **Save changes**; fields use the DialogShell field frame (caption, N400 border, green
  when focused); a little more space between rows so the hints under Email and Sales quota don't touch the next
  section. Same fields, validation messages and results.
- **User Management → Reset password / confirm your password:** DialogShell with a lock chip; same message, field and
  buttons.
- **Idle lock cover:** the dark backdrop now carries the sign-in's paint strokes (muted), the store name and a live
  clock with the date (repainted when the minute changes), and the card has a shadow and a footer band behind
  "Not you? Admin sign-out" and **Unlock**. Unlock and Admin sign-out work exactly as before.
- No SQL, permission or message changes.

## Pre-merge review (Dec 9 2026)
- Reviewed main..ui-modernization (AppButton POS sizes, sign-in bitmap caching and disposal, DialogShell conversions in
  User Management and Categories, idle-lock clock timer): no correctness bugs found.
- **Fix:** Admin → Suppliers search box widened (250 → 290 px) so its hint "Search by name, company or contact…" is no
  longer cut off at 1366×768. Same search behaviour.
- `paint.png` stays: the sidebar logo (`UI/ShellChrome.vb`) and the thermal receipt logo (`ReceiptPrinter.vb`) still load
  it; only the sign-in stopped using it.
- Checks: test-checks.sh 35 passed / 0 failed; build 0 errors / 0 warnings; harness qa (all three clickable Admin
  Dashboard tiles open their page, Request Review ignores Enter), auth and gallery runs clean; all 41 role screens
  shot at 1366×768 content size with nothing cut off.

## Two-column log-in page (Dec 22 2026)
- Owner request: a modern, web-style log-in with two columns, no slideshow, still paint-themed and not static.
- **Left column** (new `Auth/LoginCanvas.vb`): a paintbrush paints one six-colour stroke across the column when the page
  opens (1.7 s), then rests and sways; two drips run off the stroke. Ink drops gather on the brush, fall and land in a
  small pool of paint. Each landing recolours the pool, the word "color" in the headline and the stroke under
  "Welcome back". The brush leans toward the mouse, a click leaves an ink drop, and moving to a field lets a drop fall.
- **Right column:** the same form on white, with taller 44 px fields (`AppTextBox.FieldHeight`), centred, and the date
  and time at the bottom. The columns meet in a dry-brush edge instead of a straight line.
- **Removed:** the rotating sayings (`Auth/SayingsCarousel.vb`), the fan deck and the floating swatches.
- Log-in rules, lockout, messages, Forgot password, tab order and Enter unchanged. No SQL changes.
- Cost: about 4 ms per frame at 1366x768; frames stop while the page is hidden after a log-in. With motion off
  (Windows setting or `PAINTPOS_MOTION=off`) the finished picture is drawn and nothing moves.

## Log-in: clean divider, paint can and swatch cards (Dec 22 2026)
- Owner request: the rough divider looked like a crack, and the left side needed more elements.
- The two columns now meet in a plain straight line.
- The pool is now an open **paint can** with the store logo. It starts as white base paint; each drop tints the paint,
  the runs over the rim, the label band, the word "color" and the stroke under "Welcome back".
- Three floating **swatch cards** (Coral, Yellow, Teal). Clicking one sends that color into the can next.
- Small paint flecks appear along the stroke as the brush passes, with one soft tone-on-tone brush mark behind.
- Right column: faint paint strokes in the lower-right corner; the date and time line up with the form.
- Log-in behaviour unchanged. About 5 ms per frame at 1366x768.

## Log-in: color wheel instead of swatch cards (Dec 22 2026)
- Owner request: no floating Coral / Yellow / Teal cards. In their place a slowly turning color wheel of six ink drops;
  the drop about to fall swells, the middle shows the can's color, and clicking a drop sends that color into the can.
- The date and time are centered under the Log In button; the corner strokes shrink so they never touch them.
- The stroke under "Welcome back" now blends to each new color in step with the can and the headline, without flicker.
