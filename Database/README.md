# PaintStore POS - Database

## Which file do I import?

**Only on the server laptop.** Client laptops connect to the server's database
and import nothing (see `SETUP.md`, section D).

Open the folder marked **LATEST**. It has two files. Import **one** of them:

| This laptop... | Import this file | What happens to the data |
|---|---|---|
| has **never** had the system | `NEW_LAPTOP_paint_store_pos_empty.sql` | Creates an empty database with the `admin` log-in |
| **already** has the system | `UPDATE_migrations.sql` | Everything is kept; only missing tables and columns are added |

**Never import the NEW_LAPTOP file on a laptop that is already in use. It erases its sales and products.**

How: open <http://localhost/phpmyadmin> > **Import** tab > **Choose File** > **Import** at the bottom. There is no need to click a database first.

## The folders

Each folder starts with its date (year-month-day), so the newest is at the bottom when sorted by name.

| Folder | What it is |
|---|---|
| `2026-12-15_LATEST` | **Use this one.** (Adds section 31: pictures shared by every laptop.) |
| `2026-12-11_DEMO` | Demo copy: the product catalog and one log-in per role, no sales. `reset_to_demo.sql` turns an existing database into the same thing. See below. |
| `2026-12-08_OLD`, `2026-11-26_OLD`, `2026-09-11_OLD`, `2026-09-04_OLD` | Old copies **with test data**. Do not import; kept for reference only. |

**For the developer:** when the database changes, add a section to `UPDATE_migrations.sql`, make the NEW_LAPTOP file again, and rename the LATEST folder to the new date. Only one folder is ever marked LATEST.

Day-to-day backups made with **Settings > Back Up** in the app are saved to `../Backups/` (not tracked in git).

## If phpMyAdmin shows an error

| Message | Meaning |
|---|---|
| `Fatal error: Uncaught TypeError ... addRecentTable(): Argument #1 ($db)` | The `migrations.sql` from before Dec 14 2026 set off a phpMyAdmin bug. The update itself had run. Import the LATEST `UPDATE_migrations.sql` to be sure; it is safe to repeat. |
| `#1049 - Unknown database 'paint_store_pos'` | This is a new laptop. Import the NEW_LAPTOP file instead. |
| `#1046 - No database selected` | An old file was used. Use the LATEST folder. |

## Command line instead of phpMyAdmin

Use the **XAMPP** client only: `C:\xampp\mysql\bin\mysql.exe`. Do not use the MySQL Server 8.0 client against this database (see the note at the top of `UPDATE_migrations.sql`).

1. Start **MySQL** in the XAMPP Control Panel. If the MySQL80 Windows service is running, stop it first, because it also uses port 3306.
2. In Command Prompt, from inside the LATEST folder, run one of these:

   ```
   C:\xampp\mysql\bin\mysql.exe -u root --default-character-set=utf8mb4 < NEW_LAPTOP_paint_store_pos_empty.sql
   C:\xampp\mysql\bin\mysql.exe -u root < UPDATE_migrations.sql
   ```

### Restoring an app backup from `Backups\`

Those files do not create the database, so create it first. **This replaces the data in `paint_store_pos`.**

```
C:\xampp\mysql\bin\mysql.exe -u root -e "CREATE DATABASE IF NOT EXISTS paint_store_pos CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci"
C:\xampp\mysql\bin\mysql.exe -u root --default-character-set=utf8mb4 paint_store_pos < Backups\<file>.sql
```

Then import `UPDATE_migrations.sql` from the LATEST folder.

## Clean demo system

To install it on a new laptop, import `2026-12-11_DEMO\paint_store_pos_clean.sql`, then `UPDATE_migrations.sql` from the LATEST folder. **It replaces the existing `paint_store_pos` database.**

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

In phpMyAdmin, import `UPDATE_migrations.sql` from the LATEST folder. Then click `paint_store_pos` on the left > **Import** > `2026-12-11_DEMO\reset_to_demo.sql` > **Import**.

For each role it keeps the lowest-numbered account that is active and Approved, and deletes the other accounts. It ends by listing what is left and the accounts kept.
