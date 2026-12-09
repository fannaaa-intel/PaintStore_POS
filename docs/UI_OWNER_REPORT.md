# Rainbow Paint Center POS: new look (December 2026)

## What changed
The whole system has a cleaner, modern look. Only the appearance changed. Sales, stock, money figures,
permissions and printed receipts and reports work exactly as before.

- **One consistent style on every screen.** Every screen uses the same green buttons, cards and table
  headers.
- **Summary cards** with an icon at the top of most pages. The figures count up when the page loads,
  so it is clear the numbers are live.
- **Clear empty pages.** When a list has nothing in it, the page shows an icon and a short message
  instead of a blank area.
- **Cashier keys stay the same** (F2 to F9), and F8 is a second Void key. The key names are shown on the
  buttons.
- **The void approval box** has a red lock header so it is clearly a security step. The Approve button
  waits while the Admin's password is checked.
- **Pop-up windows match the rest of the system.** Purchase requests, request review, receiving,
  supplier payments, purchase order details, the low-stock notice at sign-in and the report preview
  window all use the same header, fields and buttons. Buttons that refuse or remove something
  (Reject, Remove) are red so they are not pressed by mistake.
- **Settings uses the same buttons as everywhere else.** Restore, Delete Forever, Reject and Request
  Removal are red. Before a restore or a permanent delete, a red confirm box now asks first, instead of
  a plain Yes/No box.
- **Summary tiles on the Admin Dashboard, Financial Reports and Procurement Overview.** On the Admin
  Dashboard, the Low stock, Pending POs and Requests to approve tiles open the matching page when
  clicked.
- **Bigger Cashier buttons.** On the sale screen, Returns and the Cash Drawer, the payment buttons (Cash,
  Card, E-Wallet, Cheque; Cash, Card Reversal, E-Wallet; Cash In, Cash Out, Drop to Safe) are about a
  third taller, and the action buttons (Void, Discount, Hold, Retrieve, Reprint; Cancel, Clear, Print Slip,
  Process Refund; Reset Count, Print Count, Close Drawer) are half again as tall, with bigger text and
  bigger key names (F2, F9...). The keys work the same. The cart total and the product list still
  fit on the 1366×768 screen.
- **A paint-store sign-in screen.** The left side now shows three brush strokes in teal, yellow and coral,
  with a paint brush at the end of the top stroke and a small fan of paint colour cards. When the screen
  opens, the strokes "paint in" one after another. Soft, faded strokes also sit on the page around the
  sign-in box and in the corner of the white side. The logo box, which showed as a blank white square, is
  now a teal tile with a white brush. Signing in works exactly as before.
- **The last pop-up windows match the rest.** The Categories "Merge" box and the Add user, Edit user and
  Reset password boxes in User Management have the same header, fields and buttons as the other pop-ups.
- **The lock screen** (after 5 minutes idle) shows the store name, the time and the date, with the same
  paint strokes as the sign-in screen behind the unlock box.
- **Small fixes found along the way:**
  - The "&" was missing from "Income & Expenses" and "Store Information & Tax".
  - On five list pages, the page buttons overlapped the "Page 1 of 1" text.
  - On Color Formulas, the "no formulas yet" message was cut off.
  - In the request review box, both choices looked ticked when remarks were already filled in.
  - On the Inventory, Procurement and Sales Overview lists, the small second line of a row overlapped
    the first line.
  - On the Ledger, the DEBIT, CREDIT and BALANCE headings now sit centred over their columns.
  - On the Returns and Cash Drawer screens, the bottom row of buttons was squeezed thinner than
    elsewhere. It is now the same height as on the sale screen.

## Screens updated
- Sign-in
- Cashier (POS)
- Inventory
- Procurement
- Accountant
- Admin
- The void approval box
- Pop-up windows (purchase requests, request review, receiving, supplier payments, purchase order
  details, low-stock notice, report preview)
- Settings
- Summary tiles on the Admin Dashboard, Financial Reports and Procurement Overview
- Cashier buttons (sale screen, Returns, Cash Drawer)
- Categories "Merge" box, and the Add user, Edit user and Reset password boxes
- The lock screen

## Still to do
- Run a full check on the store laptop using the checklist (docs/UI_QA_CHECKLIST.md).

## What to check
Please go through docs/UI_QA_CHECKLIST.md on the store laptop and note anything that looks wrong or
is hard to read. Every change can be undone, because the old version is kept.
