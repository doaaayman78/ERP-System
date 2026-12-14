-- ERP Inventory development seed data
-- Adds 10 connected seed records to every inventory table present after
-- database/migrations/002_additive_erp_alignment.sql.
-- Safe to rerun: fixed SEED-* business keys are upserted / checked before insert.
-- Does not DROP, TRUNCATE, or delete existing business data.

BEGIN;

-- 0. Fail early if the current database has not been aligned with migration 002.
DO $preflight$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM information_schema.columns
        WHERE table_schema = 'inventory'
          AND table_name = 'warehouse_receipt_lines'
          AND column_name = 'purchase_invoice_line_id'
    ) THEN
        RAISE EXCEPTION 'Migration 002 is missing: inventory.warehouse_receipt_lines.purchase_invoice_line_id was not found. Apply database/migrations/002_additive_erp_alignment.sql first.';
    END IF;

    IF to_regclass('inventory.batch_receipt_sources') IS NULL
       OR to_regclass('inventory.moving_average_cost') IS NULL
       OR to_regclass('inventory.mwa_cost_ledger') IS NULL THEN
        RAISE EXCEPTION 'Migration 002 is incomplete: batch_receipt_sources, moving_average_cost, and mwa_cost_ledger must exist.';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM identity.users
        WHERE username = 'admin' AND is_active = TRUE
    ) THEN
        RAISE EXCEPTION 'An active identity.users row with username=admin is required for the seed data.';
    END IF;
END;
$preflight$;

-- Working set: one product / warehouse / receipt / batch per seed number.
CREATE TEMP TABLE seed_inventory_rows (
    seed_no INTEGER PRIMARY KEY,
    product_code VARCHAR(100) UNIQUE NOT NULL,
    product_name TEXT NOT NULL,
    category_code VARCHAR(80) NOT NULL,
    brand_code VARCHAR(80) NOT NULL,
    base_unit_code VARCHAR(30) NOT NULL,
    carton_factor NUMERIC(19,6) NOT NULL,
    paid_quantity NUMERIC(19,6) NOT NULL,
    bonus_quantity NUMERIC(19,6) NOT NULL,
    purchase_price NUMERIC(19,4) NOT NULL,
    line_discount NUMERIC(19,4) NOT NULL,
    expiry_date DATE NOT NULL,
    supplier_lot_number VARCHAR(100) NOT NULL
) ON COMMIT DROP;

INSERT INTO seed_inventory_rows VALUES
(1,  'SEED-INV-001', 'لانشون بقري تجريبي 001', 'SEED-CAT-01', 'SEED-BRAND-01', 'SEED-PCS', 12, 10, 1, 1200, 100, CURRENT_DATE - 3,  'SEED-LOT-001'),
(2,  'SEED-INV-002', 'لانشون دجاج تجريبي 002', 'SEED-CAT-01', 'SEED-BRAND-02', 'SEED-PCS', 12, 10, 1, 1100,  50, CURRENT_DATE - 6,  'SEED-LOT-002'),
(3,  'SEED-INV-003', 'بسلة مجمدة تجريبية 003', 'SEED-CAT-02', 'SEED-BRAND-01', 'SEED-KG',  10, 10, 1,  700,  70, CURRENT_DATE - 9,  'SEED-LOT-003'),
(4,  'SEED-INV-004', 'صدور دجاج مجمدة تجريبية 004', 'SEED-CAT-03', 'SEED-BRAND-02', 'SEED-KG', 10, 10, 1, 1800, 100, CURRENT_DATE + 5,  'SEED-LOT-004'),
(5,  'SEED-INV-005', 'خضار مشكل مجمد تجريبي 005', 'SEED-CAT-02', 'SEED-BRAND-01', 'SEED-KG',  10, 10, 1,  650,  25, CURRENT_DATE + 10, 'SEED-LOT-005'),
(6,  'SEED-INV-006', 'فاصوليا خضراء مجمدة 006', 'SEED-CAT-02', 'SEED-BRAND-02', 'SEED-KG',  10, 10, 1,  680,  30, CURRENT_DATE + 15, 'SEED-LOT-006'),
(7,  'SEED-INV-007', 'برجر بقري مجمد تجريبي 007', 'SEED-CAT-04', 'SEED-BRAND-01', 'SEED-PCS', 12, 10, 1,  950,  50, CURRENT_DATE + 45, 'SEED-LOT-007'),
(8,  'SEED-INV-008', 'ناجتس دجاج مجمد تجريبي 008', 'SEED-CAT-04', 'SEED-BRAND-02', 'SEED-PCS', 12, 10, 1,  820,  40, CURRENT_DATE + 90, 'SEED-LOT-008'),
(9,  'SEED-INV-009', 'ملوخية مجمدة تجريبية 009', 'SEED-CAT-05', 'SEED-BRAND-01', 'SEED-KG',  10, 10, 1,  430,  20, CURRENT_DATE + 135,'SEED-LOT-009'),
(10, 'SEED-INV-010', 'بامية مجمدة تجريبية 010', 'SEED-CAT-05', 'SEED-BRAND-02', 'SEED-KG',  10, 10, 1,  520,  20, CURRENT_DATE + 180,'SEED-LOT-010');

-- 1. Supporting units, categories, and brands.
INSERT INTO catalog.units (code, name, is_active)
VALUES
    ('SEED-PCS', 'قطعة - بيانات اختبار', TRUE),
    ('SEED-KG',  'كيلوجرام - بيانات اختبار', TRUE),
    ('SEED-CTN', 'كرتونة - بيانات اختبار', TRUE)
ON CONFLICT (code) DO UPDATE
SET name = EXCLUDED.name, is_active = TRUE;

INSERT INTO catalog.product_categories (code, name, is_active)
SELECT
    'SEED-CAT-' || lpad(n::text, 2, '0'),
    CASE n
        WHEN 1 THEN 'لانشون - اختبار'
        WHEN 2 THEN 'خضروات مجمدة - اختبار'
        WHEN 3 THEN 'دواجن - اختبار'
        WHEN 4 THEN 'مصنعات مجمدة - اختبار'
        ELSE 'خضروات متنوعة - اختبار'
    END,
    TRUE
FROM generate_series(1, 5) AS gs(n)
WHERE TRUE
ON CONFLICT (code) DO UPDATE
SET name = EXCLUDED.name, is_active = TRUE;

INSERT INTO catalog.brands (code, name, is_active)
VALUES
    ('SEED-BRAND-01', 'علامة تجارية اختبار 01', TRUE),
    ('SEED-BRAND-02', 'علامة تجارية اختبار 02', TRUE)
ON CONFLICT (code) DO UPDATE
SET name = EXCLUDED.name, is_active = TRUE;

-- 2. Ten test products, each with one base unit and one carton conversion.
INSERT INTO catalog.products (
    product_code, name, category_id, brand_id, base_unit_id,
    minimum_stock, expiry_required, is_active
)
SELECT
    d.product_code,
    d.product_name,
    c.category_id,
    b.brand_id,
    u.unit_id,
    5,
    TRUE,
    TRUE
FROM seed_inventory_rows d
JOIN catalog.product_categories c ON c.code = d.category_code
JOIN catalog.brands b ON b.code = d.brand_code
JOIN catalog.units u ON u.code = d.base_unit_code
WHERE TRUE
ON CONFLICT (product_code) DO UPDATE
SET name = EXCLUDED.name,
    category_id = EXCLUDED.category_id,
    brand_id = EXCLUDED.brand_id,
    base_unit_id = EXCLUDED.base_unit_id,
    minimum_stock = EXCLUDED.minimum_stock,
    expiry_required = EXCLUDED.expiry_required,
    is_active = TRUE,
    updated_at = now();

INSERT INTO catalog.product_units (
    product_id, unit_id, conversion_factor,
    is_default_purchase_unit, is_default_sales_unit
)
SELECT p.product_id, base_u.unit_id, 1, FALSE, TRUE
FROM seed_inventory_rows d
JOIN catalog.products p ON p.product_code = d.product_code
JOIN catalog.units base_u ON base_u.code = d.base_unit_code
UNION ALL
SELECT p.product_id, carton_u.unit_id, d.carton_factor, TRUE, FALSE
FROM seed_inventory_rows d
JOIN catalog.products p ON p.product_code = d.product_code
JOIN catalog.units carton_u ON carton_u.code = 'SEED-CTN'
WHERE TRUE
ON CONFLICT (product_id, unit_id) DO UPDATE
SET conversion_factor = EXCLUDED.conversion_factor,
    is_default_purchase_unit = EXCLUDED.is_default_purchase_unit,
    is_default_sales_unit = EXCLUDED.is_default_sales_unit;

-- 3. Ten suppliers and ten customers for realistic reservation / receipt links.
INSERT INTO party.business_entities (
    entity_code, entity_type, legal_name, display_name, name, status
)
SELECT
    'SEED-SUP-' || lpad(n::text, 3, '0'),
    'ORGANIZATION',
    'مورد اختبار ' || n,
    'مورد اختبار ' || n,
    'مورد اختبار ' || n,
    'ACTIVE'
FROM generate_series(1, 10) AS gs(n)
WHERE TRUE
ON CONFLICT (entity_code) DO UPDATE
SET legal_name = EXCLUDED.legal_name,
    display_name = EXCLUDED.display_name,
    name = EXCLUDED.name,
    status = 'ACTIVE',
    updated_at = now();

INSERT INTO party.entity_roles (entity_id, role_code)
SELECT e.entity_id, 'SUPPLIER'
FROM party.business_entities e
WHERE e.entity_code LIKE 'SEED-SUP-%'
ON CONFLICT DO NOTHING;

INSERT INTO party.supplier_profiles (entity_id, credit_limit, payment_terms_days, status)
SELECT e.entity_id, 50000, 30, 'ACTIVE'
FROM party.business_entities e
WHERE e.entity_code LIKE 'SEED-SUP-%'
ON CONFLICT (entity_id) DO UPDATE
SET credit_limit = EXCLUDED.credit_limit,
    payment_terms_days = EXCLUDED.payment_terms_days,
    status = 'ACTIVE',
    updated_at = now();

INSERT INTO party.business_entities (
    entity_code, entity_type, legal_name, display_name, name, status
)
SELECT
    'SEED-CUS-' || lpad(n::text, 3, '0'),
    'ORGANIZATION',
    'عميل اختبار ' || n,
    'عميل اختبار ' || n,
    'عميل اختبار ' || n,
    'ACTIVE'
FROM generate_series(1, 10) AS gs(n)
WHERE TRUE
ON CONFLICT (entity_code) DO UPDATE
SET legal_name = EXCLUDED.legal_name,
    display_name = EXCLUDED.display_name,
    name = EXCLUDED.name,
    status = 'ACTIVE',
    updated_at = now();

INSERT INTO party.entity_roles (entity_id, role_code)
SELECT e.entity_id, 'CUSTOMER'
FROM party.business_entities e
WHERE e.entity_code LIKE 'SEED-CUS-%'
ON CONFLICT DO NOTHING;

INSERT INTO party.customer_profiles (entity_id, customer_type, credit_limit, payment_terms_days, status)
SELECT e.entity_id, 'REGULAR', 10000, 15, 'ACTIVE'
FROM party.business_entities e
WHERE e.entity_code LIKE 'SEED-CUS-%'
ON CONFLICT (entity_id) DO UPDATE
SET credit_limit = EXCLUDED.credit_limit,
    payment_terms_days = EXCLUDED.payment_terms_days,
    status = 'ACTIVE',
    updated_at = now();

-- 4. Ten warehouses and ten storage locations. Existing Main Warehouse is untouched.
INSERT INTO inventory.warehouses (code, name, address, manager_user_id, is_active)
SELECT
    'SEED-WH-' || lpad(n::text, 3, '0'),
    'مخزن اختبار ' || n,
    'عنوان تجريبي ' || n,
    (SELECT user_id FROM identity.users WHERE username = 'admin' AND is_active = TRUE ORDER BY user_id LIMIT 1),
    TRUE
FROM generate_series(1, 10) AS gs(n)
WHERE TRUE
ON CONFLICT (code) DO UPDATE
SET name = EXCLUDED.name,
    address = EXCLUDED.address,
    manager_user_id = EXCLUDED.manager_user_id,
    is_active = TRUE;

INSERT INTO inventory.storage_locations (warehouse_id, code, name, is_active)
SELECT
    w.warehouse_id,
    'SEED-LOC-' || lpad(n::text, 3, '0'),
    'موقع تخزين اختبار ' || n,
    TRUE
FROM generate_series(1, 10) AS gs(n)
JOIN inventory.warehouses w
  ON w.code = 'SEED-WH-' || lpad(n::text, 3, '0')
WHERE TRUE
ON CONFLICT (warehouse_id, code) DO UPDATE
SET name = EXCLUDED.name, is_active = TRUE;

-- 5. Ten batches: 3 expired, 3 expiring within 21 days, 4 valid.
INSERT INTO inventory.inventory_batches (
    product_id, batch_number, expiry_date, supplier_lot_number,
    manufacture_date, first_received_at, supplier_id
)
SELECT
    p.product_id,
    'SEED-BATCH-' || lpad(d.seed_no::text, 3, '0'),
    d.expiry_date,
    d.supplier_lot_number,
    d.expiry_date - 180,
    now() - (d.seed_no::text || ' days')::interval,
    s.entity_id
FROM seed_inventory_rows d
JOIN catalog.products p ON p.product_code = d.product_code
JOIN party.business_entities s
  ON s.entity_code = 'SEED-SUP-' || lpad(d.seed_no::text, 3, '0')
WHERE TRUE
ON CONFLICT (product_id, batch_number) DO UPDATE
SET expiry_date = EXCLUDED.expiry_date,
    supplier_lot_number = EXCLUDED.supplier_lot_number,
    manufacture_date = EXCLUDED.manufacture_date,
    first_received_at = EXCLUDED.first_received_at,
    supplier_id = EXCLUDED.supplier_id;

-- 6. Ten confirmed warehouse receipt headers.
INSERT INTO inventory.warehouse_receipts (
    receipt_number, purchase_invoice_id, supplier_id, warehouse_id,
    location_id, received_by, confirmed_by, received_at,
    status, created_at, updated_at, supplier_delivery_reference, confirmed_at
)
SELECT
    'SEED-WR-' || lpad(d.seed_no::text, 3, '0'),
    NULL,
    s.entity_id,
    w.warehouse_id,
    l.location_id,
    admin.user_id,
    admin.user_id,
    now() - (d.seed_no::text || ' days')::interval,
    'CONFIRMED',
    now() - (d.seed_no::text || ' days')::interval,
    now(),
    'SEED-DELIVERY-' || lpad(d.seed_no::text, 3, '0'),
    now() - (d.seed_no::text || ' days')::interval
FROM seed_inventory_rows d
JOIN party.business_entities s
  ON s.entity_code = 'SEED-SUP-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.warehouses w
  ON w.code = 'SEED-WH-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.storage_locations l
  ON l.warehouse_id = w.warehouse_id
 AND l.code = 'SEED-LOC-' || lpad(d.seed_no::text, 3, '0')
CROSS JOIN LATERAL (
    SELECT user_id FROM identity.users
    WHERE username = 'admin' AND is_active = TRUE
    ORDER BY user_id LIMIT 1
) admin
WHERE TRUE
ON CONFLICT (receipt_number) DO UPDATE
SET supplier_id = EXCLUDED.supplier_id,
    warehouse_id = EXCLUDED.warehouse_id,
    location_id = EXCLUDED.location_id,
    received_by = EXCLUDED.received_by,
    confirmed_by = EXCLUDED.confirmed_by,
    received_at = EXCLUDED.received_at,
    status = 'CONFIRMED',
    updated_at = now(),
    supplier_delivery_reference = EXCLUDED.supplier_delivery_reference,
    confirmed_at = EXCLUDED.confirmed_at;

-- 7. Ten receipt lines, one line per seed receipt / product / batch.
-- Update an existing seed line first, then insert any missing one.
UPDATE inventory.warehouse_receipt_lines rl
SET
    product_id = p.product_id,
    unit_id = carton_u.unit_id,
    quantity = d.paid_quantity,
    bonus_quantity = d.bonus_quantity,
    batch_id = b.batch_id,
    expiry_date = d.expiry_date,
    purchase_price = d.purchase_price,
    discount = d.line_discount,
    purchase_invoice_line_id = NULL,
    supplier_lot_number = d.supplier_lot_number,
    manufacture_date = d.expiry_date - 180
FROM seed_inventory_rows d
JOIN catalog.products p ON p.product_code = d.product_code
JOIN catalog.units carton_u ON carton_u.code = 'SEED-CTN'
JOIN inventory.inventory_batches b
  ON b.product_id = p.product_id
 AND b.batch_number = 'SEED-BATCH-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.warehouse_receipts wr
  ON wr.receipt_number = 'SEED-WR-' || lpad(d.seed_no::text, 3, '0')
WHERE rl.receipt_id = wr.receipt_id
  AND rl.product_id = p.product_id
  AND rl.supplier_lot_number = d.supplier_lot_number;

INSERT INTO inventory.warehouse_receipt_lines (
    receipt_id, product_id, unit_id, quantity, bonus_quantity,
    batch_id, expiry_date, purchase_price, discount,
    purchase_invoice_line_id, supplier_lot_number, manufacture_date
)
SELECT
    wr.receipt_id,
    p.product_id,
    carton_u.unit_id,
    d.paid_quantity,
    d.bonus_quantity,
    b.batch_id,
    d.expiry_date,
    d.purchase_price,
    d.line_discount,
    NULL,
    d.supplier_lot_number,
    d.expiry_date - 180
FROM seed_inventory_rows d
JOIN catalog.products p ON p.product_code = d.product_code
JOIN catalog.units carton_u ON carton_u.code = 'SEED-CTN'
JOIN inventory.inventory_batches b
  ON b.product_id = p.product_id
 AND b.batch_number = 'SEED-BATCH-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.warehouse_receipts wr
  ON wr.receipt_number = 'SEED-WR-' || lpad(d.seed_no::text, 3, '0')
WHERE NOT EXISTS (
    SELECT 1
    FROM inventory.warehouse_receipt_lines existing
    WHERE existing.receipt_id = wr.receipt_id
      AND existing.product_id = p.product_id
      AND existing.batch_id = b.batch_id
);

-- 8. Ten physical stock balances. Quantities are held in cartons; the MWA
--    table below is maintained in each product's base unit.
INSERT INTO inventory.stock_balances (
    product_id, unit_id, warehouse_id, location_id, batch_id,
    quantity_on_hand, quantity_reserved, version, updated_at
)
SELECT
    p.product_id,
    carton_u.unit_id,
    w.warehouse_id,
    l.location_id,
    b.batch_id,
    d.paid_quantity + d.bonus_quantity,
    0,
    1,
    now()
FROM seed_inventory_rows d
JOIN catalog.products p ON p.product_code = d.product_code
JOIN catalog.units carton_u ON carton_u.code = 'SEED-CTN'
JOIN inventory.warehouses w
  ON w.code = 'SEED-WH-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.storage_locations l
  ON l.warehouse_id = w.warehouse_id
 AND l.code = 'SEED-LOC-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.inventory_batches b
  ON b.product_id = p.product_id
 AND b.batch_number = 'SEED-BATCH-' || lpad(d.seed_no::text, 3, '0')
WHERE TRUE
ON CONFLICT (product_id, unit_id, warehouse_id, location_id, batch_id)
DO UPDATE SET
    quantity_on_hand = EXCLUDED.quantity_on_hand,
    version = inventory.stock_balances.version + 1,
    updated_at = now();

-- 9. Ten inbound stock movements, one for each confirmed receipt.
INSERT INTO inventory.stock_movements (
    product_id, unit_id, warehouse_id, location_id, batch_id,
    movement_type, quantity_delta, reference_type, reference_id,
    occurred_at, performed_by, metadata
)
SELECT
    p.product_id,
    carton_u.unit_id,
    w.warehouse_id,
    l.location_id,
    b.batch_id,
    'PURCHASE_RECEIPT',
    d.paid_quantity + d.bonus_quantity,
    'WAREHOUSE_RECEIPT',
    wr.receipt_number,
    wr.received_at,
    wr.received_by,
    jsonb_build_object('seed_data', TRUE)
FROM seed_inventory_rows d
JOIN catalog.products p ON p.product_code = d.product_code
JOIN catalog.units carton_u ON carton_u.code = 'SEED-CTN'
JOIN inventory.warehouses w
  ON w.code = 'SEED-WH-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.storage_locations l
  ON l.warehouse_id = w.warehouse_id
 AND l.code = 'SEED-LOC-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.inventory_batches b
  ON b.product_id = p.product_id
 AND b.batch_number = 'SEED-BATCH-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.warehouse_receipts wr
  ON wr.receipt_number = 'SEED-WR-' || lpad(d.seed_no::text, 3, '0')
WHERE NOT EXISTS (
    SELECT 1
    FROM inventory.stock_movements m
    WHERE m.movement_type = 'PURCHASE_RECEIPT'
      AND m.reference_type = 'WAREHOUSE_RECEIPT'
      AND m.reference_id = wr.receipt_number
      AND m.product_id = p.product_id
      AND m.batch_id = b.batch_id
);

-- 10. Ten confirmed reservations. They are assigned only to seed products 007-010,
--     whose batches are valid (not expired and not in the near-expiry warning set).
INSERT INTO inventory.stock_reservations (
    reservation_number, customer_id, reservation_date, status,
    payment_status, expiry_date, total_amount, paid_amount,
    notes, created_by, confirmed_by, confirmed_at, created_at, updated_at
)
SELECT
    'SEED-RES-' || lpad(n::text, 3, '0'),
    c.entity_id,
    CURRENT_DATE,
    'CONFIRMED',
    'UNPAID',
    CURRENT_DATE + 14,
    500 + (n * 25),
    0,
    'Development seed reservation ' || n,
    admin.user_id,
    admin.user_id,
    now() - (n::text || ' hours')::interval,
    now() - (n::text || ' hours')::interval,
    now()
FROM generate_series(1, 10) AS gs(n)
JOIN party.business_entities c
  ON c.entity_code = 'SEED-CUS-' || lpad(n::text, 3, '0')
CROSS JOIN LATERAL (
    SELECT user_id FROM identity.users
    WHERE username = 'admin' AND is_active = TRUE
    ORDER BY user_id LIMIT 1
) admin
WHERE TRUE
ON CONFLICT (reservation_number) DO UPDATE
SET customer_id = EXCLUDED.customer_id,
    status = 'CONFIRMED',
    payment_status = 'UNPAID',
    paid_amount = 0,
    confirmed_by = EXCLUDED.confirmed_by,
    confirmed_at = EXCLUDED.confirmed_at,
    updated_at = now();

-- Ten reservation lines. Each one reserves one carton; no expired batch is reserved.
INSERT INTO inventory.stock_reservation_lines (
    reservation_id, product_id, unit_id, warehouse_id, location_id,
    batch_id, quantity, collected_quantity, requested_quantity,
    reserved_quantity, sales_order_line_id
)
SELECT
    r.reservation_id,
    p.product_id,
    carton_u.unit_id,
    w.warehouse_id,
    l.location_id,
    b.batch_id,
    1,
    0,
    1,
    1,
    NULL
FROM generate_series(1, 10) AS gs(n)
JOIN inventory.stock_reservations r
  ON r.reservation_number = 'SEED-RES-' || lpad(n::text, 3, '0')
JOIN seed_inventory_rows d
  ON d.seed_no = 7 + ((n - 1) % 4)
JOIN catalog.products p ON p.product_code = d.product_code
JOIN catalog.units carton_u ON carton_u.code = 'SEED-CTN'
JOIN inventory.warehouses w
  ON w.code = 'SEED-WH-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.storage_locations l
  ON l.warehouse_id = w.warehouse_id
 AND l.code = 'SEED-LOC-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.inventory_batches b
  ON b.product_id = p.product_id
 AND b.batch_number = 'SEED-BATCH-' || lpad(d.seed_no::text, 3, '0')
WHERE NOT EXISTS (
    SELECT 1
    FROM inventory.stock_reservation_lines existing
    WHERE existing.reservation_id = r.reservation_id
      AND existing.product_id = p.product_id
      AND existing.batch_id = b.batch_id
);

-- Reconcile the reserved quantity on the seed balances with their active reservations.
UPDATE inventory.stock_balances sb
SET quantity_reserved = COALESCE((
        SELECT SUM(rl.reserved_quantity - rl.collected_quantity)
        FROM inventory.stock_reservation_lines rl
        JOIN inventory.stock_reservations r
          ON r.reservation_id = rl.reservation_id
        WHERE rl.product_id = sb.product_id
          AND rl.unit_id = sb.unit_id
          AND rl.warehouse_id = sb.warehouse_id
          AND rl.location_id = sb.location_id
          AND rl.batch_id = sb.batch_id
          AND r.status IN ('CONFIRMED', 'PARTIALLY_COLLECTED')
    ), 0),
    version = sb.version + 1,
    updated_at = now()
FROM inventory.warehouses w
WHERE sb.warehouse_id = w.warehouse_id
  AND w.code LIKE 'SEED-WH-%';

-- Ten reservation movements.
INSERT INTO inventory.stock_movements (
    product_id, unit_id, warehouse_id, location_id, batch_id,
    movement_type, quantity_delta, reference_type, reference_id,
    occurred_at, performed_by, metadata
)
SELECT
    rl.product_id,
    rl.unit_id,
    rl.warehouse_id,
    rl.location_id,
    rl.batch_id,
    'RESERVATION',
    rl.reserved_quantity,
    'RESERVATION',
    r.reservation_number,
    r.confirmed_at,
    r.confirmed_by,
    jsonb_build_object('seed_data', TRUE)
FROM inventory.stock_reservations r
JOIN inventory.stock_reservation_lines rl USING (reservation_id)
WHERE r.reservation_number LIKE 'SEED-RES-%'
  AND rl.reserved_quantity > 0
  AND NOT EXISTS (
      SELECT 1
      FROM inventory.stock_movements m
      WHERE m.movement_type = 'RESERVATION'
        AND m.reference_type = 'RESERVATION'
        AND m.reference_id = r.reservation_number
        AND m.product_id = rl.product_id
        AND m.batch_id = rl.batch_id
  );

-- 11. Ten batch receipt provenance rows.
INSERT INTO inventory.batch_receipt_sources (
    batch_id, receipt_line_id, supplier_id, purchase_invoice_line_id,
    supplier_lot_number, quantity_received, unit_id, effective_unit_cost,
    received_at
)
SELECT
    b.batch_id,
    rl.receipt_line_id,
    wr.supplier_id,
    NULL,
    d.supplier_lot_number,
    rl.quantity + rl.bonus_quantity,
    rl.unit_id,
    round(
        (rl.quantity * rl.purchase_price - rl.discount)
        / NULLIF(rl.quantity + rl.bonus_quantity, 0),
        6
    ),
    wr.received_at
FROM seed_inventory_rows d
JOIN catalog.products p ON p.product_code = d.product_code
JOIN inventory.inventory_batches b
  ON b.product_id = p.product_id
 AND b.batch_number = 'SEED-BATCH-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.warehouse_receipts wr
  ON wr.receipt_number = 'SEED-WR-' || lpad(d.seed_no::text, 3, '0')
JOIN inventory.warehouse_receipt_lines rl
  ON rl.receipt_id = wr.receipt_id
 AND rl.product_id = p.product_id
 AND rl.batch_id = b.batch_id
WHERE TRUE
ON CONFLICT (receipt_line_id) DO UPDATE
SET batch_id = EXCLUDED.batch_id,
    supplier_id = EXCLUDED.supplier_id,
    supplier_lot_number = EXCLUDED.supplier_lot_number,
    quantity_received = EXCLUDED.quantity_received,
    unit_id = EXCLUDED.unit_id,
    effective_unit_cost = EXCLUDED.effective_unit_cost,
    received_at = EXCLUDED.received_at;

UPDATE inventory.inventory_batches b
SET supplier_id = wr.supplier_id,
    first_received_at = COALESCE(b.first_received_at, wr.received_at),
    source_purchase_invoice_line_id = NULL
FROM inventory.warehouse_receipts wr
JOIN inventory.warehouse_receipt_lines rl ON rl.receipt_id = wr.receipt_id
WHERE wr.receipt_number LIKE 'SEED-WR-%'
  AND rl.batch_id = b.batch_id;

-- 12. Ten MWA summaries. Balance quantities are converted from cartons to base units.
WITH seed_costs AS (
    SELECT
        p.product_id,
        w.warehouse_id,
        p.base_unit_id,
        round((rl.quantity + rl.bonus_quantity) * pu.conversion_factor, 6) AS base_quantity,
        round(rl.quantity * rl.purchase_price - rl.discount, 4) AS line_value
    FROM seed_inventory_rows d
    JOIN catalog.products p ON p.product_code = d.product_code
    JOIN catalog.units carton_u ON carton_u.code = 'SEED-CTN'
    JOIN catalog.product_units pu
      ON pu.product_id = p.product_id
     AND pu.unit_id = carton_u.unit_id
    JOIN inventory.warehouses w
      ON w.code = 'SEED-WH-' || lpad(d.seed_no::text, 3, '0')
    JOIN inventory.warehouse_receipts wr
      ON wr.receipt_number = 'SEED-WR-' || lpad(d.seed_no::text, 3, '0')
    JOIN inventory.warehouse_receipt_lines rl ON rl.receipt_id = wr.receipt_id
                                             AND rl.product_id = p.product_id
)
INSERT INTO inventory.moving_average_cost (
    product_id, warehouse_id, base_unit_id,
    quantity_on_hand, inventory_value, average_unit_cost, updated_at
)
SELECT
    product_id,
    warehouse_id,
    base_unit_id,
    base_quantity,
    line_value,
    CASE WHEN base_quantity = 0 THEN 0 ELSE round(line_value / base_quantity, 6) END,
    now()
FROM seed_costs
WHERE TRUE
ON CONFLICT (product_id, warehouse_id) DO UPDATE
SET base_unit_id = EXCLUDED.base_unit_id,
    quantity_on_hand = EXCLUDED.quantity_on_hand,
    inventory_value = EXCLUDED.inventory_value,
    average_unit_cost = EXCLUDED.average_unit_cost,
    updated_at = now();

-- The MWA receipt ledger has one seed event per receipt. It is intentionally
-- inserted directly rather than calling apply_mwa_receipt, so rerunning this
-- seed file cannot add the same stock value a second time.
WITH seed_costs AS (
    SELECT
        p.product_id,
        w.warehouse_id,
        p.base_unit_id,
        round((rl.quantity + rl.bonus_quantity) * pu.conversion_factor, 6) AS base_quantity,
        round(rl.quantity * rl.purchase_price - rl.discount, 4) AS line_value,
        wr.receipt_number,
        wr.received_by,
        m.movement_id
    FROM seed_inventory_rows d
    JOIN catalog.products p ON p.product_code = d.product_code
    JOIN catalog.units carton_u ON carton_u.code = 'SEED-CTN'
    JOIN catalog.product_units pu
      ON pu.product_id = p.product_id
     AND pu.unit_id = carton_u.unit_id
    JOIN inventory.warehouses w
      ON w.code = 'SEED-WH-' || lpad(d.seed_no::text, 3, '0')
    JOIN inventory.warehouse_receipts wr
      ON wr.receipt_number = 'SEED-WR-' || lpad(d.seed_no::text, 3, '0')
    JOIN inventory.warehouse_receipt_lines rl
      ON rl.receipt_id = wr.receipt_id
     AND rl.product_id = p.product_id
    JOIN inventory.stock_movements m
      ON m.movement_type = 'PURCHASE_RECEIPT'
     AND m.reference_type = 'WAREHOUSE_RECEIPT'
     AND m.reference_id = wr.receipt_number
     AND m.product_id = p.product_id
)
INSERT INTO inventory.mwa_cost_ledger (
    product_id, warehouse_id, base_unit_id, movement_id,
    reference_type, reference_id, entry_type,
    quantity_before, quantity_delta, quantity_after, unit_cost,
    value_before, value_delta, value_after, average_unit_cost_after, created_by
)
SELECT
    sc.product_id,
    sc.warehouse_id,
    sc.base_unit_id,
    sc.movement_id,
    'WAREHOUSE_RECEIPT',
    sc.receipt_number,
    'RECEIPT',
    0,
    sc.base_quantity,
    sc.base_quantity,
    CASE WHEN sc.base_quantity = 0 THEN 0 ELSE round(sc.line_value / sc.base_quantity, 6) END,
    0,
    sc.line_value,
    sc.line_value,
    CASE WHEN sc.base_quantity = 0 THEN 0 ELSE round(sc.line_value / sc.base_quantity, 6) END,
    sc.received_by
FROM seed_costs sc
WHERE NOT EXISTS (
    SELECT 1
    FROM inventory.mwa_cost_ledger existing
    WHERE existing.reference_type = 'WAREHOUSE_RECEIPT'
      AND existing.reference_id = sc.receipt_number
      AND existing.entry_type = 'RECEIPT'
      AND existing.product_id = sc.product_id
      AND existing.warehouse_id = sc.warehouse_id
);

COMMIT;

-- Final verification: each existing inventory table should show >= 10 SEED rows.
SELECT 'inventory.warehouses' AS table_name, COUNT(*) AS seed_rows
FROM inventory.warehouses WHERE code LIKE 'SEED-WH-%'
UNION ALL
SELECT 'inventory.storage_locations', COUNT(*)
FROM inventory.storage_locations WHERE code LIKE 'SEED-LOC-%'
UNION ALL
SELECT 'inventory.inventory_batches', COUNT(*)
FROM inventory.inventory_batches WHERE batch_number LIKE 'SEED-BATCH-%'
UNION ALL
SELECT 'inventory.stock_balances', COUNT(*)
FROM inventory.stock_balances sb
JOIN inventory.warehouses w ON w.warehouse_id = sb.warehouse_id
WHERE w.code LIKE 'SEED-WH-%'
UNION ALL
SELECT 'inventory.stock_movements', COUNT(*)
FROM inventory.stock_movements
WHERE reference_id LIKE 'SEED-WR-%' OR reference_id LIKE 'SEED-RES-%'
UNION ALL
SELECT 'inventory.stock_reservations', COUNT(*)
FROM inventory.stock_reservations WHERE reservation_number LIKE 'SEED-RES-%'
UNION ALL
SELECT 'inventory.stock_reservation_lines', COUNT(*)
FROM inventory.stock_reservation_lines rl
JOIN inventory.stock_reservations r USING (reservation_id)
WHERE r.reservation_number LIKE 'SEED-RES-%'
UNION ALL
SELECT 'inventory.warehouse_receipts', COUNT(*)
FROM inventory.warehouse_receipts WHERE receipt_number LIKE 'SEED-WR-%'
UNION ALL
SELECT 'inventory.warehouse_receipt_lines', COUNT(*)
FROM inventory.warehouse_receipt_lines rl
JOIN inventory.warehouse_receipts wr USING (receipt_id)
WHERE wr.receipt_number LIKE 'SEED-WR-%'
UNION ALL
SELECT 'inventory.batch_receipt_sources', COUNT(*)
FROM inventory.batch_receipt_sources brs
JOIN inventory.warehouse_receipt_lines rl USING (receipt_line_id)
JOIN inventory.warehouse_receipts wr USING (receipt_id)
WHERE wr.receipt_number LIKE 'SEED-WR-%'
UNION ALL
SELECT 'inventory.moving_average_cost', COUNT(*)
FROM inventory.moving_average_cost mac
JOIN inventory.warehouses w USING (warehouse_id)
WHERE w.code LIKE 'SEED-WH-%'
UNION ALL
SELECT 'inventory.mwa_cost_ledger', COUNT(*)
FROM inventory.mwa_cost_ledger WHERE reference_id LIKE 'SEED-WR-%'
ORDER BY table_name;

-- Expiry mix for quick inspection.
SELECT
    CASE
        WHEN expiry_date < CURRENT_DATE THEN 'EXPIRED'
        WHEN expiry_date <= CURRENT_DATE + 21 THEN 'EXPIRING_WITHIN_21_DAYS'
        ELSE 'VALID'
    END AS expiry_group,
    COUNT(*) AS batches
FROM inventory.inventory_batches
WHERE batch_number LIKE 'SEED-BATCH-%'
GROUP BY 1
ORDER BY 1;

