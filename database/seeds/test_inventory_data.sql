BEGIN;

-- Test units
INSERT INTO catalog.units (code, name, is_active)
VALUES
    ('TST-PCS', 'قطعة (اختبار)', TRUE),
    ('TST-KG',  'كيلوجرام (اختبار)', TRUE),
    ('TST-CTN', 'كرتونة (اختبار)', TRUE)
ON CONFLICT (code)
DO UPDATE SET
    name = EXCLUDED.name,
    is_active = TRUE;

-- Test categories
INSERT INTO catalog.product_categories (code, name, is_active)
VALUES
    ('TEST-CAT-LUNCHEON', 'لانشون', TRUE),
    ('TEST-CAT-VEGETABLES', 'خضروات مجمدة', TRUE),
    ('TEST-CAT-POULTRY', 'دواجن مجمدة', TRUE)
ON CONFLICT (code)
DO UPDATE SET
    name = EXCLUDED.name,
    is_active = TRUE;

-- Test brands
INSERT INTO catalog.brands (code, name, is_active)
VALUES
    ('TEST-BRAND-A', 'علامة تجارية اختبار أ', TRUE),
    ('TEST-BRAND-B', 'علامة تجارية اختبار ب', TRUE)
ON CONFLICT (code)
DO UPDATE SET
    name = EXCLUDED.name,
    is_active = TRUE;

-- Five test products
INSERT INTO catalog.products (
    product_code,
    name,
    category_id,
    brand_id,
    base_unit_id,
    minimum_stock,
    expiry_required,
    is_active
)
SELECT
    s.product_code,
    s.product_name,
    c.category_id,
    b.brand_id,
    u.unit_id,
    s.minimum_stock,
    TRUE,
    TRUE
FROM (
    VALUES
        ('TEST-PRD-001', 'لانشون بقري تجريبي',
         'TEST-CAT-LUNCHEON', 'TEST-BRAND-A', 'TST-PCS', 24::NUMERIC),

        ('TEST-PRD-002', 'لانشون دجاج تجريبي',
         'TEST-CAT-LUNCHEON', 'TEST-BRAND-A', 'TST-PCS', 24::NUMERIC),

        ('TEST-PRD-003', 'بسلة مجمدة تجريبية',
         'TEST-CAT-VEGETABLES', 'TEST-BRAND-B', 'TST-KG', 20::NUMERIC),

        ('TEST-PRD-004', 'صدور دجاج مجمدة تجريبية',
         'TEST-CAT-POULTRY', 'TEST-BRAND-B', 'TST-KG', 30::NUMERIC),

        ('TEST-PRD-005', 'خضار مشكل مجمد تجريبي',
         'TEST-CAT-VEGETABLES', 'TEST-BRAND-A', 'TST-KG', 20::NUMERIC)

) AS s(
    product_code,
    product_name,
    category_code,
    brand_code,
    base_unit_code,
    minimum_stock
)
JOIN catalog.product_categories c
    ON c.code = s.category_code
JOIN catalog.brands b
    ON b.code = s.brand_code
JOIN catalog.units u
    ON u.code = s.base_unit_code

ON CONFLICT (product_code)
DO UPDATE SET
    name = EXCLUDED.name,
    category_id = EXCLUDED.category_id,
    brand_id = EXCLUDED.brand_id,
    base_unit_id = EXCLUDED.base_unit_id,
    minimum_stock = EXCLUDED.minimum_stock,
    expiry_required = TRUE,
    is_active = TRUE,
    updated_at = now();

-- Product-specific unit conversions.
-- One carton = 12 pieces for luncheon.
-- One carton = 10 kg for frozen goods.
WITH conversion_seed AS (
    SELECT *
    FROM (VALUES
        ('TEST-PRD-001', 'TST-PCS', 'TST-CTN', 12::NUMERIC),
        ('TEST-PRD-002', 'TST-PCS', 'TST-CTN', 12::NUMERIC),
        ('TEST-PRD-003', 'TST-KG',  'TST-CTN', 10::NUMERIC),
        ('TEST-PRD-004', 'TST-KG',  'TST-CTN', 10::NUMERIC),
        ('TEST-PRD-005', 'TST-KG',  'TST-CTN', 10::NUMERIC)
    ) AS v(product_code, base_unit_code, carton_unit_code, carton_factor)
),
unit_rows AS (
    SELECT
        p.product_id,
        u.unit_id,
        1::NUMERIC AS conversion_factor,
        FALSE AS is_default_purchase_unit,
        TRUE AS is_default_sales_unit
    FROM conversion_seed s
    JOIN catalog.products p ON p.product_code = s.product_code
    JOIN catalog.units u ON u.code = s.base_unit_code

    UNION ALL

    SELECT
        p.product_id,
        u.unit_id,
        s.carton_factor,
        TRUE,
        FALSE
    FROM conversion_seed s
    JOIN catalog.products p ON p.product_code = s.product_code
    JOIN catalog.units u ON u.code = s.carton_unit_code
)
INSERT INTO catalog.product_units (
    product_id,
    unit_id,
    conversion_factor,
    is_default_purchase_unit,
    is_default_sales_unit
)
SELECT
    product_id,
    unit_id,
    conversion_factor,
    is_default_purchase_unit,
    is_default_sales_unit
FROM unit_rows
ON CONFLICT (product_id, unit_id)
DO UPDATE SET
    conversion_factor = EXCLUDED.conversion_factor,
    is_default_purchase_unit = EXCLUDED.is_default_purchase_unit,
    is_default_sales_unit = EXCLUDED.is_default_sales_unit;

COMMIT;

-- Display the seeded products and their carton conversions.
SELECT
    p.product_id,
    p.product_code,
    p.name AS product_name,
    base_unit.code AS base_unit_code,
    carton_unit.unit_id AS carton_unit_id,
    carton_unit.code AS carton_unit_code,
    carton.conversion_factor AS carton_to_base
FROM catalog.products p
JOIN catalog.units base_unit
    ON base_unit.unit_id = p.base_unit_id
JOIN catalog.product_units carton
    ON carton.product_id = p.product_id
JOIN catalog.units carton_unit
    ON carton_unit.unit_id = carton.unit_id
WHERE p.product_code LIKE 'TEST-PRD-%'
  AND carton_unit.code = 'TST-CTN'
ORDER BY p.product_code;
