# PaintStore POS - Database

| File | What it is |
|------|-----------|
| `paint_store_pos_empty.sql` | **Main copy: fresh start (Dec 13 2026).** All 33 tables, `migrations.sql` up to section 30. No products, categories, suppliers or sales. Holds only what the app cannot run without: the 5 roles, 3 payment methods, the store settings row and the `admin` log-in. Creates the database itself. |
| `paint_store_pos_clean.sql` | Demo copy (Dec 2026). Clean demo system: full schema (33 tables, every section of `migrations.sql` up to 29 applied) with only the product catalog and one log-in per role. No sales, returns, POs, shifts or logs. Creates the database itself. |
| `reset_to_demo.sql` | Turns an **existing** database into the same clean demo system (see below). Safe to run more than once. |
| `migrations.sql` | Schema updates. Safe to run more than once. The app's log-in warning points here. |
| `paint_store_pos_2026-12-08.sql` | Previous main copy, **with test data** (test sales, returns, a PO, shifts, logs, test suppliers and accounts). Reference only. |
| `old/` | Earlier dumps, kept for reference only. **They hold the old test data too.** Newest is `paint_store_pos_2026-11-26_082209.sql`. |

Day-to-day backups made with **Settings > Back Up** in the app are saved to `../Backups/` (not tracked in git).

## Restore (XAMPP)

Use the **XAMPP** client only: `C:\xampp\mysql\bin\mysql.exe`. Do not use the MySQL Server 8.0 client against this database (see the note at the top of `migrations.sql`).

1. Start **MySQL** in the XAMPP Control Panel. If the MySQL80 Windows service is running, stop it first, because it also uses port 3306.
2. Run from the project folder (Command Prompt):

   ```
   C:\xampp\mysql\bin\mysql.exe -u root --default-character-set=utf8mb4 < Database\paint_store_pos_empty.sql
   C:\xampp\mysql\bin\mysql.exe -u root paint_store_pos < Database\migrations.sql
   ```

   Or in phpMyAdmin: **Import** tab > choose `Database\paint_store_pos_empty.sql` > **Go**.

For the demo products and one log-in per role, use `paint_store_pos_clean.sql` in the first command instead.

**Warning:** this replaces the existing `paint_store_pos` database. Back it up first if it holds data you want to keep.

### Restoring an app backup from `Backups\` or `old\`

Those files do not create the database, so create it first:

```
C:\xampp\mysql\bin\mysql.exe -u root -e "CREATE DATABASE IF NOT EXISTS paint_store_pos CHARACTER SET utf8mb4 COLLATE utf8mb4_general_ci"
C:\xampp\mysql\bin\mysql.exe -u root --default-character-set=utf8mb4 paint_store_pos < Backups\<file>.sql
C:\xampp\mysql\bin\mysql.exe -u root paint_store_pos < Database\migrations.sql
```

## Clean demo system

### What it contains

| Kept | |
|------|--|
| `products` | the catalog, with `stock_qty` as it was, so a cashier can sell |
| `categories` | the product categories |
| `suppliers` | only suppliers a product points to (none at the moment) |
| `roles`, `payment_methods`, `store_settings` | as they were |
| `users` | one log-in per role (below) |
| `stock_movements` | one **Opening stock** movement per product, for its current stock. Inventory needs it: a product with no movement at all counts as never stocked. |

Everything else is empty, with AUTO_INCREMENT back to 1: sales, returns, shifts, cash counts and movements, purchase requests and orders, quotations, receipts and supplier payments, ledger exclusions, the recycle bin (`archive`), activity logs, and password / payment-method requests.

### Demo log-ins (one per role)

| Role | Username |
|------|----------|
| Admin | `admin` |
| Cashier | `cashier` |
| Inventory | `inventory` |
| Accountant | `accountant` |
| Procurement | `procurement` |

Passwords are unchanged from the test system.

### Resetting an existing database (`reset_to_demo.sql`)

Use this to clean a database that is already in use, instead of re-importing. **It deletes every sale, return, purchase order, shift and log entry for good, so back up first** (Settings > Back Up in the app).

```
C:\xampp\mysql\bin\mysql.exe -u root paint_store_pos < Database\migrations.sql
C:\xampp\mysql\bin\mysql.exe -u root paint_store_pos < Database\reset_to_demo.sql
```

Or in phpMyAdmin: select `paint_store_pos` > **Import** > `Database\reset_to_demo.sql` > **Go**.

For each role it keeps the lowest-numbered account that is active and Approved, and deletes the other accounts. It ends by listing what is left and the accounts kept.
