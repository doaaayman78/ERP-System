-- Run after database/migrations/002_additive_erp_alignment.sql.
-- These are review reports; they do not change business data.

-- Products without the mandatory brand.
SELECT * FROM catalog.v_products_missing_brand ORDER BY product_code;

-- Products missing a base unit or unit setup (MWA receipt/issue functions need it).
SELECT p.product_id, p.product_code, p.name, p.base_unit_id,
       count(pu.product_unit_id) AS configured_units
FROM catalog.products p
LEFT JOIN catalog.product_units pu USING (product_id)
GROUP BY p.product_id, p.product_code, p.name, p.base_unit_id
HAVING p.base_unit_id IS NULL OR count(pu.product_unit_id) = 0
ORDER BY p.product_code;

-- Existing non-EGP records are preserved for manual historic-currency review.
SELECT 'pricing.price_lists' AS source_table, currency_code, count(*) AS row_count
FROM pricing.price_lists GROUP BY currency_code
UNION ALL
SELECT 'procurement.purchase_invoices', currency_code, count(*)
FROM procurement.purchase_invoices GROUP BY currency_code
UNION ALL
SELECT 'sales.sales_invoices', currency_code, count(*)
FROM sales.sales_invoices GROUP BY currency_code
UNION ALL
SELECT 'finance.cash_accounts', currency_code, count(*)
FROM finance.cash_accounts GROUP BY currency_code
ORDER BY source_table, currency_code;

-- Stock valuation gaps: opening MWA values are not inferred from stock alone.
-- This compares physical on-hand converted into the product base unit.
WITH stock_base AS (
    SELECT s.product_id, s.warehouse_id,
           sum(s.quantity_on_hand * CASE
               WHEN s.unit_id = p.base_unit_id THEN 1
               ELSE COALESCE(pu.conversion_factor, 0)
           END) AS stock_quantity_base,
           bool_or(p.base_unit_id IS NULL OR
                   (s.unit_id <> p.base_unit_id AND pu.conversion_factor IS NULL)) AS missing_unit_conversion
    FROM inventory.stock_balances s
    JOIN catalog.products p ON p.product_id = s.product_id
    LEFT JOIN catalog.product_units pu
           ON pu.product_id = s.product_id AND pu.unit_id = s.unit_id
    GROUP BY s.product_id, s.warehouse_id
)
SELECT b.product_id, b.warehouse_id, b.stock_quantity_base,
       m.quantity_on_hand AS mwa_quantity_base, m.inventory_value,
       b.missing_unit_conversion
FROM stock_base b
LEFT JOIN inventory.moving_average_cost m
       ON m.product_id = b.product_id AND m.warehouse_id = b.warehouse_id
WHERE m.product_id IS NULL
   OR b.missing_unit_conversion
   OR abs(b.stock_quantity_base - m.quantity_on_hand) > 0.000001
ORDER BY b.warehouse_id, b.product_id;

-- Legacy barcode values copied without guessing their unit are shown here.
SELECT product_id, barcode
FROM catalog.product_barcodes
WHERE is_active AND product_unit_id IS NULL
ORDER BY product_id;

-- Existing hierarchy is preserved but must be reviewed because release 1 is flat.
SELECT category_id, code, name, parent_category_id
FROM catalog.product_categories
WHERE parent_category_id IS NOT NULL
ORDER BY category_id;

-- Existing legacy batches grouped by product/expiry; review before consolidation.
SELECT product_id, expiry_date, count(*) AS batch_count,
       array_agg(batch_id ORDER BY batch_id) AS batch_ids
FROM inventory.inventory_batches
GROUP BY product_id, expiry_date
HAVING count(*) > 1
ORDER BY product_id, expiry_date NULLS LAST;

-- Products whose legacy category_id is not represented in the junction table.
SELECT p.product_id, p.product_code, p.category_id
FROM catalog.products p
LEFT JOIN catalog.product_category_assignments a
       ON a.product_id = p.product_id AND a.category_id = p.category_id
WHERE p.category_id IS NOT NULL AND a.product_id IS NULL;


-- Supplier/product links imported from purchase history whose supplier entity
-- is missing or is not currently tagged as a SUPPLIER.
SELECT sp.supplier_id, e.name AS supplier_name, count(*) AS product_count,
       bool_or(er.entity_id IS NULL) AS missing_supplier_role
FROM catalog.supplier_products sp
LEFT JOIN party.business_entities e ON e.entity_id = sp.supplier_id
LEFT JOIN party.entity_roles er
       ON er.entity_id = sp.supplier_id AND er.role_code = 'SUPPLIER'
GROUP BY sp.supplier_id, e.name
HAVING e.entity_id IS NULL OR bool_or(er.entity_id IS NULL)
ORDER BY sp.supplier_id;

-- Receipt lines with no purchase-invoice-line link are valid for direct/manual
-- receipts, but review them when the delivery came against a supplier invoice.
SELECT wr.receipt_id, wr.receipt_number, wr.purchase_invoice_id,
       wrl.receipt_line_id, wrl.product_id, wrl.quantity
FROM inventory.warehouse_receipts wr
JOIN inventory.warehouse_receipt_lines wrl USING (receipt_id)
WHERE wr.purchase_invoice_id IS NOT NULL
  AND wrl.purchase_invoice_line_id IS NULL
ORDER BY wr.received_at DESC, wrl.receipt_line_id;
