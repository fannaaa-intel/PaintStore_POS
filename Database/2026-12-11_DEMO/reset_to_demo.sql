-- =============================================================================
--  reset_to_demo.sql  -  turn an existing paint_store_pos database into a
--                        clean demo system (Dec 2026)
--
--  Run AFTER UPDATE_migrations.sql (in the LATEST folder), on the database the
--  app uses. From inside this file's folder:
--
--      C:\xampp\mysql\bin\mysql.exe -u root paint_store_pos < reset_to_demo.sql
--
--  (or phpMyAdmin > paint_store_pos > Import). BACK UP FIRST: every sale,
--  return, purchase order, shift and log entry is deleted for good.
--
--  KEPT
--    products          as they are, stock_qty included, so items can be sold
--    categories        products reference them
--    suppliers         only those a product points to (products.supplier_id);
--                      a supplier_id pointing nowhere is set to NULL
--    roles, payment_methods, store_settings
--    color_formulas /
--    formula_components  left untouched (catalog data, not transactions)
--    users             ONE account per role, so every module can be logged
--                      into: the lowest user_id that is active and Approved
--                      (else the lowest user_id). Password hashes untouched.
--
--  EMPTIED (AUTO_INCREMENT back to 1)
--    every transaction / history table - see the list below.
--
--  OPENING STOCK
--    stock_movements is emptied, then each product with stock gets ONE
--    "Opening stock" movement (Initial / newitem) for its current stock_qty.
--    Inventory needs it: a product with no movement at all is treated as
--    never stocked (Stock Adjustment would offer "New Stock" for an item that
--    already has stock), and Transaction History would start blank.
--
--  Safe to run more than once. Tables a migration has not created yet are
--  skipped.
-- =============================================================================

SET @OLD_FOREIGN_KEY_CHECKS := @@FOREIGN_KEY_CHECKS;
SET FOREIGN_KEY_CHECKS = 0;

DROP PROCEDURE IF EXISTS zz_reset_truncate;
DELIMITER $$
CREATE PROCEDURE zz_reset_truncate(IN tbl VARCHAR(64))
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.tables
                WHERE table_schema = DATABASE() AND table_name = tbl) THEN
        -- Here and not only at the top: phpMyAdmin turns the checks back on
        -- between statements, and the TRUNCATE then fails with #1701.
        SET FOREIGN_KEY_CHECKS = 0;
        SET @zz_sql := CONCAT('TRUNCATE TABLE `', tbl, '`');
        PREPARE zz_stmt FROM @zz_sql;
        EXECUTE zz_stmt;
        DEALLOCATE PREPARE zz_stmt;
    END IF;
END$$
DELIMITER ;

-- ── 1. Transactions and history: empty, AUTO_INCREMENT = 1 ─────────────────
--      Children before parents (FK checks are off anyway).
CALL zz_reset_truncate('ledger_exclusions');
CALL zz_reset_truncate('return_items');
CALL zz_reset_truncate('returns');
CALL zz_reset_truncate('sale_items');
CALL zz_reset_truncate('sales');
CALL zz_reset_truncate('cash_counts');
CALL zz_reset_truncate('cash_movements');
CALL zz_reset_truncate('shifts');
CALL zz_reset_truncate('supplier_payments');
CALL zz_reset_truncate('goods_receipt_issues');
CALL zz_reset_truncate('goods_receipts');
CALL zz_reset_truncate('po_items');
CALL zz_reset_truncate('purchase_orders');
CALL zz_reset_truncate('quotation_items');
CALL zz_reset_truncate('quotations');
CALL zz_reset_truncate('pr_source_requests');
CALL zz_reset_truncate('purchase_request_items');
CALL zz_reset_truncate('purchase_requests');
CALL zz_reset_truncate('stock_movements');
CALL zz_reset_truncate('payment_method_requests');
CALL zz_reset_truncate('password_otp');
CALL zz_reset_truncate('password_reset_requests');
CALL zz_reset_truncate('archive');
CALL zz_reset_truncate('activity_logs');

DROP PROCEDURE IF EXISTS zz_reset_truncate;

-- ── 2. Users: one account per role ─────────────────────────────────────────
DROP TEMPORARY TABLE IF EXISTS zz_keep_users;
CREATE TEMPORARY TABLE zz_keep_users AS
    SELECT role_id,
           COALESCE(MIN(CASE WHEN is_active = 1 AND status = 'Approved' THEN user_id END),
                    MIN(user_id)) AS user_id
      FROM users
     GROUP BY role_id;

DELETE FROM users WHERE user_id NOT IN (SELECT user_id FROM zz_keep_users);

-- Approval notes that pointed at a deleted account (no FK, but keep it tidy).
UPDATE users SET reviewed_by = NULL
 WHERE reviewed_by IS NOT NULL
   AND reviewed_by NOT IN (SELECT user_id FROM zz_keep_users);

-- A formula's author may have been deleted (the FK would have nulled it).
UPDATE color_formulas SET created_by = NULL
 WHERE created_by IS NOT NULL
   AND created_by NOT IN (SELECT user_id FROM zz_keep_users);

DROP TEMPORARY TABLE IF EXISTS zz_keep_users;

-- ── 3. Suppliers: only those a product points to ──────────────────────────
UPDATE products p
   LEFT JOIN suppliers s ON s.supplier_id = p.supplier_id
   SET p.supplier_id = NULL
 WHERE p.supplier_id IS NOT NULL AND s.supplier_id IS NULL;

DELETE FROM suppliers
 WHERE supplier_id NOT IN (SELECT supplier_id FROM (
           SELECT DISTINCT supplier_id FROM products WHERE supplier_id IS NOT NULL) AS used);

-- ── 4. Opening stock: one movement per product that has stock ─────────────
INSERT INTO stock_movements (product_id, user_id, movement_type, qty_change,
                             reference_type, reference_id, note, created_at)
SELECT p.product_id,
       (SELECT MIN(u.user_id) FROM users u JOIN roles r ON r.role_id = u.role_id
         WHERE r.role_name = 'Admin'),
       'Initial', p.stock_qty, 'newitem', NULL, 'Opening stock', NOW()
  FROM products p
 WHERE p.stock_qty > 0
 ORDER BY p.product_id;

SET FOREIGN_KEY_CHECKS = @OLD_FOREIGN_KEY_CHECKS;

-- ── What is left ───────────────────────────────────────────────────────────
SELECT 'products' AS kept, COUNT(*) AS n_rows FROM products
UNION ALL SELECT 'categories', COUNT(*) FROM categories
UNION ALL SELECT 'suppliers', COUNT(*) FROM suppliers
UNION ALL SELECT 'users', COUNT(*) FROM users
UNION ALL SELECT 'stock_movements (opening stock)', COUNT(*) FROM stock_movements;

SELECT r.role_name, u.username, u.full_name
  FROM users u JOIN roles r ON r.role_id = u.role_id
 ORDER BY r.role_id;
