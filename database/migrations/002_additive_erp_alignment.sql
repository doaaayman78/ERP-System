-- ============================================================================
-- 002_additive_erp_alignment.sql
-- Additive alignment with the approved ERP Database Design v1.0.
-- No existing tables or columns are dropped. Legacy fields are retained so the
-- current UI / SQL consumers can continue to work while application code moves
-- to the normalized structures below.
-- PostgreSQL 16. Safe to run after the original database/schema.sql.
-- ============================================================================

BEGIN;

CREATE EXTENSION IF NOT EXISTS pgcrypto;
CREATE EXTENSION IF NOT EXISTS btree_gist;

-- ---------------------------------------------------------------------------
-- 1. Currency policy: EGP is the default for new records. Existing values are
--    deliberately not converted because an exchange rate / historic currency
--    conversion policy has not been approved.
-- ---------------------------------------------------------------------------
ALTER TABLE pricing.price_lists ALTER COLUMN currency_code SET DEFAULT 'EGP';
ALTER TABLE procurement.purchase_invoices ALTER COLUMN currency_code SET DEFAULT 'EGP';
ALTER TABLE sales.sales_invoices ALTER COLUMN currency_code SET DEFAULT 'EGP';
ALTER TABLE finance.cash_accounts ALTER COLUMN currency_code SET DEFAULT 'EGP';

DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ck_price_lists_egp_only') THEN
        ALTER TABLE pricing.price_lists ADD CONSTRAINT ck_price_lists_egp_only CHECK (currency_code = 'EGP') NOT VALID;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ck_purchase_invoices_egp_only') THEN
        ALTER TABLE procurement.purchase_invoices ADD CONSTRAINT ck_purchase_invoices_egp_only CHECK (currency_code = 'EGP') NOT VALID;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ck_sales_invoices_egp_only') THEN
        ALTER TABLE sales.sales_invoices ADD CONSTRAINT ck_sales_invoices_egp_only CHECK (currency_code = 'EGP') NOT VALID;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ck_cash_accounts_egp_only') THEN
        ALTER TABLE finance.cash_accounts ADD CONSTRAINT ck_cash_accounts_egp_only CHECK (currency_code = 'EGP') NOT VALID;
    END IF;
END $$;

-- ---------------------------------------------------------------------------
-- 2. Catalog: many-to-many categories, mandatory brand for new/changed product
--    rows, multiple unit-specific barcodes, and supplier-product associations.
--    Old products.category_id and products.barcode remain for compatibility.
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS catalog.product_category_assignments (
    product_id BIGINT NOT NULL REFERENCES catalog.products(product_id),
    category_id BIGINT NOT NULL REFERENCES catalog.product_categories(category_id),
    is_primary BOOLEAN NOT NULL DEFAULT false,
    assigned_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    assigned_by BIGINT,
    PRIMARY KEY (product_id, category_id)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_product_one_primary_category
    ON catalog.product_category_assignments(product_id) WHERE is_primary;
CREATE INDEX IF NOT EXISTS ix_product_category_category
    ON catalog.product_category_assignments(category_id, product_id);

UPDATE catalog.product_category_assignments a
   SET is_primary = false
  FROM catalog.products p
 WHERE p.product_id = a.product_id
   AND p.category_id IS NOT NULL
   AND a.is_primary
   AND a.category_id <> p.category_id;
INSERT INTO catalog.product_category_assignments(product_id, category_id, is_primary)
SELECT product_id, category_id, true
FROM catalog.products
WHERE category_id IS NOT NULL
ON CONFLICT (product_id, category_id) DO UPDATE SET is_primary = true;

CREATE OR REPLACE FUNCTION catalog.sync_legacy_product_category()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND NEW.category_id IS NOT DISTINCT FROM OLD.category_id THEN
        RETURN NEW;
    END IF;
    IF NEW.category_id IS NULL THEN
        UPDATE catalog.product_category_assignments
           SET is_primary = false
         WHERE product_id = NEW.product_id AND is_primary;
    ELSE
        UPDATE catalog.product_category_assignments
           SET is_primary = false
         WHERE product_id = NEW.product_id
           AND is_primary
           AND category_id <> NEW.category_id;
        INSERT INTO catalog.product_category_assignments(product_id, category_id, is_primary)
        VALUES (NEW.product_id, NEW.category_id, true)
        ON CONFLICT (product_id, category_id)
        DO UPDATE SET is_primary = true;
    END IF;
    RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS trg_products_sync_legacy_category ON catalog.products;
CREATE TRIGGER trg_products_sync_legacy_category
AFTER INSERT OR UPDATE OF category_id ON catalog.products
FOR EACH ROW EXECUTE FUNCTION catalog.sync_legacy_product_category();

CREATE OR REPLACE FUNCTION catalog.sync_primary_category_to_legacy()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    v_product_id BIGINT;
    v_primary_category_id BIGINT;
BEGIN
    -- Ignore the nested write made by the legacy-column compatibility trigger.
    IF pg_trigger_depth() > 1 THEN
        RETURN NULL;
    END IF;
    v_product_id := CASE WHEN TG_OP = 'DELETE' THEN OLD.product_id ELSE NEW.product_id END;
    SELECT category_id INTO v_primary_category_id
      FROM catalog.product_category_assignments
     WHERE product_id = v_product_id AND is_primary
     ORDER BY assigned_at, category_id
     LIMIT 1;
    UPDATE catalog.products
       SET category_id = v_primary_category_id
     WHERE product_id = v_product_id
       AND category_id IS DISTINCT FROM v_primary_category_id;
    RETURN NULL;
END $$;
DROP TRIGGER IF EXISTS trg_product_category_assignments_sync_legacy ON catalog.product_category_assignments;
CREATE TRIGGER trg_product_category_assignments_sync_legacy
AFTER INSERT OR UPDATE OR DELETE ON catalog.product_category_assignments
FOR EACH ROW EXECUTE FUNCTION catalog.sync_primary_category_to_legacy();

-- Release 1 uses flat categories. The old parent_category_id column stays in
-- place, but new hierarchy links are rejected; existing rows are untouched.
CREATE OR REPLACE FUNCTION catalog.reject_new_category_hierarchy()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND NEW.parent_category_id IS NOT DISTINCT FROM OLD.parent_category_id THEN
        RETURN NEW;
    END IF;
    IF NEW.parent_category_id IS NOT NULL THEN
        RAISE EXCEPTION 'Nested product categories are not enabled in release 1';
    END IF;
    RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS trg_product_categories_flat_release1 ON catalog.product_categories;
CREATE TRIGGER trg_product_categories_flat_release1
BEFORE INSERT OR UPDATE OF parent_category_id ON catalog.product_categories
FOR EACH ROW EXECUTE FUNCTION catalog.reject_new_category_hierarchy();

-- A missing historical brand is reported rather than guessed. New products,
-- and updates that explicitly change brand_id, must have a brand.
CREATE OR REPLACE FUNCTION catalog.require_product_brand_for_new_rows()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND NEW.brand_id IS NOT DISTINCT FROM OLD.brand_id THEN
        RETURN NEW;
    END IF;
    IF NEW.brand_id IS NULL THEN
        RAISE EXCEPTION 'Every new product must be assigned exactly one brand';
    END IF;
    RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS trg_products_require_brand ON catalog.products;
CREATE TRIGGER trg_products_require_brand
BEFORE INSERT OR UPDATE OF brand_id ON catalog.products
FOR EACH ROW EXECUTE FUNCTION catalog.require_product_brand_for_new_rows();

CREATE TABLE IF NOT EXISTS catalog.product_barcodes (
    product_barcode_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    product_id BIGINT NOT NULL REFERENCES catalog.products(product_id),
    product_unit_id BIGINT REFERENCES catalog.product_units(product_unit_id),
    barcode VARCHAR(100) NOT NULL,
    barcode_type VARCHAR(20) NOT NULL DEFAULT 'OTHER'
        CHECK (barcode_type IN ('EAN13','EAN8','UPC','INTERNAL','OTHER')),
    is_primary BOOLEAN NOT NULL DEFAULT false,
    is_active BOOLEAN NOT NULL DEFAULT true,
    source VARCHAR(20) NOT NULL DEFAULT 'MANUAL'
        CHECK (source IN ('MANUAL','LEGACY','IMPORT')),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_by BIGINT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_product_barcodes_active_value
    ON catalog.product_barcodes(barcode) WHERE is_active;
CREATE UNIQUE INDEX IF NOT EXISTS ux_product_barcodes_one_primary
    ON catalog.product_barcodes(product_id) WHERE is_active AND is_primary;
CREATE INDEX IF NOT EXISTS ix_product_barcodes_product
    ON catalog.product_barcodes(product_id, is_active);

DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'uq_product_units_unit_product') THEN
        ALTER TABLE catalog.product_units
        ADD CONSTRAINT uq_product_units_unit_product UNIQUE (product_unit_id, product_id);
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'fk_product_barcode_unit_matches_product') THEN
        ALTER TABLE catalog.product_barcodes
        ADD CONSTRAINT fk_product_barcode_unit_matches_product
        FOREIGN KEY (product_unit_id, product_id)
        REFERENCES catalog.product_units(product_unit_id, product_id);
    END IF;
END $$;

INSERT INTO catalog.product_barcodes(product_id, barcode, is_primary, source)
SELECT product_id, barcode, true, 'LEGACY'
FROM catalog.products
WHERE barcode IS NOT NULL
ON CONFLICT DO NOTHING;

CREATE OR REPLACE FUNCTION catalog.sync_legacy_product_barcode()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND NEW.barcode IS NOT DISTINCT FROM OLD.barcode THEN
        RETURN NEW;
    END IF;
    IF NEW.barcode IS NULL THEN
        UPDATE catalog.product_barcodes
           SET is_active = false, is_primary = false
         WHERE product_id = NEW.product_id AND source = 'LEGACY' AND is_active;
    ELSE
        -- The legacy field represents the primary barcode. It may point to a
        -- barcode row that was first created through the normalized interface.
        UPDATE catalog.product_barcodes
           SET is_active = false, is_primary = false
         WHERE product_id = NEW.product_id
           AND source = 'LEGACY'
           AND barcode <> NEW.barcode
           AND is_active;
        UPDATE catalog.product_barcodes
           SET is_primary = false
         WHERE product_id = NEW.product_id AND is_primary;
        UPDATE catalog.product_barcodes
           SET is_active = true, is_primary = true
         WHERE product_id = NEW.product_id AND barcode = NEW.barcode;
        IF NOT FOUND THEN
            INSERT INTO catalog.product_barcodes(product_id, barcode, is_primary, source)
            VALUES (NEW.product_id, NEW.barcode, true, 'LEGACY');
        END IF;
    END IF;
    RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS trg_products_sync_legacy_barcode ON catalog.products;
CREATE TRIGGER trg_products_sync_legacy_barcode
AFTER INSERT OR UPDATE OF barcode ON catalog.products
FOR EACH ROW EXECUTE FUNCTION catalog.sync_legacy_product_barcode();

CREATE OR REPLACE FUNCTION catalog.sync_normalized_primary_barcode_to_legacy()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    v_product_id BIGINT;
    v_primary_barcode VARCHAR(100);
BEGIN
    -- Product-row compatibility triggers also touch this table; avoid a
    -- recursive round-trip while still syncing direct normalized writes.
    IF pg_trigger_depth() > 1 THEN
        RETURN NULL;
    END IF;
    v_product_id := CASE WHEN TG_OP = 'DELETE' THEN OLD.product_id ELSE NEW.product_id END;
    SELECT barcode INTO v_primary_barcode
      FROM catalog.product_barcodes
     WHERE product_id = v_product_id AND is_active AND is_primary
     ORDER BY created_at, product_barcode_id
     LIMIT 1;
    UPDATE catalog.products
       SET barcode = v_primary_barcode
     WHERE product_id = v_product_id
       AND barcode IS DISTINCT FROM v_primary_barcode;
    RETURN NULL;
END $$;
DROP TRIGGER IF EXISTS trg_product_barcodes_sync_legacy_primary ON catalog.product_barcodes;
CREATE TRIGGER trg_product_barcodes_sync_legacy_primary
AFTER INSERT OR UPDATE OR DELETE ON catalog.product_barcodes
FOR EACH ROW EXECUTE FUNCTION catalog.sync_normalized_primary_barcode_to_legacy();

CREATE TABLE IF NOT EXISTS catalog.supplier_products (
    supplier_product_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    supplier_id BIGINT NOT NULL, -- party.business_entities.entity_id; cross-schema FK is intentionally avoided
    product_id BIGINT NOT NULL REFERENCES catalog.products(product_id),
    supplier_product_code VARCHAR(100),
    supplier_product_name TEXT,
    last_purchase_price NUMERIC(19,4) CHECK (last_purchase_price IS NULL OR last_purchase_price >= 0),
    lead_time_days INTEGER CHECK (lead_time_days IS NULL OR lead_time_days >= 0),
    is_preferred BOOLEAN NOT NULL DEFAULT false,
    is_active BOOLEAN NOT NULL DEFAULT true,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (supplier_id, product_id)
);
CREATE INDEX IF NOT EXISTS ix_supplier_products_product
    ON catalog.supplier_products(product_id, is_active);
CREATE INDEX IF NOT EXISTS ix_supplier_products_supplier
    ON catalog.supplier_products(supplier_id, is_active);
CREATE UNIQUE INDEX IF NOT EXISTS ux_supplier_preferred_product
    ON catalog.supplier_products(product_id) WHERE is_preferred AND is_active;

-- Recover supplier/product links from historical purchase documents without
-- overwriting manually maintained supplier catalog rows.
INSERT INTO catalog.supplier_products(supplier_id, product_id, last_purchase_price)
SELECT DISTINCT ON (pi.supplier_id, pil.product_id)
       pi.supplier_id, pil.product_id, pil.unit_price
FROM procurement.purchase_invoices pi
JOIN procurement.purchase_invoice_lines pil
  ON pil.purchase_invoice_id = pi.purchase_invoice_id
WHERE pi.supplier_id IS NOT NULL
  AND pi.status <> 'CANCELLED'
ORDER BY pi.supplier_id, pil.product_id, pi.invoice_date DESC, pi.purchase_invoice_id DESC
ON CONFLICT (supplier_id, product_id) DO NOTHING;

CREATE OR REPLACE VIEW catalog.v_products_missing_brand AS
SELECT product_id, product_code, name
FROM catalog.products
WHERE brand_id IS NULL;

CREATE OR REPLACE VIEW catalog.v_product_categories AS
SELECT p.product_id, p.product_code, p.name AS product_name,
       c.category_id, c.code AS category_code, c.name AS category_name,
       a.is_primary
FROM catalog.products p
JOIN catalog.product_category_assignments a USING (product_id)
JOIN catalog.product_categories c ON c.category_id = a.category_id;

-- ---------------------------------------------------------------------------
-- 3. Party: multiple contacts and addresses, plus supplier representatives as
--    external contacts (not identity.users).
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS party.entity_contacts (
    contact_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    entity_id BIGINT NOT NULL REFERENCES party.business_entities(entity_id),
    contact_type VARCHAR(20) NOT NULL CHECK (contact_type IN ('PHONE','EMAIL','WHATSAPP','OTHER')),
    contact_value TEXT NOT NULL,
    contact_name TEXT,
    is_primary BOOLEAN NOT NULL DEFAULT false,
    is_active BOOLEAN NOT NULL DEFAULT true,
    notes TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_entity_contacts_entity
    ON party.entity_contacts(entity_id, is_active);
CREATE TABLE IF NOT EXISTS party.entity_addresses (
    address_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    entity_id BIGINT NOT NULL REFERENCES party.business_entities(entity_id),
    address_type VARCHAR(20) NOT NULL DEFAULT 'GENERAL'
        CHECK (address_type IN ('GENERAL','BILLING','DELIVERY','BRANCH','WAREHOUSE')),
    label TEXT,
    address TEXT NOT NULL,
    city TEXT,
    area TEXT,
    is_default BOOLEAN NOT NULL DEFAULT false,
    is_active BOOLEAN NOT NULL DEFAULT true,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_entity_addresses_entity
    ON party.entity_addresses(entity_id, address_type, is_active);
CREATE UNIQUE INDEX IF NOT EXISTS ux_entity_default_address_type
    ON party.entity_addresses(entity_id, address_type) WHERE is_default AND is_active;
CREATE TABLE IF NOT EXISTS party.supplier_representatives (
    supplier_representative_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    supplier_id BIGINT NOT NULL REFERENCES party.business_entities(entity_id),
    name TEXT NOT NULL,
    phone TEXT,
    email VARCHAR(320),
    job_title TEXT,
    notes TEXT,
    is_active BOOLEAN NOT NULL DEFAULT true,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_supplier_representatives_supplier
    ON party.supplier_representatives(supplier_id, is_active);

-- Preserve the contact/address values already held on the legacy entity row.
INSERT INTO party.entity_contacts(entity_id, contact_type, contact_value, is_primary)
SELECT e.entity_id, 'PHONE', e.phone, true
FROM party.business_entities e
WHERE NULLIF(btrim(e.phone), '') IS NOT NULL
  AND NOT EXISTS (
      SELECT 1 FROM party.entity_contacts c
      WHERE c.entity_id = e.entity_id AND c.contact_type = 'PHONE'
        AND c.contact_value = e.phone
  );
INSERT INTO party.entity_contacts(entity_id, contact_type, contact_value, is_primary)
SELECT e.entity_id, 'EMAIL', e.email, true
FROM party.business_entities e
WHERE NULLIF(btrim(e.email), '') IS NOT NULL
  AND NOT EXISTS (
      SELECT 1 FROM party.entity_contacts c
      WHERE c.entity_id = e.entity_id AND c.contact_type = 'EMAIL'
        AND c.contact_value = e.email
  );
INSERT INTO party.entity_addresses(entity_id, address_type, address, is_default)
SELECT e.entity_id, 'GENERAL', e.address, true
FROM party.business_entities e
WHERE NULLIF(btrim(e.address), '') IS NOT NULL
  AND NOT EXISTS (
      SELECT 1 FROM party.entity_addresses a
      WHERE a.entity_id = e.entity_id AND a.address_type = 'GENERAL'
        AND a.address = e.address
  );

-- ---------------------------------------------------------------------------
-- 4. Pricing: per-customer retail / wholesale override rows with effective dates.
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS pricing.customer_product_price_overrides (
    customer_price_override_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    customer_id BIGINT NOT NULL, -- party.business_entities.entity_id
    product_id BIGINT NOT NULL,
    product_unit_id BIGINT NOT NULL,
    price_kind VARCHAR(20) NOT NULL CHECK (price_kind IN ('RETAIL','WHOLESALE')),
    price NUMERIC(19,4) NOT NULL CHECK (price >= 0),
    effective_from TIMESTAMPTZ NOT NULL,
    effective_to TIMESTAMPTZ,
    created_by BIGINT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CHECK (effective_to IS NULL OR effective_to > effective_from)
);
CREATE INDEX IF NOT EXISTS ix_customer_price_override_lookup
    ON pricing.customer_product_price_overrides(customer_id, product_id, product_unit_id, price_kind, effective_from DESC);

-- Product/unit identifiers cross the catalog/pricing service boundary and are
-- validated by the application service, consistent with this repository's FK boundary policy.
DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ex_customer_product_price_no_overlap') THEN
        ALTER TABLE pricing.customer_product_price_overrides
        ADD CONSTRAINT ex_customer_product_price_no_overlap
        EXCLUDE USING gist (
            customer_id WITH =, product_id WITH =, product_unit_id WITH =, price_kind WITH =,
            tstzrange(effective_from, COALESCE(effective_to, 'infinity'::timestamptz), '[)') WITH &&
        );
    END IF;
END $$;

-- ---------------------------------------------------------------------------
-- 5. Procurement discount distribution. Header discount is an amount in the
--    legacy column; discount_percent supports the approved percentage workflow.
--    The allocation function distributes invoice discount proportionally across
--    line values after line-level discounts. Free quantity absorbs the line cost.
-- ---------------------------------------------------------------------------
ALTER TABLE procurement.purchase_invoices
    ADD COLUMN IF NOT EXISTS discount_percent NUMERIC(7,4) NOT NULL DEFAULT 0
    CHECK (discount_percent >= 0 AND discount_percent <= 100);
ALTER TABLE procurement.purchase_invoice_lines
    ADD COLUMN IF NOT EXISTS allocated_invoice_discount NUMERIC(19,4) NOT NULL DEFAULT 0
    CHECK (allocated_invoice_discount >= 0);

CREATE OR REPLACE FUNCTION procurement.allocate_purchase_invoice_discount(p_purchase_invoice_id BIGINT)
RETURNS NUMERIC(19,4) LANGUAGE plpgsql AS $$
DECLARE
    v_base_total NUMERIC(19,4);
    v_discount NUMERIC(19,4);
    v_percent NUMERIC(7,4);
BEGIN
    SELECT COALESCE(sum(GREATEST(quantity * unit_price - discount, 0)), 0)
      INTO v_base_total
      FROM procurement.purchase_invoice_lines
     WHERE purchase_invoice_id = p_purchase_invoice_id;

    SELECT discount, discount_percent
      INTO v_discount, v_percent
      FROM procurement.purchase_invoices
     WHERE purchase_invoice_id = p_purchase_invoice_id
     FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Purchase invoice % does not exist', p_purchase_invoice_id;
    END IF;

    IF v_percent > 0 THEN
        v_discount := round(v_base_total * v_percent / 100, 4);
        UPDATE procurement.purchase_invoices
           SET discount = v_discount, updated_at = now()
         WHERE purchase_invoice_id = p_purchase_invoice_id;
    END IF;

    IF v_discount > v_base_total THEN
        RAISE EXCEPTION 'Invoice discount % exceeds discountable line value %', v_discount, v_base_total;
    END IF;

    UPDATE procurement.purchase_invoice_lines
       SET allocated_invoice_discount = 0
     WHERE purchase_invoice_id = p_purchase_invoice_id;

    IF v_base_total = 0 OR v_discount = 0 THEN
        RETURN 0;
    END IF;

    WITH bases AS (
        SELECT purchase_invoice_line_id,
               GREATEST(quantity * unit_price - discount, 0) AS line_base
          FROM procurement.purchase_invoice_lines
         WHERE purchase_invoice_id = p_purchase_invoice_id
    ), rounded AS (
        SELECT purchase_invoice_line_id,
               round(line_base * v_discount / v_base_total, 4) AS rounded_share,
               row_number() OVER (ORDER BY purchase_invoice_line_id DESC) AS remainder_row
          FROM bases
    ), totals AS (
        SELECT COALESCE(sum(rounded_share), 0) AS rounded_total FROM rounded
    ), final_shares AS (
        SELECT r.purchase_invoice_line_id,
               CASE WHEN r.remainder_row = 1
                    THEN r.rounded_share + (v_discount - t.rounded_total)
                    ELSE r.rounded_share END AS final_share
          FROM rounded r CROSS JOIN totals t
    )
    UPDATE procurement.purchase_invoice_lines l
       SET allocated_invoice_discount = f.final_share
      FROM final_shares f
     WHERE l.purchase_invoice_line_id = f.purchase_invoice_line_id;

    RETURN v_discount;
END $$;

CREATE OR REPLACE VIEW procurement.v_purchase_line_effective_cost AS
SELECT l.purchase_invoice_line_id, l.purchase_invoice_id, l.product_id, l.unit_id,
       l.quantity AS paid_quantity, l.bonus_quantity,
       (l.quantity + l.bonus_quantity) AS total_received_quantity,
       GREATEST(l.quantity * l.unit_price - l.discount - l.allocated_invoice_discount, 0)::NUMERIC(19,4) AS net_line_cost,
       CASE WHEN l.quantity + l.bonus_quantity > 0
            THEN GREATEST(l.quantity * l.unit_price - l.discount - l.allocated_invoice_discount, 0)
                 / (l.quantity + l.bonus_quantity)
            ELSE 0 END::NUMERIC(19,6) AS effective_unit_cost
FROM procurement.purchase_invoice_lines l;

-- ---------------------------------------------------------------------------
-- 6. Inventory batch provenance, FEFO availability, and Moving Weighted
--    Average (MWA) valuation per product per warehouse.
-- ---------------------------------------------------------------------------
ALTER TABLE inventory.inventory_batches
    ALTER COLUMN batch_number SET DEFAULT ('AUTO-' || gen_random_uuid()::text);
ALTER TABLE inventory.inventory_batches
    ADD COLUMN IF NOT EXISTS supplier_lot_number VARCHAR(100),
    ADD COLUMN IF NOT EXISTS manufacture_date DATE,
    ADD COLUMN IF NOT EXISTS first_received_at TIMESTAMPTZ,
    ADD COLUMN IF NOT EXISTS supplier_id BIGINT,
    ADD COLUMN IF NOT EXISTS source_purchase_invoice_line_id BIGINT;
ALTER TABLE inventory.warehouse_receipts
    ADD COLUMN IF NOT EXISTS supplier_delivery_reference VARCHAR(100);
ALTER TABLE inventory.warehouse_receipt_lines
    ADD COLUMN IF NOT EXISTS purchase_invoice_line_id BIGINT,
    ADD COLUMN IF NOT EXISTS supplier_lot_number VARCHAR(100),
    ADD COLUMN IF NOT EXISTS manufacture_date DATE;
ALTER TABLE inventory.warehouse_receipts
    ADD COLUMN IF NOT EXISTS confirmed_at TIMESTAMPTZ;

CREATE TABLE IF NOT EXISTS inventory.batch_receipt_sources (
    batch_receipt_source_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    batch_id BIGINT NOT NULL REFERENCES inventory.inventory_batches(batch_id),
    receipt_line_id BIGINT NOT NULL REFERENCES inventory.warehouse_receipt_lines(receipt_line_id),
    supplier_id BIGINT NOT NULL,
    purchase_invoice_line_id BIGINT,
    supplier_lot_number VARCHAR(100),
    quantity_received NUMERIC(19,6) NOT NULL CHECK (quantity_received > 0),
    unit_id BIGINT NOT NULL,
    effective_unit_cost NUMERIC(19,6) NOT NULL CHECK (effective_unit_cost >= 0),
    received_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (receipt_line_id)
);
CREATE INDEX IF NOT EXISTS ix_batch_receipt_sources_batch
    ON inventory.batch_receipt_sources(batch_id, received_at);
CREATE INDEX IF NOT EXISTS ix_batch_receipt_sources_supplier
    ON inventory.batch_receipt_sources(supplier_id, received_at DESC);

-- New system batches are buckets by product + expiry date. supplier lot numbers
-- remain optional and are recorded on batch_receipt_sources for traceability.
CREATE UNIQUE INDEX IF NOT EXISTS ux_auto_batch_product_expiry
    ON inventory.inventory_batches(product_id, expiry_date)
    WHERE batch_number LIKE 'AUTO-%' AND expiry_date IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_auto_batch_product_no_expiry
    ON inventory.inventory_batches(product_id)
    WHERE batch_number LIKE 'AUTO-%' AND expiry_date IS NULL;

CREATE OR REPLACE FUNCTION inventory.get_or_create_expiry_batch(
    p_product_id BIGINT,
    p_expiry_date DATE
) RETURNS BIGINT LANGUAGE plpgsql AS $$
DECLARE
    v_batch_id BIGINT;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended(p_product_id::text || ':' || COALESCE(p_expiry_date::text, 'NO-EXPIRY'), 0));
    SELECT batch_id INTO v_batch_id
      FROM inventory.inventory_batches
     WHERE product_id = p_product_id
       AND expiry_date IS NOT DISTINCT FROM p_expiry_date
     ORDER BY batch_id
     LIMIT 1
     FOR UPDATE;
    IF v_batch_id IS NULL THEN
        INSERT INTO inventory.inventory_batches(product_id, expiry_date, first_received_at)
        VALUES (p_product_id, p_expiry_date, now())
        RETURNING batch_id INTO v_batch_id;
    END IF;
    RETURN v_batch_id;
END $$;

CREATE TABLE IF NOT EXISTS inventory.moving_average_cost (
    product_id BIGINT NOT NULL,
    warehouse_id BIGINT NOT NULL REFERENCES inventory.warehouses(warehouse_id),
    base_unit_id BIGINT NOT NULL,
    quantity_on_hand NUMERIC(19,6) NOT NULL DEFAULT 0 CHECK (quantity_on_hand >= 0),
    inventory_value NUMERIC(19,4) NOT NULL DEFAULT 0 CHECK (inventory_value >= 0),
    average_unit_cost NUMERIC(19,6) NOT NULL DEFAULT 0 CHECK (average_unit_cost >= 0),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY(product_id, warehouse_id)
);
CREATE TABLE IF NOT EXISTS inventory.mwa_cost_ledger (
    mwa_cost_entry_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    product_id BIGINT NOT NULL,
    warehouse_id BIGINT NOT NULL REFERENCES inventory.warehouses(warehouse_id),
    base_unit_id BIGINT NOT NULL,
    movement_id BIGINT REFERENCES inventory.stock_movements(movement_id),
    reference_type VARCHAR(60) NOT NULL,
    reference_id VARCHAR(100) NOT NULL,
    entry_type VARCHAR(20) NOT NULL CHECK (entry_type IN ('RECEIPT','ISSUE','OPENING','ADJUSTMENT','REVERSAL')),
    quantity_before NUMERIC(19,6) NOT NULL,
    quantity_delta NUMERIC(19,6) NOT NULL,
    quantity_after NUMERIC(19,6) NOT NULL,
    unit_cost NUMERIC(19,6) NOT NULL,
    value_before NUMERIC(19,4) NOT NULL,
    value_delta NUMERIC(19,4) NOT NULL,
    value_after NUMERIC(19,4) NOT NULL,
    average_unit_cost_after NUMERIC(19,6) NOT NULL,
    created_by BIGINT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_mwa_ledger_product_warehouse_date
    ON inventory.mwa_cost_ledger(product_id, warehouse_id, created_at DESC);

-- p_quantity is measured in p_unit_id. product_units.conversion_factor means
-- the number of product base units represented by one selected unit.
CREATE OR REPLACE FUNCTION inventory.apply_mwa_receipt(
    p_product_id BIGINT,
    p_warehouse_id BIGINT,
    p_unit_id BIGINT,
    p_quantity NUMERIC,
    p_total_cost NUMERIC,
    p_reference_type VARCHAR,
    p_reference_id VARCHAR,
    p_movement_id BIGINT DEFAULT NULL,
    p_user_id BIGINT DEFAULT NULL
) RETURNS NUMERIC(19,6) LANGUAGE plpgsql AS $$
DECLARE
    v_base_unit_id BIGINT;
    v_factor NUMERIC(19,6);
    v_base_qty NUMERIC(19,6);
    v_qty_before NUMERIC(19,6);
    v_value_before NUMERIC(19,4);
    v_avg_before NUMERIC(19,6);
    v_qty_after NUMERIC(19,6);
    v_value_after NUMERIC(19,4);
    v_avg_after NUMERIC(19,6);
    v_unit_cost NUMERIC(19,6);
BEGIN
    IF p_quantity <= 0 OR p_total_cost < 0 THEN
        RAISE EXCEPTION 'Receipt quantity must be positive and total cost cannot be negative';
    END IF;
    SELECT base_unit_id INTO v_base_unit_id
      FROM catalog.products WHERE product_id = p_product_id;
    IF v_base_unit_id IS NULL THEN
        RAISE EXCEPTION 'Product % must have a base unit before MWA valuation', p_product_id;
    END IF;
    IF p_unit_id = v_base_unit_id THEN
        v_factor := 1;
    ELSE
        SELECT conversion_factor INTO v_factor
          FROM catalog.product_units
         WHERE product_id = p_product_id AND unit_id = p_unit_id;
        IF v_factor IS NULL THEN
            RAISE EXCEPTION 'No unit conversion configured for product %, unit %', p_product_id, p_unit_id;
        END IF;
    END IF;
    v_base_qty := round(p_quantity * v_factor, 6);
    v_unit_cost := CASE WHEN v_base_qty = 0 THEN 0 ELSE round(p_total_cost / v_base_qty, 6) END;

    INSERT INTO inventory.moving_average_cost(product_id, warehouse_id, base_unit_id)
    VALUES (p_product_id, p_warehouse_id, v_base_unit_id)
    ON CONFLICT (product_id, warehouse_id) DO NOTHING;

    SELECT quantity_on_hand, inventory_value, average_unit_cost
      INTO v_qty_before, v_value_before, v_avg_before
      FROM inventory.moving_average_cost
     WHERE product_id = p_product_id AND warehouse_id = p_warehouse_id
     FOR UPDATE;

    v_qty_after := v_qty_before + v_base_qty;
    v_value_after := round(v_value_before + p_total_cost, 4);
    v_avg_after := CASE WHEN v_qty_after = 0 THEN 0 ELSE round(v_value_after / v_qty_after, 6) END;

    UPDATE inventory.moving_average_cost
       SET quantity_on_hand = v_qty_after,
           inventory_value = v_value_after,
           average_unit_cost = v_avg_after,
           updated_at = now()
     WHERE product_id = p_product_id AND warehouse_id = p_warehouse_id;

    INSERT INTO inventory.mwa_cost_ledger(
        product_id, warehouse_id, base_unit_id, movement_id, reference_type, reference_id,
        entry_type, quantity_before, quantity_delta, quantity_after, unit_cost,
        value_before, value_delta, value_after, average_unit_cost_after, created_by
    ) VALUES (
        p_product_id, p_warehouse_id, v_base_unit_id, p_movement_id, p_reference_type, p_reference_id,
        'RECEIPT', v_qty_before, v_base_qty, v_qty_after, v_unit_cost,
        v_value_before, p_total_cost, v_value_after, v_avg_after, p_user_id
    );
    RETURN v_avg_after;
END $$;

CREATE OR REPLACE FUNCTION inventory.apply_mwa_issue(
    p_product_id BIGINT,
    p_warehouse_id BIGINT,
    p_unit_id BIGINT,
    p_quantity NUMERIC,
    p_reference_type VARCHAR,
    p_reference_id VARCHAR,
    p_movement_id BIGINT DEFAULT NULL,
    p_user_id BIGINT DEFAULT NULL
) RETURNS NUMERIC(19,4) LANGUAGE plpgsql AS $$
DECLARE
    v_base_unit_id BIGINT;
    v_factor NUMERIC(19,6);
    v_base_qty NUMERIC(19,6);
    v_qty_before NUMERIC(19,6);
    v_value_before NUMERIC(19,4);
    v_avg NUMERIC(19,6);
    v_issue_cost NUMERIC(19,4);
    v_qty_after NUMERIC(19,6);
    v_value_after NUMERIC(19,4);
    v_avg_after NUMERIC(19,6);
BEGIN
    IF p_quantity <= 0 THEN
        RAISE EXCEPTION 'Issue quantity must be positive';
    END IF;
    SELECT base_unit_id INTO v_base_unit_id
      FROM catalog.products WHERE product_id = p_product_id;
    IF v_base_unit_id IS NULL THEN
        RAISE EXCEPTION 'Product % must have a base unit before MWA valuation', p_product_id;
    END IF;
    IF p_unit_id = v_base_unit_id THEN
        v_factor := 1;
    ELSE
        SELECT conversion_factor INTO v_factor
          FROM catalog.product_units
         WHERE product_id = p_product_id AND unit_id = p_unit_id;
        IF v_factor IS NULL THEN
            RAISE EXCEPTION 'No unit conversion configured for product %, unit %', p_product_id, p_unit_id;
        END IF;
    END IF;
    v_base_qty := round(p_quantity * v_factor, 6);

    SELECT quantity_on_hand, inventory_value, average_unit_cost
      INTO v_qty_before, v_value_before, v_avg
      FROM inventory.moving_average_cost
     WHERE product_id = p_product_id AND warehouse_id = p_warehouse_id
     FOR UPDATE;
    IF NOT FOUND OR v_qty_before < v_base_qty THEN
        RAISE EXCEPTION 'Insufficient MWA quantity for product % in warehouse %', p_product_id, p_warehouse_id;
    END IF;

    v_issue_cost := round(v_base_qty * v_avg, 4);
    v_qty_after := v_qty_before - v_base_qty;
    v_value_after := CASE WHEN v_qty_after = 0 THEN 0 ELSE GREATEST(round(v_value_before - v_issue_cost, 4), 0) END;
    v_avg_after := CASE WHEN v_qty_after = 0 THEN 0 ELSE round(v_value_after / v_qty_after, 6) END;

    UPDATE inventory.moving_average_cost
       SET quantity_on_hand = v_qty_after,
           inventory_value = v_value_after,
           average_unit_cost = v_avg_after,
           updated_at = now()
     WHERE product_id = p_product_id AND warehouse_id = p_warehouse_id;

    INSERT INTO inventory.mwa_cost_ledger(
        product_id, warehouse_id, base_unit_id, movement_id, reference_type, reference_id,
        entry_type, quantity_before, quantity_delta, quantity_after, unit_cost,
        value_before, value_delta, value_after, average_unit_cost_after, created_by
    ) VALUES (
        p_product_id, p_warehouse_id, v_base_unit_id, p_movement_id, p_reference_type, p_reference_id,
        'ISSUE', v_qty_before, -v_base_qty, v_qty_after, v_avg,
        v_value_before, -v_issue_cost, v_value_after, v_avg_after, p_user_id
    );
    RETURN v_issue_cost;
END $$;

CREATE OR REPLACE VIEW inventory.v_fefo_available_stock AS
SELECT s.stock_balance_id, s.product_id, s.unit_id, s.warehouse_id, s.location_id,
       s.batch_id, b.expiry_date, s.quantity_on_hand, s.quantity_reserved,
       (s.quantity_on_hand - s.quantity_reserved) AS quantity_available
FROM inventory.stock_balances s
LEFT JOIN inventory.inventory_batches b ON b.batch_id = s.batch_id
WHERE s.quantity_on_hand - s.quantity_reserved > 0;

CREATE OR REPLACE VIEW inventory.v_expiring_within_21_days AS
SELECT s.product_id, s.unit_id, s.warehouse_id, s.location_id, s.batch_id,
       b.batch_number, b.expiry_date,
       SUM(s.quantity_on_hand - s.quantity_reserved) AS quantity_available
FROM inventory.stock_balances s
JOIN inventory.inventory_batches b ON b.batch_id = s.batch_id
WHERE b.expiry_date IS NOT NULL
  AND s.quantity_on_hand - s.quantity_reserved > 0
  AND b.expiry_date >= CURRENT_DATE
  AND b.expiry_date <= CURRENT_DATE + 21
GROUP BY s.product_id, s.unit_id, s.warehouse_id, s.location_id,
         s.batch_id, b.batch_number, b.expiry_date;

-- ---------------------------------------------------------------------------
-- 7. Sales orders and backorders. Existing reservations and invoices are kept;
--    links are nullable to support gradual migration from the current workflow.
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS sales.sales_orders (
    sales_order_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    order_number VARCHAR(80) NOT NULL UNIQUE,
    customer_id BIGINT NOT NULL,
    warehouse_id BIGINT NOT NULL,
    order_date DATE NOT NULL DEFAULT CURRENT_DATE,
    requested_delivery_date DATE,
    sale_type VARCHAR(20) NOT NULL DEFAULT 'RETAIL' CHECK (sale_type IN ('RETAIL','WHOLESALE')),
    status VARCHAR(25) NOT NULL DEFAULT 'DRAFT'
        CHECK (status IN ('DRAFT','CONFIRMED','PARTIALLY_RESERVED','RESERVED','BACKORDERED','PARTIALLY_FULFILLED','FULFILLED','CANCELLED')),
    subtotal NUMERIC(19,4) NOT NULL DEFAULT 0 CHECK (subtotal >= 0),
    discount NUMERIC(19,4) NOT NULL DEFAULT 0 CHECK (discount >= 0),
    total NUMERIC(19,4) NOT NULL DEFAULT 0 CHECK (total >= 0),
    created_by BIGINT NOT NULL,
    confirmed_by BIGINT,
    confirmed_at TIMESTAMPTZ,
    cancelled_at TIMESTAMPTZ,
    cancellation_reason TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    version BIGINT NOT NULL DEFAULT 0,
    CHECK (requested_delivery_date IS NULL OR requested_delivery_date >= order_date)
);
CREATE TABLE IF NOT EXISTS sales.sales_order_lines (
    sales_order_line_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    sales_order_id BIGINT NOT NULL REFERENCES sales.sales_orders(sales_order_id),
    product_id BIGINT NOT NULL,
    unit_id BIGINT NOT NULL,
    requested_quantity NUMERIC(19,6) NOT NULL CHECK (requested_quantity > 0),
    reserved_quantity NUMERIC(19,6) NOT NULL DEFAULT 0 CHECK (reserved_quantity >= 0),
    fulfilled_quantity NUMERIC(19,6) NOT NULL DEFAULT 0 CHECK (fulfilled_quantity >= 0),
    backordered_quantity NUMERIC(19,6) GENERATED ALWAYS AS (GREATEST(requested_quantity - reserved_quantity - fulfilled_quantity, 0)) STORED,
    open_backordered_quantity NUMERIC(19,6) GENERATED ALWAYS AS (GREATEST(requested_quantity - reserved_quantity - fulfilled_quantity, 0)) STORED,
    unit_price NUMERIC(19,4) NOT NULL DEFAULT 0 CHECK (unit_price >= 0),
    discount NUMERIC(19,4) NOT NULL DEFAULT 0 CHECK (discount >= 0),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CHECK (reserved_quantity + fulfilled_quantity <= requested_quantity)
);
CREATE INDEX IF NOT EXISTS ix_sales_orders_fifo_backorder
    ON sales.sales_orders(confirmed_at, sales_order_id)
    WHERE status IN ('CONFIRMED','PARTIALLY_RESERVED','BACKORDERED','PARTIALLY_FULFILLED');
CREATE INDEX IF NOT EXISTS ix_sales_order_lines_open_backorders
    ON sales.sales_order_lines(sales_order_id, sales_order_line_id)
    WHERE open_backordered_quantity > 0;

ALTER TABLE sales.sales_invoices
    ADD COLUMN IF NOT EXISTS sales_order_id BIGINT;
DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'fk_sales_invoice_order') THEN
        ALTER TABLE sales.sales_invoices
        ADD CONSTRAINT fk_sales_invoice_order FOREIGN KEY (sales_order_id)
        REFERENCES sales.sales_orders(sales_order_id);
    END IF;
END $$;

ALTER TABLE inventory.stock_reservations
    ADD COLUMN IF NOT EXISTS sales_order_id BIGINT,
    ADD COLUMN IF NOT EXISTS confirmed_at TIMESTAMPTZ;
ALTER TABLE inventory.stock_reservation_lines
    ADD COLUMN IF NOT EXISTS requested_quantity NUMERIC(19,6),
    ADD COLUMN IF NOT EXISTS reserved_quantity NUMERIC(19,6),
    ADD COLUMN IF NOT EXISTS sales_order_line_id BIGINT;
UPDATE inventory.stock_reservation_lines
   SET requested_quantity = COALESCE(requested_quantity, quantity),
       reserved_quantity = COALESCE(reserved_quantity, GREATEST(quantity - collected_quantity, 0));
ALTER TABLE inventory.stock_reservation_lines
    ALTER COLUMN quantity SET DEFAULT 0,
    ALTER COLUMN requested_quantity SET NOT NULL,
    ALTER COLUMN reserved_quantity SET NOT NULL;
ALTER TABLE inventory.stock_reservation_lines
    ADD COLUMN IF NOT EXISTS backordered_quantity NUMERIC(19,6)
    GENERATED ALWAYS AS (GREATEST(requested_quantity - reserved_quantity - collected_quantity, 0)) STORED;

CREATE OR REPLACE FUNCTION inventory.sync_reservation_line_legacy_quantity()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    -- Legacy updates to quantity alone continue to mean a fully reserved line.
    -- New workflows use requested_quantity + reserved_quantity; explicit zero
    -- is preserved so the whole request may remain in the backorder queue.
    IF TG_OP = 'UPDATE' THEN
        IF NEW.quantity IS DISTINCT FROM OLD.quantity
           AND NEW.requested_quantity IS NOT DISTINCT FROM OLD.requested_quantity
           AND NEW.reserved_quantity IS NOT DISTINCT FROM OLD.reserved_quantity THEN
            NEW.requested_quantity := NEW.quantity;
            NEW.reserved_quantity := GREATEST(NEW.quantity - NEW.collected_quantity, 0);
        ELSIF NEW.collected_quantity IS DISTINCT FROM OLD.collected_quantity
           AND NEW.requested_quantity IS NOT DISTINCT FROM OLD.requested_quantity
           AND NEW.reserved_quantity IS NOT DISTINCT FROM OLD.reserved_quantity THEN
            NEW.reserved_quantity := GREATEST(OLD.reserved_quantity - (NEW.collected_quantity - OLD.collected_quantity), 0);
        ELSIF NEW.requested_quantity IS DISTINCT FROM OLD.requested_quantity
           AND NEW.quantity IS NOT DISTINCT FROM OLD.quantity THEN
            NEW.quantity := NEW.requested_quantity;
        END IF;
    END IF;
    IF NEW.requested_quantity IS NULL THEN
        NEW.requested_quantity := NEW.quantity;
    END IF;
    IF NEW.reserved_quantity IS NULL THEN
        NEW.reserved_quantity := GREATEST(NEW.quantity - NEW.collected_quantity, 0);
    END IF;
    IF NEW.quantity = 0 THEN
        NEW.quantity := NEW.requested_quantity;
    END IF;
    IF NEW.requested_quantity <= 0 OR NEW.reserved_quantity < 0
       OR NEW.reserved_quantity + NEW.collected_quantity > NEW.requested_quantity THEN
        RAISE EXCEPTION 'Reservation requires requested_quantity > 0 and reserved + collected <= requested';
    END IF;
    RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS trg_reservation_line_sync_legacy_quantity ON inventory.stock_reservation_lines;
CREATE TRIGGER trg_reservation_line_sync_legacy_quantity
BEFORE INSERT OR UPDATE OF quantity, requested_quantity, reserved_quantity, collected_quantity
ON inventory.stock_reservation_lines
FOR EACH ROW EXECUTE FUNCTION inventory.sync_reservation_line_legacy_quantity();
DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ck_reservation_line_reserved_not_over_requested') THEN
        ALTER TABLE inventory.stock_reservation_lines
        ADD CONSTRAINT ck_reservation_line_reserved_not_over_requested
        CHECK (requested_quantity > 0 AND reserved_quantity >= 0 AND reserved_quantity + collected_quantity <= requested_quantity);
    END IF;
END $$;
CREATE INDEX IF NOT EXISTS ix_stock_reservation_line_order
    ON inventory.stock_reservation_lines(sales_order_line_id);
CREATE INDEX IF NOT EXISTS ix_stock_reservation_confirmed_fifo
    ON inventory.stock_reservations(confirmed_at, reservation_id)
    WHERE status IN ('CONFIRMED','PARTIALLY_COLLECTED');

CREATE OR REPLACE VIEW sales.v_open_backorders AS
SELECT o.sales_order_id, o.order_number, o.customer_id, o.warehouse_id,
       o.order_date, o.confirmed_at, o.status,
       l.sales_order_line_id, l.product_id, l.unit_id,
       l.requested_quantity, l.reserved_quantity, l.fulfilled_quantity,
       l.open_backordered_quantity AS backordered_quantity
FROM sales.sales_orders o
JOIN sales.sales_order_lines l USING (sales_order_id)
WHERE l.open_backordered_quantity > 0
  AND o.status NOT IN ('CANCELLED','FULFILLED');

CREATE OR REPLACE FUNCTION sales.get_fifo_backorder_candidates(
    p_warehouse_id BIGINT,
    p_product_id BIGINT,
    p_limit INTEGER DEFAULT 100
) RETURNS TABLE (
    sales_order_id BIGINT,
    sales_order_line_id BIGINT,
    order_number VARCHAR,
    customer_id BIGINT,
    product_id BIGINT,
    unit_id BIGINT,
    requested_quantity NUMERIC(19,6),
    reserved_quantity NUMERIC(19,6),
    backordered_quantity NUMERIC(19,6),
    confirmed_at TIMESTAMPTZ
) LANGUAGE plpgsql AS $$
BEGIN
    RETURN QUERY
    SELECT o.sales_order_id, l.sales_order_line_id, o.order_number, o.customer_id,
           l.product_id, l.unit_id, l.requested_quantity, l.reserved_quantity,
           l.open_backordered_quantity, o.confirmed_at
      FROM sales.sales_orders o
      JOIN sales.sales_order_lines l ON l.sales_order_id = o.sales_order_id
     WHERE o.warehouse_id = p_warehouse_id
       AND l.product_id = p_product_id
       AND l.open_backordered_quantity > 0
       AND o.status IN ('CONFIRMED','PARTIALLY_RESERVED','BACKORDERED','PARTIALLY_FULFILLED')
     ORDER BY o.confirmed_at NULLS LAST, o.sales_order_id, l.sales_order_line_id
     LIMIT GREATEST(p_limit, 1)
     FOR UPDATE OF o, l SKIP LOCKED;
END $$;

-- Recalculate order status after reservation/fulfilment transactions.
CREATE OR REPLACE FUNCTION sales.refresh_order_status(p_sales_order_id BIGINT)
RETURNS VARCHAR(25) LANGUAGE plpgsql AS $$
DECLARE
    v_current_status VARCHAR(25);
    v_line_count BIGINT;
    v_requested NUMERIC(19,6);
    v_reserved NUMERIC(19,6);
    v_fulfilled NUMERIC(19,6);
    v_new_status VARCHAR(25);
BEGIN
    SELECT status INTO v_current_status
    FROM sales.sales_orders
    WHERE sales_order_id = p_sales_order_id
    FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Sales order % does not exist', p_sales_order_id;
    END IF;
    IF v_current_status IN ('DRAFT','CANCELLED') THEN
        RETURN v_current_status;
    END IF;

    SELECT count(*), COALESCE(sum(requested_quantity), 0),
           COALESCE(sum(reserved_quantity), 0), COALESCE(sum(fulfilled_quantity), 0)
      INTO v_line_count, v_requested, v_reserved, v_fulfilled
      FROM sales.sales_order_lines
     WHERE sales_order_id = p_sales_order_id;
    IF v_line_count = 0 THEN
        RETURN v_current_status;
    END IF;

    IF v_fulfilled >= v_requested THEN
        v_new_status := 'FULFILLED';
    ELSIF v_fulfilled > 0 THEN
        v_new_status := 'PARTIALLY_FULFILLED';
    ELSIF v_reserved >= v_requested THEN
        v_new_status := 'RESERVED';
    ELSIF v_reserved > 0 THEN
        v_new_status := 'PARTIALLY_RESERVED';
    ELSE
        v_new_status := 'BACKORDERED';
    END IF;

    UPDATE sales.sales_orders
       SET status = v_new_status, updated_at = now()
     WHERE sales_order_id = p_sales_order_id;
    RETURN v_new_status;
END $$;

-- ---------------------------------------------------------------------------
-- 8. Reservation deposits are represented separately from sales invoices and
--    remain a liability until applied/refunded. General operating expenses are
--    period expenses and are never fed into product MWA cost calculations.
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS finance.reservation_deposits (
    reservation_deposit_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    reservation_id BIGINT NOT NULL,
    payment_id BIGINT REFERENCES finance.payments(payment_id),
    amount NUMERIC(19,4) NOT NULL CHECK (amount > 0),
    status VARCHAR(20) NOT NULL DEFAULT 'HELD'
        CHECK (status IN ('HELD','APPLIED','REFUNDED','CANCELLED')),
    received_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    applied_at TIMESTAMPTZ,
    refunded_at TIMESTAMPTZ,
    notes TEXT
);
CREATE INDEX IF NOT EXISTS ix_reservation_deposits_reservation
    ON finance.reservation_deposits(reservation_id, status);

CREATE TABLE IF NOT EXISTS finance.expense_categories (
    expense_category_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    code VARCHAR(60) NOT NULL UNIQUE,
    name TEXT NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT true
);
CREATE TABLE IF NOT EXISTS finance.expenses (
    expense_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    expense_number VARCHAR(80) NOT NULL UNIQUE,
    expense_category_id BIGINT NOT NULL REFERENCES finance.expense_categories(expense_category_id),
    expense_date DATE NOT NULL DEFAULT CURRENT_DATE,
    description TEXT NOT NULL,
    amount NUMERIC(19,4) NOT NULL CHECK (amount > 0),
    cash_account_id BIGINT REFERENCES finance.cash_accounts(cash_account_id),
    payee_entity_id BIGINT,
    status VARCHAR(20) NOT NULL DEFAULT 'DRAFT' CHECK (status IN ('DRAFT','POSTED','CANCELLED')),
    created_by BIGINT NOT NULL,
    approved_by BIGINT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    posted_at TIMESTAMPTZ,
    notes TEXT
);
CREATE INDEX IF NOT EXISTS ix_expenses_date_category
    ON finance.expenses(expense_date, expense_category_id, status);

CREATE TABLE IF NOT EXISTS finance.document_cancellation_requests (
    cancellation_request_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    document_type VARCHAR(30) NOT NULL CHECK (document_type IN ('SALES_INVOICE','PURCHASE_INVOICE')),
    document_id BIGINT NOT NULL,
    requested_by BIGINT NOT NULL,
    requested_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    reason TEXT NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING'
        CHECK (status IN ('PENDING','APPROVED','REJECTED','CANCELLED')),
    reviewed_by BIGINT,
    reviewed_at TIMESTAMPTZ,
    review_notes TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_one_pending_cancellation_request
    ON finance.document_cancellation_requests(document_type, document_id)
    WHERE status = 'PENDING';
CREATE INDEX IF NOT EXISTS ix_cancellation_requests_pending
    ON finance.document_cancellation_requests(status, requested_at)
    WHERE status = 'PENDING';
INSERT INTO finance.expense_categories(code, name) VALUES
    ('SALARIES','Salaries'), ('RENT','Rent'), ('UTILITIES','Utilities'),
    ('TRANSPORT','Transportation'), ('GENERAL_OVERHEAD','General overhead')
ON CONFLICT (code) DO NOTHING;

-- Read-only owner dashboard and accounting-manager cancellation approval.
INSERT INTO identity.roles(code, name, description)
VALUES ('OWNER', 'Owner (Read Only)', 'Read-only access to owner dashboards')
ON CONFLICT (code) DO NOTHING;
INSERT INTO identity.permissions(code, name, description) VALUES
    ('dashboard.owner.read', 'Read owner dashboard', 'Read aggregate owner dashboards without operational edit permissions'),
    ('finance.cancellation.approve', 'Approve document cancellations', 'Approve or reject purchase/sales invoice cancellation requests')
ON CONFLICT (code) DO NOTHING;
INSERT INTO identity.role_permissions(role_id, permission_id)
SELECT r.role_id, p.permission_id
FROM identity.roles r CROSS JOIN identity.permissions p
WHERE r.code = 'OWNER' AND p.code = 'dashboard.owner.read'
ON CONFLICT (role_id, permission_id) DO NOTHING;
INSERT INTO identity.role_permissions(role_id, permission_id)
SELECT r.role_id, p.permission_id
FROM identity.roles r CROSS JOIN identity.permissions p
WHERE r.code = 'ACCOUNTANT' AND p.code = 'finance.cancellation.approve'
ON CONFLICT (role_id, permission_id) DO NOTHING;

-- ---------------------------------------------------------------------------
-- 9. Double-entry journals: enforce balance when lines change, freeze posted
--    entries/lines, and support corrections only through a reversal journal.
-- ---------------------------------------------------------------------------
ALTER TABLE finance.journal_entries
    ADD COLUMN IF NOT EXISTS reversal_of_entry_id BIGINT,
    ADD COLUMN IF NOT EXISTS reversal_reason TEXT;
DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'fk_journal_reversal_of') THEN
        ALTER TABLE finance.journal_entries
        ADD CONSTRAINT fk_journal_reversal_of FOREIGN KEY (reversal_of_entry_id)
        REFERENCES finance.journal_entries(journal_entry_id);
    END IF;
END $$;
CREATE UNIQUE INDEX IF NOT EXISTS ux_journal_one_reversal_per_entry
    ON finance.journal_entries(reversal_of_entry_id)
    WHERE reversal_of_entry_id IS NOT NULL;

CREATE OR REPLACE FUNCTION finance.guard_posted_journal_entry()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.status <> 'DRAFT' THEN
            RAISE EXCEPTION 'New journal entries must start as DRAFT';
        END IF;
        RETURN NEW;
    END IF;
    IF TG_OP = 'DELETE' THEN
        IF OLD.status IN ('POSTED','REVERSED') THEN
            RAISE EXCEPTION 'Posted or reversed journal entries cannot be deleted; create a reversal';
        END IF;
        RETURN OLD;
    END IF;
    IF OLD.status = 'DRAFT' AND NEW.status = 'REVERSED' THEN
        RAISE EXCEPTION 'Use finance.reverse_posted_journal() to create a reversal';
    END IF;
    IF OLD.status IN ('POSTED','REVERSED') THEN
        IF OLD.status = 'POSTED'
           AND NEW.status = 'REVERSED'
           AND (to_jsonb(NEW) - 'status') = (to_jsonb(OLD) - 'status') THEN
            RETURN NEW;
        END IF;
        RAISE EXCEPTION 'Posted or reversed journal entries are immutable; create a reversal';
    END IF;
    RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS trg_guard_posted_journal_entry ON finance.journal_entries;
CREATE TRIGGER trg_guard_posted_journal_entry
BEFORE INSERT OR UPDATE OR DELETE ON finance.journal_entries
FOR EACH ROW EXECUTE FUNCTION finance.guard_posted_journal_entry();

CREATE OR REPLACE FUNCTION finance.guard_posted_journal_lines()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    v_status VARCHAR(20);
BEGIN
    IF TG_OP IN ('UPDATE','DELETE') THEN
        SELECT status INTO v_status
          FROM finance.journal_entries
         WHERE journal_entry_id = OLD.journal_entry_id
         FOR UPDATE;
        IF v_status IN ('POSTED','REVERSED') THEN
            RAISE EXCEPTION 'Journal lines of posted or reversed entries are immutable';
        END IF;
    END IF;
    IF TG_OP IN ('INSERT','UPDATE') THEN
        SELECT status INTO v_status
          FROM finance.journal_entries
         WHERE journal_entry_id = NEW.journal_entry_id
         FOR UPDATE;
        IF v_status IN ('POSTED','REVERSED') THEN
            RAISE EXCEPTION 'Journal lines of posted or reversed entries are immutable';
        END IF;
        RETURN NEW;
    END IF;
    RETURN OLD;
END $$;
DROP TRIGGER IF EXISTS trg_guard_posted_journal_lines ON finance.journal_lines;
CREATE TRIGGER trg_guard_posted_journal_lines
BEFORE INSERT OR UPDATE OR DELETE ON finance.journal_lines
FOR EACH ROW EXECUTE FUNCTION finance.guard_posted_journal_lines();

DROP TRIGGER IF EXISTS journal_lines_must_balance ON finance.journal_lines;
CREATE CONSTRAINT TRIGGER journal_lines_must_balance
AFTER INSERT OR UPDATE OR DELETE ON finance.journal_lines
DEFERRABLE INITIALLY DEFERRED
FOR EACH ROW EXECUTE FUNCTION finance.trg_balanced_journal();

CREATE OR REPLACE FUNCTION finance.reverse_posted_journal(
    p_journal_entry_id BIGINT,
    p_user_id BIGINT,
    p_reason TEXT
) RETURNS BIGINT LANGUAGE plpgsql AS $$
DECLARE
    v_original finance.journal_entries%ROWTYPE;
    v_reversal_id BIGINT;
    v_reversal_number VARCHAR(80);
BEGIN
    SELECT * INTO v_original
      FROM finance.journal_entries
     WHERE journal_entry_id = p_journal_entry_id
     FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Journal entry % does not exist', p_journal_entry_id;
    END IF;
    IF v_original.status <> 'POSTED' THEN
        RAISE EXCEPTION 'Only a POSTED journal entry can be reversed';
    END IF;
    IF EXISTS (SELECT 1 FROM finance.journal_entries WHERE reversal_of_entry_id = p_journal_entry_id) THEN
        RAISE EXCEPTION 'Journal entry % already has a reversal', p_journal_entry_id;
    END IF;

    v_reversal_number := 'REV-' || left(v_original.entry_number, 55) || '-' ||
                         to_char(clock_timestamp(), 'YYYYMMDDHH24MISSMS');
    INSERT INTO finance.journal_entries(
        entry_number, entry_date, description, source_type, source_id,
        status, reversal_of_entry_id, reversal_reason
    ) VALUES (
        v_reversal_number, CURRENT_DATE,
        'Reversal of ' || v_original.entry_number || ': ' || COALESCE(p_reason, ''),
        'REVERSAL', p_journal_entry_id, 'DRAFT', p_journal_entry_id, p_reason
    ) RETURNING journal_entry_id INTO v_reversal_id;

    INSERT INTO finance.journal_lines(journal_entry_id, financial_account_id, entity_id, description, debit, credit)
    SELECT v_reversal_id, financial_account_id, entity_id,
           'Reversal of journal ' || v_original.entry_number, credit, debit
      FROM finance.journal_lines
     WHERE journal_entry_id = p_journal_entry_id;

    UPDATE finance.journal_entries
       SET status = 'POSTED', posted_by = p_user_id, posted_at = now()
     WHERE journal_entry_id = v_reversal_id;

    UPDATE finance.journal_entries
       SET status = 'REVERSED'
     WHERE journal_entry_id = p_journal_entry_id;

    RETURN v_reversal_id;
END $$;

-- ---------------------------------------------------------------------------
-- 10. Append-only stock and costing ledgers.
-- ---------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION inventory.reject_ledger_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION '% is append-only; post a compensating movement instead', TG_TABLE_NAME;
END $$;
DROP TRIGGER IF EXISTS trg_stock_movements_append_only ON inventory.stock_movements;
CREATE TRIGGER trg_stock_movements_append_only
BEFORE UPDATE OR DELETE ON inventory.stock_movements
FOR EACH ROW EXECUTE FUNCTION inventory.reject_ledger_mutation();
DROP TRIGGER IF EXISTS trg_mwa_cost_ledger_append_only ON inventory.mwa_cost_ledger;
CREATE TRIGGER trg_mwa_cost_ledger_append_only
BEFORE UPDATE OR DELETE ON inventory.mwa_cost_ledger
FOR EACH ROW EXECUTE FUNCTION inventory.reject_ledger_mutation();

-- ---------------------------------------------------------------------------
-- 11. Helpful read models for filters and management reports.
-- ---------------------------------------------------------------------------
CREATE OR REPLACE VIEW catalog.v_supplier_product_catalog AS
SELECT sp.supplier_id, e.name AS supplier_name, p.product_id, p.product_code,
       p.name AS product_name, sp.supplier_product_code, sp.last_purchase_price,
       sp.lead_time_days, sp.is_preferred, sp.is_active
FROM catalog.supplier_products sp
JOIN catalog.products p USING (product_id)
LEFT JOIN party.business_entities e ON e.entity_id = sp.supplier_id;

CREATE OR REPLACE VIEW catalog.v_supplier_products_by_category AS
SELECT sp.supplier_id, e.name AS supplier_name, p.product_id, p.product_code,
       p.name AS product_name, c.category_id, c.code AS category_code,
       c.name AS category_name, sp.is_preferred, sp.is_active
FROM catalog.supplier_products sp
JOIN catalog.products p ON p.product_id = sp.product_id
JOIN catalog.product_category_assignments a ON a.product_id = p.product_id
JOIN catalog.product_categories c ON c.category_id = a.category_id
LEFT JOIN party.business_entities e ON e.entity_id = sp.supplier_id;

CREATE OR REPLACE VIEW pricing.v_effective_customer_prices AS
SELECT customer_id, product_id, product_unit_id, price_kind, price,
       effective_from, effective_to
FROM pricing.customer_product_price_overrides
WHERE effective_from <= now()
  AND (effective_to IS NULL OR effective_to > now());

CREATE OR REPLACE VIEW inventory.v_reservations AS
SELECT
    r.reservation_id,
    r.reservation_number,
    r.customer_id,
    r.reservation_date,
    r.status,
    r.payment_status,
    r.expiry_date,
    r.total_amount,
    r.paid_amount,
    r.remaining_amount,
    r.notes,
    r.created_by,
    r.confirmed_by,
    r.collected_at,
    r.created_at,
    r.updated_at,
    r.version,
    rl.product_id,
    rl.unit_id,
    rl.quantity,
    rl.collected_quantity,
    r.sales_order_id,
    r.confirmed_at,
    rl.requested_quantity,
    rl.reserved_quantity,
    rl.backordered_quantity,
    rl.sales_order_line_id
FROM inventory.stock_reservations r
JOIN inventory.stock_reservation_lines rl
    ON rl.reservation_id = r.reservation_id;

CREATE OR REPLACE VIEW inventory.v_mwa_inventory_valuation AS
SELECT product_id, warehouse_id, base_unit_id, quantity_on_hand,
       average_unit_cost, inventory_value, updated_at
FROM inventory.moving_average_cost;

-- Aggregate only: suitable for an owner dashboard that shows inventory value
-- without exposing SKU-level valuation details.
CREATE OR REPLACE VIEW inventory.v_total_inventory_value_by_warehouse AS
SELECT warehouse_id, sum(inventory_value)::NUMERIC(19,4) AS total_inventory_value,
       max(updated_at) AS last_valuation_update
FROM inventory.moving_average_cost
GROUP BY warehouse_id;

CREATE INDEX IF NOT EXISTS ix_purchase_receipt_line_invoice_line
    ON inventory.warehouse_receipt_lines(purchase_invoice_line_id);
CREATE INDEX IF NOT EXISTS ix_receipts_purchase_invoice
    ON inventory.warehouse_receipts(purchase_invoice_id, received_at);

COMMIT;
