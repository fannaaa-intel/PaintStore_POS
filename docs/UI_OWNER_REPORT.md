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
- **Small fixes found along the way:**
  - The "&" was missing from "Income & Expenses" and "Store Information & Tax".
  - On five list pages, the page buttons overlapped the "Page 1 of 1" text.
  - On Color Formulas, the "no formulas yet" message was cut off.
  - In the request review box, both choices looked ticked when remarks were already filled in.
  - On the Inventory, Procurement and Sales Overview lists, the small second line of a row overlapped
    the first line.
  - On the Ledger, the DEBIT, CREDIT and BALANCE headings now sit centred over their columns.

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

## Still to do
- Restyle the last few pop-up windows: the Categories "Merge" picker and two boxes in User Management.
- Restyle the screen that covers the system when it locks after 5 minutes idle.
- Make the Cashier buttons bigger and easier to press: the payment buttons (Cash, Card, E-Wallet,
  Cheque), the action row (Void, Discount, Hold, Retrieve, Reprint), the Returns buttons (Cash, Card
  Reversal, E-Wallet, Cancel, Clear, Print Slip, Process Refund) and the Cash Drawer buttons (Cash In,
  Cash Out, Drop to Safe, Reset Count, Print Count, Close Drawer). They are too thin for daily use at
  the counter.
- Redesign the sign-in screen with a paint theme (brushes, paint strokes and colour swatches) so it
  feels like a paint store. The logo box on the left is also showing as a blank white square.
- Run a full check on the store laptop using the checklist (docs/UI_QA_CHECKLIST.md).

## What to check
Please go through docs/UI_QA_CHECKLIST.md on the store laptop and note anything that looks wrong or
is hard to read. Every change can be undone, because the old version is kept.
