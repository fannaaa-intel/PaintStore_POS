# PaintStore POS — UI/UX Audit (Phase 0)

Date: 2026-12-08 · Branch base: `main` @ `3565e12` · Scope: every form, panel, modal and dialog, all five roles.

Baseline before any change: MSBuild **0 errors, 0 warnings**; `test-checks.sh` **35 passed, 0 failed**.

## How this audit was done

Every file in the scope list was opened. Each was swept with the same measures (raw colours, ad-hoc fonts,
tables, modals, keyboard handling, tooltips, tab order, PNG icons, empty and loading states, async), and its
header and layout code were read. Numbers come from `grep` over the source, excluding `*.Designer.vb`.

| Measure | Count today |
|---|---|
| Raw `Color.FromArgb(...)` calls | **973** (25 in `Theme.vb`, so **948 outside `Theme`**) |
| Ad-hoc `New Font(...)` calls | **1,411** (15 in `Theme.vb`): 1,060 Segoe UI, 309 Segoe UI Semibold, 6 Consolas |
| Files that re-declare their own private palette (`MintPrimary`, `CardBorder`...) | ~60 |
| `DataGridView` controls | **0**. Every table is a hand-built list of row panels |
| Distinct table row heights | 17 (from 30 px to 76 px) |
| `Async`/`Await`/`Task.Run`/`BackgroundWorker` around DB calls | **0**. Every query runs on the UI thread |
| Screens with a loading state | 1 (POS Sales History: "Loading transactions…") |
| Explicit `TabIndex` anywhere | **0** |
| Toast or non-blocking success feedback | **0**. Success is always a blocking `AppModal.Show` |
| Icons | 41 loose PNGs, loaded by file name from the working folder; some resized per load |

## Cross-cutting findings (apply to every screen below)

These are listed once here instead of under every screen.

### Visual
- **V1. The brand green fails contrast.** White text on `Theme.Primary` (0,168,142) is **3.00:1**, below the
  4.5:1 WCAG AA minimum for normal text. Every primary button in the app fails today. `FaintText`
  (150,165,160) on white is **2.57:1**, and it is used for hints and captions people need to read.
- **V2. Palette drift.** `Theme.vb` exists, but about 60 files re-declare it privately and then add their
  own extra shades: `HeaderBg (0,100,84)`, `RowAlt`, `GoldValue`, `AccentYellow (220,170,0)`, `LowClr`, and
  more. The shells still declare `MintDarkTop (0,120,110)`, `MintGlow (0,255,200)` and `MintLight`. There are
  four different "card border" greys, three "danger" reds and two "warning" yellow-oranges on screen.
- **V3. No type scale.** 1,411 fonts in about 25 different sizes (7.5 to 26 pt). Page titles range from
  14 pt to 24 pt between roles. `Bold` and `Semibold` are mixed for the same purpose.
- **V4. No spacing scale.** Paddings of 6, 10, 12, 14, 16, 18, 20, 22 and 24 px appear for the same purpose.
  Card radius is 14 px (`PanelRenderer`), 10 px (`AppModal`, popups), 9 px (filter fields), 8 px (fields),
  7 px (modal buttons) or bespoke.
- **V5. Buttons are hand-painted per screen.** Each builder has its own `RoundRect` and hover lambdas. There
  is no shared button: hover, pressed, disabled and focus states differ from screen to screen, and most have
  no pressed, disabled or focus state at all.
- **V6. Icons are low-quality PNGs.** They are bitmaps scaled at runtime (blurry at 125%), cannot be tinted
  for active or disabled states, come in mixed styles (filled, outline, colour), and `Image.FromFile` keeps
  the file locked. If a PNG is missing, a Unicode fallback (`≡`, `👁`, `↻`, `✕`) appears in a different style.
- **V7. Tables are inconsistent.** There are 17 row heights, numbers are right-aligned on some screens but
  not others, header bands use different colours, and hover exists on some lists only. The ₱ sign is written
  two ways (`ChrW(8369)` and a literal `₱`, sometimes in the same file), and dates appear in **10 different
  format strings** (`MMM d, yyyy` ×52, `MMM dd, yyyy  |  hh:mm tt`, `MM/dd/yy`, `MMMM d, yyyy`…).
- **V8. Shadows.** `PanelRenderer` draws a layered shadow only when `elevated`. Most cards use the flat
  14-alpha shadow, so white cards blend into the near-white page.

### UX
- **U1. The UI freezes during database calls.** No query is asynchronous. Opening a large list (Item List,
  Activity Log, Procurement Reports, Sales Overview) blocks the window until it returns, with no feedback.
- **U2. No loading states** (except POS Sales History) **and inconsistent empty states.** `CardTableBody`
  has an `EmptyText`, but many lists are not `CardTableBody` and show a blank card when there is no data.
- **U3. Success feedback is modal.** For example, "Purchase order PO-… created as Draft" interrupts with an
  OK dialog. There are no toasts. This is correct for errors, but too heavy for routine success.
- **U4. Validation happens after Save.** Forms validate in the Save handler and report the first problem in
  a modal ("Please choose a supplier.", "Every line needs a quantity…"). Only the auth and approval modals
  (Login, ChangePassword, AdminApproval, IdleLock, Cheque, OpeningCash, PaymentMethod, ReceiveConfirm,
  RequestReview) have inline error labels.
- **U5. Keyboard.** No screen sets `TabIndex`, so tab order follows creation order, which jumps around on
  most forms. Nav buttons are deliberately non-focusable (good: barcode Enter, see `ScreenHost`), but there is
  no keyboard way into the sidebar either. Hand-painted buttons draw no focus ring. Only modals set
  `AcceptButton`, and Enter does not submit page forms (Item List add/edit, Supplier form, Store Settings).
- **U6. Confirmations.** Void, cancel PO, delete category or formula, deactivate user, payment method
  removal, backup and restore do confirm, but with the same neutral Yes/No styling as an information box.
  Nothing marks them as destructive (no danger colour, and "Yes" is focused by default).
- **U7. Tooltips** exist only on collapsed-nav icons and a handful of icon buttons (about 30 in total).
  Icon-only buttons on rows (edit, remove, ×, chevrons) have none.
- **U8. Error messages** are good at the source (`ErrorLog.ForUser(ex)`), but many say only "Could not load
  X:" plus the technical reason, with no next step.

### Constraints carried forward (owner decisions; this upgrade must keep them)
- No self sign-up. Accounts are created by the Admin only (Sept 2026), so **there is no "Create Account"
  screen** to upgrade. `Auth/CreateAccountForm.resx` is an orphan with no form behind it.
- No Refresh buttons; screens reload on navigation (Sept 2026). This upgrade will not add any.
- Reports are PDF and Print only, always through the preview (Nov 2026). No Excel.
- The stock tier is shown as "Normal", not "Healthy". The low-stock rule is `LowStockAlert.NeedsRestock`.
- Store name: Rainbow Paint Center (`StoreSettings.StoreName`).

---

## Auth

### Login (`Auth/LogIn.vb`)
- Visual: it already has a two-panel card (brand panel plus form). The brand panel's ✓-bullet feature
  list and logo tile are styled differently from the rest of the app. The close "×" is a text glyph.
  18 raw colours and 20 ad-hoc fonts. The field chrome is its own `MakeField`, not shared with any form.
- UX: the show/hide password control is the 👁 emoji (renders in colour and differs per Windows build). A
  Caps Lock warning exists. `SetBusy` disables the form, but the button shows no spinner, and the DB call
  blocks the UI so the busy state barely paints. Errors appear in a label; "Forgot password?" opens a
  separate hand-built dialog (its own field and buttons, Cancel/Send) styled differently from AppModal.
  Keep `LoginThrottle`, lockout, the forced-change path and OTP untouched.

### Create Account
- Does not exist (removed by owner decision, Sept 2026). Admin ▸ Users ▸ New User is the only account
  creation UI, and it is covered under Admin. No work here, apart from listing the orphaned `.resx`.

### Password change and OTP (`Modules/ChangePasswordModal.vb`)
- Visual: two steps (password plus email, then the 6-digit code) on one card, with no step indicator.
  10 raw colours, 8 fonts.
- UX: it has inline error labels (24 references), which is good. The WaitCursor is shown while the email
  sends, but the window freezes (SMTP on the UI thread, several seconds). The code field is a plain text box
  with no 6-box layout and no auto-advance. "Resend code" has no cooldown feedback.

### Forgot password (dialog inside `LogIn.vb`)
- Hand-built, not AppModal: different radius, button sizes and header. No loading state while sending.

### Idle Lock (`Modules/IdleLock.vb`)
- Visual: a full-cover overlay with its own card, which does not match the login card. 4 raw colours,
  7 fonts.
- UX: inline errors exist. The Admin sign-out path is secondary but looks the same as unlock. No Caps Lock
  warning and no show/hide toggle, unlike Login.

---

## POS role (`Dashboard/POS/`)

### POS_STAFF shell
- Visual: a light sidebar (`NavBg 250,252,251`) with PNG icons, a round logo crop and "Paint POS" in 14 pt
  bold. The hamburger is a PNG with a hand-drawn rounded box. 19 raw colours, including unused `MintGlow`
  and `MintMid`. The active state is a tinted button; there is no top bar, so the page title, user and
  role live on each screen differently.
- UX: shortcuts already exist through `ProcessCmdKey`: **F2 Discount, F3 Search, F4 Hold, F5 Retrieve,
  F6 Void, F7 Reprint, F9 Pay, Esc clears search**. Nothing on screen shows them. The collapse to an icon
  rail works, with tooltips. Logout confirms with a plain Yes/No. The shift overlay (opening cash) uses its
  own card style.

### Home (`HomePanelBuilder.vb`)
- Visual: greeting, stat cards and Quick Action tiles. Tile titles are auto-shrunk to fit (13 down to 9 pt),
  which is a symptom of tiles too narrow at 1366. 24 raw colours, 32 fonts, 14 PNG loads.
- UX: no loading state; the stats load on the UI thread. Quick actions have no keyboard hints.

### Sales / New Transaction (`TransactionPanelBuilder.vb`, 2,637 lines)
- Visual: catalog on the left (search, category tabs, rows) and cart on the right. 47 raw colours (most in
  the app), including a bespoke `HeaderBg (0,100,84)` and `GoldValue`. Quantity steppers are small text
  buttons. The total is not visually dominant compared with subtotal and VAT. Out-of-stock rows are greyed,
  with a tag.
- UX: search is not focused when the screen opens (F3 focuses it). The barcode path works through search
  plus Enter, which needs to stay. No shortcut hints. The payment buttons are the same size as other
  actions. The cart has an empty state, but adding an item gives no feedback beyond the row appearing.

### Payment flow (`Modules/POS/PaymentPromptModal`, `PaymentMethodModal`, `ChequePromptModal`, `ConfirmSaleModal`, `SaleCompleteModal`)
- Visual: each modal has its own header (PaymentPrompt uses a gradient themed per method). Five different
  header treatments, button sizes and radii. 42 raw colours across the five.
- UX: amount due and change are shown but not dominant. Enter confirms in most of them. Sale Complete
  offers printing, but there is no inline receipt preview (the receipt preview lives in `ReceiptPrinter`).

### Sales History (`SalesPanelBuilder.vb`)
- Visual: KPI strip, chart and list. 24 raw colours. Its chart styling differs from the Admin and
  Inventory charts.
- UX: the only screen with a loading label. Void (admin-approved) and reprint actions sit on rows without
  tooltips.

### Cash Drawer (`CashPanelBuilder.vb`)
- Visual: denomination counter with +/− buttons. 36 raw colours, 7 hand-painted button styles. Five
  Unicode glyph buttons (+, −, ✓) in a different style from the icons.
- UX: 16 modal calls, several of them success modals. Closing the shift is irreversible but its
  confirmation looks like an info box. "No shift" warning shown once per visit (keep).

### Returns (`ReturnsPanelBuilder.vb`)
- Visual: receipt lookup, then line selection and refund summary. 27 raw colours.
- UX: refund amount not prominent. Refund confirmation not danger-styled. Lookup errors arrive by modal,
  not inline beside the receipt field.

### Receipt preview (`Modules/POS/ReceiptPrinter.vb`)
- The thermal receipt itself is monochrome by design (Consolas, Code 128) and **must not change**. Only the
  preview window chrome (title, toolbar buttons, background) is in scope.

### Opening Cash (`Modules/POS/OpeningCashModal.vb`)
- Visual: its own card style; denomination rows 34 px. UX: it has inline errors. The "less than last shift
  is blocked" rule must stay; it needs clearer danger styling when blocked.

---

## Inventory role (`Dashboard/INVENTORY/`)

### INVENTORY_STAFF shell
- Same issues as the POS shell (light nav, PNG icons, no top bar). The low-stock badge is a red count
  painted on the nav button (`LowStockAlert`); keep it, and mirror it in the new top-bar bell. 17 raw
  colours, 18 PNG loads.

### Home and dashboard charts (`InventoryHomePanelBuilder.vb`, `InventoryDashCharts.vb`)
- Visual: 4 stat cards and 2 GDI charts. Chart colours are local (4 raw colours), gridlines and labels
  differ from the Admin trend chart, and only these charts have hover tooltips (6 references).
- UX: clicking a chart bar navigates (good); nothing shows that the bars are clickable, apart from the
  cursor. No loading state.

### Item List (`InventoryItemListPanelBuilder.vb`)
- Visual: 45 ad-hoc fonts, 20 raw colours. Category chips, status filter and table with 64/54 px rows. The
  Add/Edit Item dialog (in this file) was recently fixed for clipping and has its scrollbar hidden; its
  fields are not the shared field style.
- UX: validation of the Add/Edit form happens on Save, by modal (15 modal calls). Delete and archive
  confirmation is not danger-styled. Enter does not submit the dialog.

### Stock Level (`InventoryStockLevelPanelBuilder.vb`)
- Visual: tier colours are local (`LowClr 220,170,0` alongside `Theme.Warning`). Stock level is shown as a
  number (owner's decision, Sept 29: no health bar). A badge already says Out, Critical, Low or Normal.
- UX: read-only (keep). No loading state. KPI tier cards act as filters but show no visible pressed or
  selected state beyond a tint.

### Low Stock Alerts (`InventoryLowStockPanelBuilder.vb`)
- Visual: 25 fonts, 12 colours, a "Copy order list" button and 3 Unicode glyph buttons.
- UX: "My Requests" and "New Request" open modals (covered below). Copying the list gives no feedback
  (a toast is needed).

### Stock Adjustment (`InventoryStockAdjustmentPanelBuilder.vb`)
- Visual: 38 ad-hoc fonts; the form and history panel use different field styles. 46 px history rows.
- UX: changes stock (logged), but has no confirmation summary ("12 → 9, −3 Damage") before saving.
  Quantity and reason are validated on Save only. The New Stock path for brand-new items is a distinct flow
  that is not visually separated.

### Put Away (`InventoryPutAwayPanelBuilder.vb`)
- Visual: 28 fonts, 4 PNG loads. The two-phase flow (Receive at the dock, then Put Away to the shelf) is
  explained only in code comments.
- UX: the "shelve now" quantity is not validated against what is at the dock until Save (11 modal calls).
  The flow needs a stepper or status badges ("At dock", "Shelved").

### Transaction History (`InventoryHistoryPanelBuilder.vb`)
- Visual: summary strip and paged table (62/52 px rows). 18 fonts. Fairly clean.
- UX: no loading state on page changes or filter changes. The pager is local to this file, and its style
  differs from the Admin and Procurement pagers.

### Movements (`InventoryMovements.vb`)
- A data module that names and filters movements for History and Reports. It has no UI of its own: 6 raw
  colours for the movement-type tints, which become semantic tokens.

### Reports (`InventoryReportsPanelBuilder.vb`)
- Visual: 4 report types, From/To and Category, an on-screen table (34 px rows, the tightest in the app),
  and PDF and Print buttons.
- UX: generating a report blocks the UI. PDF and Print are styled differently from the other roles' report
  buttons.

---

## Procurement role (`Dashboard/PROCUREMENT/`)

### PROCUREMENT_STAFF shell
- Same as the other shells. Its Stock Level nav carries the low-stock badge. 20 PNG loads.

### Dashboard (`ProcurementDashPanelBuilder.vb`)
- Visual: KPI cards and two list cards (Pending Requests, POs Due Soon). 30 fonts.
- UX: the "Review" link is text-only. Empty lists show nothing.

### Purchase Requests (`ProcurementRequestsPanelBuilder.vb`)
- Visual: search, From/To, Status filter, paged table. Its status colours are local.
- UX: Edit and Remove on own Pending requests; Remove needs danger styling. No loading state.

### Quotations (`ProcurementQuotationsPanelBuilder.vb`)
- Visual: 52 fonts. List and Detail views. The lifecycle (Draft → Sent → Accepted / Rejected / Expired) is
  shown as text, not as badges or a stepper.
- UX: Accept, Reject and Convert are irreversible but not danger-styled. 66 px rows.

### Purchase Orders (`ProcurementPOPanelBuilder.vb`, 3,511 lines — the largest file)
- Visual: 80 ad-hoc fonts and 49 raw colours (most of any file). Three inline views (List, New PO,
  Detail) and an "Add Quote" panel. 11 hand-painted button styles.
- UX: all validation through 32 modal calls ("Please choose a supplier.", "Add at least one line item…").
  Success ("PO created as Draft") is modal. Mark as Ordered and Cancel PO confirm, but in neutral style.
  This is the screen where the request → quotation → PO → receive → delivery → payment flow most needs a
  visible stepper.

### Receive Goods (`ProcurementReceivePanelBuilder.vb`)
- Visual: list, then receive lines with a "qty received now" input. 31 fonts.
- UX: per-line quantity checked on Save only. The attestation (`ReceiveConfirmModal`) has inline errors,
  which is good.

### Delivery Tracking (`ProcurementDeliveryPanelBuilder.vb`)
- Visual: timeline buckets (Overdue, Due Today, This Week, Upcoming); expandable cards; 3 Unicode chevrons.
- UX: read-only. "Go to Receive" is the only action. Overdue needs danger emphasis.

### Suppliers (`ProcurementSuppliersPanelBuilder.vb`)
- Visual: 51 fonts, 25 colours, 17 PNG loads (phone, mail and location icons). List, Form and Detail views.
- UX: the form validates on Save (22 modal calls). Enter does not submit. Deactivation is not
  danger-styled. Logo upload gives no preview feedback until save.

### Payment Records (`ProcurementPaymentsPanelBuilder.vb`)
- Visual: clean paged list (1 raw colour). The PDF/Print pair matches Procurement Reports, not the other
  roles.
- UX: "+ Record Payment" opens `SupplierPaymentModal` (below). No loading state.

### Reports (`ProcurementReportsPanelBuilder.vb`)
- Visual: unified transaction table with Type filter; type colours are local.
- UX: no loading state; large result sets freeze the UI.

---

## Accountant role (`Dashboard/ACCOUNTANT/`)

### ACCOUNTANT_STAFF shell
- Same as the other shells. 13 PNG loads.

### Period selector (`AccountantPeriod.vb`)
- Shared From/To across all six screens (owner's decision). Visually the From/To pickers are native
  `DateTimePicker`s on some screens and `FilterFields` on others. UX: the current period is not
  restated anywhere once you scroll.

### Dashboard (`AccountantDashPanelBuilder.vb`)
- Visual: 31 fonts; KPI cards (revenue, COGS, gross profit…) and charts with local styling.
- UX: no loading state; negative figures need the danger token consistently.

### Income & Expenses (`AccountantIncomePanelBuilder.vb`)
- Visual: tabs (Income / Expenses) and paged lists (PAGE_SIZE 50). Its own pager style.
- UX: row click opens a plain `AppModal.Show` text box with details, where a structured details modal is
  needed. It has an error panel (good).

### Ledger (`AccountantLedgerPanelBuilder.vb`, 1,865 lines)
- Visual: 25 raw colours, 50 px rows, its own pager. Debit and credit columns are not consistently
  right-aligned.
- UX: no loading state; 14 empty-state references, so empty states mostly exist here.

### Payables (`AccountantPayablesPanelBuilder.vb`)
- Visual: STATUS (Paid / Partial / Unpaid) and DELIVERY columns. Badges with local colours.
- UX: a PO number click opens `PoDetailsModal` (good). Recording payment goes through `SupplierPaymentModal`.

### Sales History (`AccountantSalesHistoryPanelBuilder.vb`)
- Visual: a 289 px top region (title, period and three 165 px KPIs) leaves few rows at 768 px.
- UX: read-only. No loading state.

### Reports (`AccountantReportsPanelBuilder.vb`)
- Visual: report cards with 58 px rows and PDF and Print buttons. The signature block is set in Settings.
- UX: generating a report blocks the UI.

---

## Admin role (`Dashboard/ADMIN/`)

### ADMIN_STAFF shell
- Visual: the grouped nav (sections) inside `QuietScrollPanel`, with a "More" cue for short screens. 22 PNG
  loads. Calls `MainContainer.Refresh()` (a repaint) after every screen swap, which adds a visible
  extra paint; the new shell repaints once.

### Dashboard (`AdminDashPanelBuilder.vb`)
- Visual: KPI row (150 px), 30-day area chart, health strip and recent activity. 22 fonts. The chart
  styling is unique to this screen.
- UX: each section loads in its own Try/Catch (good). No skeletons while loading.

### Users (`AdminUserPanelBuilder.vb`, 2,535 lines)
- Visual: 47 fonts and 38 colours. Users table plus New/Edit user dialogs, password-reset requests, and
  4 Unicode glyph buttons.
- UX: 24 modal calls. Validation is post-Save. Deactivate, reset password and issue temp password are
  sensitive but use neutral confirmation. The temporary password shown to the admin needs a copy-to-clipboard
  action with a toast.

### Roles (`AdminRolesPanelBuilder.vb`)
- Read-only reference list (64 px rows). Light work: tokens, table style, badge for "Read-only".

### Categories (`AdminCategoriesPanelBuilder.vb`, plus shared `CategoriesPanelBuilder.vb`)
- Visual: CRUD list with 64/54 px rows. UX: 19 modal calls; uses `AppModal.Prompt` for names (no inline
  validation for duplicates). Delete is not danger-styled.

### Suppliers (`AdminSuppliersPanelBuilder.vb`)
- Read-only oversight, with an "Inactive" badge. Light work: tokens and table.

### Color Formulas (`AdminColorFormulasPanelBuilder.vb`, 1,612 lines)
- Visual: list with swatches (68 px rows), then a form with a component recipe editor.
- UX: 16 modal calls; component rows validate on Save. Delete is not danger-styled.

### Inventory Overview / Sales Overview / Procurement Overview
- Visual: the same frame for all three (title bar, filter bar with `FilterFields`, summary, paged table
  72–76 px / 56 px). These are the most consistent screens today and are the model for the new table style.
- UX: no loading state on filter or page change; Procurement Overview has 3 tabs, each with its own pager.

### Financial Reports (`AdminFinancialReportsPanelBuilder.vb`)
- Visual: roll-up summary with 46 px rows; PDF and Print through `ReportPrinter`.
- UX: generating blocks the UI.

### Store Settings (`AdminStoreSettingsPanelBuilder.vb`)
- Visual: Store Info + Tax card and Payment Methods card. 18 modal calls.
- UX: Save gives a modal; VAT rate and other fields are validated on Save. Removing a payment method is
  blocked while sales reference it (keep), and the message could say what to do next (deactivate instead).

### Activity Log (`AdminActivityLogPanelBuilder.vb`)
- Visual: search, From/To, Action dropdown, paged table (56/46 px). Fairly clean.
- UX: no loading state; action types have no colour coding.

---

## Shared panels (`Dashboard/`)

| Panel | Used by | Findings |
|---|---|---|
| `SettingsPanelBuilder.vb` | all 5 shells | Tabs vary per role (My Account, My Activity, Payment Methods, Signatories, Backup…). 30 fonts. 26 modal calls; Backup/Restore confirmation is not danger-styled; uses WaitCursor and freezes during backup. |
| `AnalyticsPanelBuilder.vb` | Admin dashboard | Chart styling local (7 raw colours). |
| `CategoriesPanelBuilder.vb` | Admin Categories | 5 raw colours. |
| `FilterFields.vb` | Admin overviews | Good custom select and date fields; the model for the new inputs. 2 raw colours, an uncached font per field. |
| `DashboardCards.vb` | **only** `Resources/Dashboard.vb` | Hard-coded demo figures (₱18,750, 32, +5.2%). Unreachable. |
| `MixPanelBuilder`, `PaymentPanelBuilder`, `RecentPanelBuilder`, `TopSellingPanelBuilder` | **only** `Resources/Dashboard.vb` | Unreachable legacy widgets. |
| `FastMovingPanelBuilder.vb` | **nothing** | Dead code. |
| `Resources/Dashboard.vb` | **nothing** opens it | Legacy gradient dashboard form (pre-roles). The startup form is `LogIn`, and no code creates `Dashboard`. |
| `SmoothControls.vb` (`CardTableBody`, `CardFooterPanel`, `QuietScroll*`) | most tables | Good foundation. Raw colours for border and empty text; the empty-state font is created on every paint (GDI churn). |
| `PanelRenderer.vb` | most cards | Good layered shadow; 5 raw colours; radius hard-coded at 14. |

## Modals and popups (`Modules/`)

| Modal | Findings |
|---|---|
| `AppModal` | The base for all messages. Good: Enter = primary, Esc = cancel, rounded card. Missing: danger variant, icon (the accent colour is computed but never drawn), a focus ring on buttons, wrapping of long titles. 11 raw colours. |
| `ChangePasswordModal` | See Auth. |
| `AdminApprovalModal` | Inline errors (good). Needs a danger header (it guards voids). Freezes while verifying. |
| `PurchaseRequestModal` | 24 fonts; product search with basket. Validation by modal (12 calls). |
| `MyRequestsModal` | 74 px rows; status as text. Remove needs danger styling. |
| `RequestReviewModal` | Approve/Reject with a required reason; inline errors (good). Reject needs danger styling. |
| `PoDetailsModal` | Read-only; table alignment inconsistent. |
| `ReceiveConfirmModal` | Attestation; inline errors (good). |
| `SupplierPaymentModal` | 21 fonts; amount and balance validation by modal (12 calls), not inline. |
| `LowStockAlert` | The login notice is a plain `AppModal`. It needs a styled list. |
| `IdleLock` | See Auth. |
| `ReportPrinter` (preview window) | Toolbar and buttons hand-painted (28 fonts). The **printed page** layout (letterhead, signature block) is not in scope for restyling, so printouts stay identical. |
| `ReportExport` | Save dialog plus WaitCursor; freezes while rasterising pages at 200 dpi. |
| `Backup` | Uses AppModal plus WaitCursor; freezes during mysqldump. |
| POS modals | See POS ▸ Payment flow and Opening Cash. |
| `SupplierLogo` | Image picker helper; 1 raw colour. |

## Found outside the scope list (added to scope)
- POS modals: `PaymentPromptModal`, `PaymentMethodModal`, `ChequePromptModal`, `ConfirmSaleModal`,
  `SaleCompleteModal`, `OpeningCashModal`, and the `ReceiptPrinter` preview chrome.
- The Forgot Password dialog inside `LogIn.vb`.
- The Add/Edit Item dialog inside `InventoryItemListPanelBuilder.vb`.
- The New/Edit User and Reset Password dialogs inside `AdminUserPanelBuilder.vb`.
- The POS shift overlay inside `POS_STAFF.vb`.
- `Backup` progress and confirmations, and `SupplierLogo` picker.
- `InventoryMovements.vb` movement-type tints (no UI, but they hold colours).

## Risk notes for the upgrade
1. Async loading (U1) means moving read-only queries off the UI thread. The SQL stays identical, but
   several builders keep `Shared` state that is read during paint, so the loaded results must be applied
   back on the UI thread only. I will apply this to **read-only list and dashboard loads only**. Writes
   (sale, void, receive, payment, adjustment) stay synchronous behind a busy overlay, because their
   transactions and follow-up UI depend on running in order.
2. There are no DataGridViews, so "data table styling" means one shared row and header renderer
   (`UI/TableStyle`) applied to the hand-built tables, not a rewrite into grids.
3. The `.Designer.vb` files hold only the shell nav buttons and containers. The redesign keeps those
   controls and restyles them at `Load`, so the designer still opens.
