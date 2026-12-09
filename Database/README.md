# PaintStore POS - Database

| File | What it is |
|------|-----------|
| `paint_store_pos_2026-12-08.sql` | **Main copy.** Full dump of `paint_store_pos` (all 31 tables, all migrations applied). Creates the database itself. Taken 2026-12-08 after restoring from the 2026-11-26 backup. |
| `migrations.sql` | Schema updates. Safe to run more than once. The app's log-in warning points here. |
| `old/` | Earlier dumps, kept for reference only. Newest is `paint_store_pos_2026-11-26_082209.sql`. |

Day-to-day backups made with **Settings > Back Up** in the app are saved to `../Backups/` (not tracked in git).

## Restore (XAMPP)

Use the **XAMPP** client only: `C:\xampp\mysql\bin\mysql.exe`. Do not use the MySQL Server 8.0 client against this database (see the note at the top of `migrations.sql`).

1. Start **MySQL** in the XAMPP Control Panel. If the MySQL80 Windows service is running, stop it first, because it also uses port 3306.
2. Run from the project folder (Command Prompt):

   ```
   C:\xampp\mysql\bin\mysql.exe -u root --default-character-set=utf8mb4 < Database\paint_store_pos_2026-12-08.sql
   C:\xampp\mysql\bin\mysql.exe -u root paint_store_pos < Database\migrations.sql
   ```

   Or in phpMyAdmin: **Import** tab > choose `Database\paint_store_pos_2026-12-08.sql` > **Go**.

**Warning:** this replaces the existing `paint_store_pos` database. Back it up first if it holds data you want to keep.

### Restoring an app backup from `Backups\` or `old\`

Those files do not create the database, so create it first:

```
C:\xampp\mysql\bin\mysql.exe -u root -e "CREATE DATABASE IF NOT EXISTS paint_store_pos CHARACTER SET utf8mb4 COLLATE utf8mb4_general_ci"
C:\xampp\mysql\bin\mysql.exe -u root --default-character-set=utf8mb4 paint_store_pos < Backups\<file>.sql
C:\xampp\mysql\bin\mysql.exe -u root paint_store_pos < Database\migrations.sql
```
