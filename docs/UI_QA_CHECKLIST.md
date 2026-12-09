# UI QA checklist

Run this on the store laptop (1366×768) after installing the ui-modernization build.
Tick each line. If something fails, write down the screen and what you saw.

## Everywhere
- [ ] Sign in works for each role: Admin, Cashier, Inventory, Accountant, Procurement.
- [ ] Sign-in: the paint strokes paint in on opening, the text over them is easy to read, and the logo box shows the teal brush tile.
- [ ] Sign-in: several wrong passwords in a row still lock the account out with the same message as before.
- [ ] The sidebar opens every page in the role's menu, and the active page is highlighted.
- [ ] Nothing is cut off at 1366×768: titles, buttons, the last table row, and the pager.
- [ ] Titles with "&" show the "&" (for example, Income & Expenses and Store Information & Tax).
- [ ] Lists with no data show an icon and a short message, not a blank area.
- [ ] Pager: the ‹ and › buttons sit on either side of "Page X of Y" and don't overlap it.
- [ ] Settings opens from every role and saves.
- [ ] The idle lock appears after 5 minutes and unlocks with the password. It shows the store name, time and date; Admin sign-out still works.

## POS (Cashier)
- [ ] Keys: F2 Discount, F3 Search, F4 Hold, F5 Retrieve, F6 or F8 Void, F7 Reprint, F9 Pay.
- [ ] The payment and action buttons on the sale screen, Returns and Cash Drawer are easy to hit, and nothing is cut off at 1366×768 (cart Total, last product row, Refund Summary total, Over / short).
- [ ] Each payment type completes a sale: cash (with change), card, GCash, cheque.
- [ ] The receipt prints the same as before, including the barcode.
- [ ] A void asks for Admin approval. The dialog has a red lock header. A wrong password shows a message under the fields.
- [ ] Cash Drawer: opening count, cash in/out and closing all record.

## Inventory
- [ ] New Stock, Adjust and Restock Level all save.
- [ ] The low-stock badge and the login notice match the Stock Level page.
- [ ] Reports preview, print and save as PDF.

## Procurement
- [ ] Purchase Requests: create, approve (Admin) and reject with a reason.
- [ ] Purchase Orders, Receive Goods (per-item defects), Payments (part payment) and Quotations all work.
- [ ] Request Review: the Reject button is red, and pressing Enter does not approve the request.

## Accountant
- [ ] Dashboard, Income & Expenses, Ledger, Payables, Sales History and Reports load for a From/To range.
- [ ] The KPI cards count up to the same figures the tables add up to.
- [ ] Ledger: clicking a KPI tile filters the journal.
- [ ] Payables: Mark Paid works; the Paid/Unpaid tabs update their counts.
- [ ] Reports: the PDF and Print output is unchanged (letterhead and signatories).
- [ ] Report preview: the new preview window prints exactly the same page as before.

## Admin
- [ ] User Management: add, edit, disable and reset a password. The Add user, Edit user and Reset password boxes show their messages under the fields as before.
- [ ] Categories (merge, rename, remove), Color Formulas, Suppliers and Store Settings all save. The Merge box lists every other category.
- [ ] The Sales, Inventory and Procurement Overviews filter, page and search.
- [ ] Admin Dashboard: the Low stock, Pending POs and Requests to approve tiles open their page when clicked. (Open shifts is not clickable.)
- [ ] Activity Log shows today's actions, and the Action filter works.
- [ ] Backup and restore from Settings still work.
- [ ] Settings: restoring a backup (Database Backup) and Delete Forever (Recycle Bin) show the red confirm box before doing anything.
