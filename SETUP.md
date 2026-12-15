# PaintStore POS — Setup Guide

The store runs as **one server laptop + client laptops** on the same Wi-Fi.
The server laptop keeps the database (XAMPP MySQL); every laptop, the server
too, connects to it at `192.168.137.1` with the account `pos_user`. That
address is in `App.config`, so the same file works on every laptop.

| | |
|---|---|
| [**A. First time on the SERVER laptop**](#a-first-time-on-the-server-laptop) | Once, on the one laptop that keeps the data |
| [**D. Network: server and client laptops**](#d-network-server-and-client-laptops) | Once on the server, then once per client laptop |
| [**B. Working on your own laptop**](#b-working-on-your-own-laptop) | Every time you finish a change |
| [**C. Updating someone else's laptop**](#c-updating-someone-elses-laptop) | When they want your changes |

---

# A. First time on the SERVER laptop

Four steps, once. Client laptops skip this and follow
[D2](#d2-client-laptop-setup) instead.

## 1. Install XAMPP and start MySQL

Install XAMPP, open the **XAMPP Control Panel**, press **Start** next to MySQL.

> **Use XAMPP's MySQL.** If MySQL Server 8.0 is also on the machine, do not use
> it for this project. Running this project's SQL through the MySQL 8.0 client
> against XAMPP's MariaDB corrupts tables and needs a manual rebuild to recover.

## 2. Get the code

Open a terminal in a short folder such as `C:\Users\<name>\source\repos` and run:

```
git clone -c core.longpaths=true https://github.com/fannaaa-intel/PaintStore_POS.git
```

> Some files inside `packages\` have long names. Without `core.longpaths=true`,
> cloning into a deeply nested folder fails with **"Filename too long"**. Keep
> the folder you clone into short (under about 120 characters) either way.

## 3. Import the database

One import. Open <http://localhost/phpmyadmin>, **Import** tab, **Choose File**,
pick this file, then press **Import**:

`Database\` > the folder marked **LATEST** > **`NEW_LAPTOP_paint_store_pos_empty.sql`**

It creates the database itself, already up to date, so there is nothing to
create or run before or after it.

## 4. Email sender (mail.config)

Password-change codes and "account created" notices are sent from the store's
Gmail. The sender lives in `mail.config` next to `PaintStore_POS.exe`. It holds
a Google App Password, so **git does not carry it**:

1. Copy `mail.config.example` to `mail.config`.
2. Fill in the Gmail address and its **App Password**
   (myaccount.google.com/apppasswords, needs 2-Step Verification on). This is not
   the normal Gmail password.

Without it the app still runs, but password changes that need a code will
report that email is not set up.

## 5. Run it

Open `PaintStore_POS.sln` in Visual Studio 2022 → press **F5**.

Sign in with the same app accounts as the original machine — those came across
in the import. The empty starter has one account, `admin`; create the others in
**User Management**. Add your categories before adding products.

> The app connects to `192.168.137.1` with `pos_user`, so finish
> [D1](#d1-server-laptop-setup) before pressing F5.

---

# D. Network: server and client laptops

## D1. Server laptop setup

Do section A first (XAMPP, code, database import). Then:

### 1. Create the app's database account

phpMyAdmin (<http://localhost/phpmyadmin>) > **SQL** tab > paste > **Go**:

```sql
CREATE USER IF NOT EXISTS 'pos_user'@'%'         IDENTIFIED BY '12345';
CREATE USER IF NOT EXISTS 'pos_user'@'localhost' IDENTIFIED BY '12345';
GRANT ALL PRIVILEGES ON paint_store_pos.* TO 'pos_user'@'%';
GRANT ALL PRIVILEGES ON paint_store_pos.* TO 'pos_user'@'localhost';
FLUSH PRIVILEGES;
```

`'%'` is for the client laptops. `'localhost'` lets the server laptop
itself sign in, whichever way it connects. The account can only touch
`paint_store_pos`; `root` stays for phpMyAdmin.

### 2. Let MySQL accept connections from other laptops

XAMPP Control Panel > MySQL row > **Config** > **my.ini**. Under `[mysqld]`, set
these two lines (add them if they are missing, and remove any `#` in front of a
`bind-address` line):

```ini
bind-address=0.0.0.0
max_allowed_packet=16M
```

Save, then **Stop** and **Start** MySQL. `max_allowed_packet` is not strictly
needed (the app keeps every picture under 400 KB, below XAMPP's 1M), but it
gives backups and restores room.

### 3. Open port 3306 in Windows Firewall

PowerShell **as Administrator**:

```powershell
New-NetFirewallRule -DisplayName "PaintStore MySQL 3306" -Direction Inbound -Protocol TCP -LocalPort 3306 -Action Allow -Profile Any
```

(Or: Windows Defender Firewall > Advanced settings > Inbound Rules > New Rule >
Port > TCP 3306 > Allow > all profiles.)

### 4. Turn on Windows Mobile Hotspot

Settings > Network & internet > **Mobile hotspot** > set a network name and
password > **On**. Windows always gives the server laptop `192.168.137.1` on
its own hotspot. That is the address in `App.config`.

- Turn **Power saving** off on the same page. Otherwise Windows switches the
  hotspot off when no laptop is connected, and **the server laptop's own app
  stops connecting too**, because it also uses `192.168.137.1`.
- If Windows will not turn the hotspot on, connect the server laptop to some
  network first (Wi-Fi, cable or a phone). It shares a connection, and refuses
  when there is none.

### 5. Backups

Back up from the server laptop: **Settings > Database Backup**. Client
laptops have no XAMPP, so there the app says *"Backups can only be made on
the server laptop."*

## D2. Client laptop setup

No XAMPP, no database import, no MySQL.

1. Connect to the server laptop's hotspot (the network name from D1.4).
2. Get the code, as in [A.2](#2-get-the-code):
   ```
   git clone -c core.longpaths=true https://github.com/fannaaa-intel/PaintStore_POS.git
   ```
3. Optional: copy `mail.config` from the server laptop (see [A.4](#4-email-sender-mailconfig)),
   so password-change codes can be sent from this laptop too.
4. Open `PaintStore_POS.sln` in Visual Studio 2022 and press **F5**.

Sign in with the same accounts as on the server: it is the same database.
Product photos and supplier logos come from the database too. Each one is
downloaded the first time it is shown and kept in `ProductImages\` /
`SupplierImages\` on that laptop.

**Check the connection** (PowerShell on the client):

```powershell
Test-NetConnection 192.168.137.1 -Port 3306
```

`TcpTestSucceeded : True` means the network, firewall and MySQL are all fine.
`False` means: is the server laptop on, is its hotspot on (D1.4), is MySQL
started, and is the firewall rule there (D1.3)?

## Pictures added before Dec 15 2026

Pictures used to be files on the laptop that added them. After
`UPDATE_migrations.sql` (section 31) has run on the server, start the app on
each laptop that has pictures in `ProductImages\` / `SupplierImages\`
(usually the server) and leave it on the log-in screen for a few seconds. It
uploads them to the database by itself, and from then on every laptop shows them.

---

# B. Working on your own laptop

After finishing a change:

```
git add -A
git commit -m "what you changed"
git push origin main
```

---

# C. Updating someone else's laptop

```
git pull
```

Then open `PaintStore_POS.sln` in Visual Studio → **Build → Rebuild Solution**
(or **F5**). Git does not carry `PaintStore_POS.exe`; every laptop builds its
own, so a pull never conflicts with the exe that laptop built last time.

> **Laptops last updated before Oct 21 2026** still have the old tracked exe.
> The first pull after that date needs one extra line first:
>
> ```
> git checkout -- PaintStore_POS.exe PaintStore_POS.pdb PaintStore_POS.xml
> git pull
> ```
>
> The pull then removes the old exe — rebuild in Visual Studio to make the new one.

> **Laptops last updated before Oct 30 2026:** the first pull after that date
> removes `PaintStore_POS.exe.config` (git no longer carries it). The program
> will not start until you **Rebuild** in Visual Studio, which makes a fresh one
> from `App.config`.

## If your change touched the database

`git pull` brings **code**. It does not change the shape of the database. So
if you added a column or a table, run this **once, on the server laptop**
(client laptops have no database of their own):

> phpMyAdmin, **Import** tab, choose **`UPDATE_migrations.sql`** from the `Database\` folder marked **LATEST**, press **Import**

Safe to run any number of times: every statement is written `IF NOT EXISTS`, so
anything already applied is skipped and existing data is never touched.

| You changed | They run |
|---|---|
| Only VB code — screens, logic, colours | `git pull` |
| Anything in `UPDATE_migrations.sql` | `git pull` **+ `UPDATE_migrations.sql`** |

When in doubt, have them run `UPDATE_migrations.sql`. It is harmless.

---

# What git does and does not carry

| | Travels with git? |
|---|---|
| Your code — new screens, fixes, buttons | ✅ yes |
| `PaintStore_POS.exe` and `.exe.config` — the built program | ❌ no, rebuild in Visual Studio after each pull |
| The data — sales, products, stock counts, pictures | ❌ no, it lives in the server laptop's database |
| Database shape — new columns and tables | ❌ no, that is what `UPDATE_migrations.sql` is for |
| `mail.config` — the Gmail App Password | ❌ no, copy it by hand (see A.4) |
| `Backups\` — database backups | ❌ no, copy them to a USB drive yourself |

All laptops share the server laptop's live data, because `App.config` points
every one of them at `192.168.137.1`. **Working away from the store** (no server
laptop): set `server=localhost;uid=root;pwd=;` in your own `App.config`, and do
not commit that change.

---

# 🚨 Never import a full database export onto a working machine

`NEW_LAPTOP_paint_store_pos_empty.sql` (and every file in the DEMO and OLD folders)
drops and recreates each table. Importing it **erases everything** and
replaces it with the exported data — real sales included.

| File | When to use it |
|---|---|
| `NEW_LAPTOP_paint_store_pos_empty.sql` | **First install only**, on an empty machine |
| `UPDATE_migrations.sql` | Every update that changes the database shape |

---

# Troubleshooting

**`git pull` says "Your local changes to the following files would be overwritten"**
Someone edited a file on that laptop, usually `App.config` (e.g. a MySQL
password). Keep the edit and still get the update:

```
git stash
git pull
git stash pop
```

If `git stash pop` reports a conflict in `App.config`, open it, keep both the
new lines from the update and the laptop's own password/server, then save.

**"Could not reach the database"**
On the server laptop: MySQL is not started in the XAMPP Control Panel, or the
Mobile Hotspot is off (D1.4). On a client laptop: the server laptop is off or
asleep, its hotspot is off, or this laptop is on a different Wi-Fi. Check with
`Test-NetConnection 192.168.137.1 -Port 3306` (D2).

**"The database refused the app's login"**
`pos_user` is missing or has another password: run the SQL in D1.1 on the server.

**Product photos or supplier logos are blank on a client laptop**
The laptop that added them has not uploaded them yet. See
[Pictures added before Dec 15 2026](#pictures-added-before-dec-15-2026).

**"Unknown database 'paint_store_pos'"**
The import in step 3 did not run.

**"Database Update Needed" at the log-in screen, or "Unknown column ..." right after an update**
The code was pulled but the schema was not — run `UPDATE_migrations.sql`. The log-in
warning names the sections that are missing.

**XAMPP's MySQL will not start (port 3306 in use)**
MySQL Server 8.0 is installed as a Windows service and took the port. Open
`services.msc`, stop **MySQL80** and set its Startup type to **Manual**.

**"Unexpected Error" message**
The app caught an error and kept running. The details are in
`%LOCALAPPDATA%\PaintStore_POS\Logs\errors-<year>-<month>.log` — send that file
to the developer.

**"#1932 — Table doesn't exist in engine"**
A table's metadata was written by the wrong MySQL client. The data file is
usually intact; recovery needs a `DISCARD` / `IMPORT TABLESPACE` rebuild. The
header of `UPDATE_migrations.sql` explains the cause and how to avoid it.

---

# Files in this repo

| File | What it is |
|---|---|
| `NEW_LAPTOP_paint_store_pos_empty.sql` | Empty starter database: all tables up to section 31, the roles, payment methods and the admin log-in. First install only. |
| `UPDATE_migrations.sql` | Schema changes only. Safe to re-run; use for updates. |
| `Database\` folders marked DEMO / OLD | Demo copy and earlier exports. Not for normal installs. |
| `Database\README.md` | Which database file to import, and restore steps. |
| `Tests\run-tests.cmd` | Runs the 47 sale-math tests (VAT, discounts, change). |
