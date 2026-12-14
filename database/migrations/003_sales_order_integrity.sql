BEGIN;

-- ------------------------------------------------------------
-- 1. Only eligible stock should appear in the FEFO availability view.
-- Expiry-required products must have a batch with a non-expired date.
-- Products that do not require expiry tracking may use untracked stock.
-- ------------------------------------------------------------

CREATE OR REPLACE VIEW inventory.v_fefo_available_stock AS
SELECT
    s.stock_balance_id,
    s.product_id,
    s.unit_id,
    s.warehouse_id,
    s.location_id,
    s.batch_id,
    b.expiry_date,
    s.quantity_on_hand,
    s.quantity_reserved,
    (s.quantity_on_hand - s.quantity_reserved) AS quantity_available
FROM inventory.stock_balances s
JOIN catalog.products p
    ON p.product_id = s.product_id
LEFT JOIN inventory.inventory_batches b
    ON b.batch_id = s.batch_id
WHERE s.quantity_on_hand - s.quantity_reserved > 0
  AND (
      p.expiry_required = FALSE
      OR (
          s.batch_id IS NOT NULL
          AND b.expiry_date IS NOT NULL
          AND b.expiry_date >= CURRENT_DATE
      )
  );


-- ------------------------------------------------------------
-- 2. Draft orders must not appear in the operational backorder queue.
-- Preserve the existing view columns and their order.
-- ------------------------------------------------------------

CREATE OR REPLACE VIEW sales.v_open_backorders AS
SELECT
    o.sales_order_id,
    o.order_number,
    o.customer_id,
    o.warehouse_id,
    o.order_date,
    o.confirmed_at,
    o.status,
    l.sales_order_line_id,
    l.product_id,
    l.unit_id,
    l.requested_quantity,
    l.reserved_quantity,
    l.fulfilled_quantity,
    l.open_backordered_quantity AS backordered_quantity
FROM sales.sales_orders o
JOIN sales.sales_order_lines l
    USING (sales_order_id)
WHERE l.open_backordered_quantity > 0
  AND o.status IN (
      'CONFIRMED',
      'PARTIALLY_RESERVED',
      'BACKORDERED',
      'PARTIALLY_FULFILLED'
  );


-- ------------------------------------------------------------
-- 3. Add missing relational constraints without deleting data.
-- NOT VALID is followed by VALIDATE inside this transaction.
-- ------------------------------------------------------------

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'sales.sales_orders'::regclass
          AND conname = 'fk_sales_orders_customer'
    ) THEN
        ALTER TABLE sales.sales_orders
            ADD CONSTRAINT fk_sales_orders_customer
            FOREIGN KEY (customer_id)
            REFERENCES party.business_entities(entity_id)
            NOT VALID;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'sales.sales_orders'::regclass
          AND conname = 'fk_sales_orders_warehouse'
    ) THEN
        ALTER TABLE sales.sales_orders
            ADD CONSTRAINT fk_sales_orders_warehouse
            FOREIGN KEY (warehouse_id)
            REFERENCES inventory.warehouses(warehouse_id)
            NOT VALID;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'sales.sales_orders'::regclass
          AND conname = 'fk_sales_orders_created_by'
    ) THEN
        ALTER TABLE sales.sales_orders
            ADD CONSTRAINT fk_sales_orders_created_by
            FOREIGN KEY (created_by)
            REFERENCES identity.users(user_id)
            NOT VALID;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'sales.sales_orders'::regclass
          AND conname = 'fk_sales_orders_confirmed_by'
    ) THEN
        ALTER TABLE sales.sales_orders
            ADD CONSTRAINT fk_sales_orders_confirmed_by
            FOREIGN KEY (confirmed_by)
            REFERENCES identity.users(user_id)
            NOT VALID;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'sales.sales_order_lines'::regclass
          AND conname = 'fk_sales_order_lines_product'
    ) THEN
        ALTER TABLE sales.sales_order_lines
            ADD CONSTRAINT fk_sales_order_lines_product
            FOREIGN KEY (product_id)
            REFERENCES catalog.products(product_id)
            NOT VALID;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'sales.sales_order_lines'::regclass
          AND conname = 'fk_sales_order_lines_unit'
    ) THEN
        ALTER TABLE sales.sales_order_lines
            ADD CONSTRAINT fk_sales_order_lines_unit
            FOREIGN KEY (unit_id)
            REFERENCES catalog.units(unit_id)
            NOT VALID;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'inventory.stock_reservations'::regclass
          AND conname = 'fk_stock_reservations_sales_order'
    ) THEN
        ALTER TABLE inventory.stock_reservations
            ADD CONSTRAINT fk_stock_reservations_sales_order
            FOREIGN KEY (sales_order_id)
            REFERENCES sales.sales_orders(sales_order_id)
            NOT VALID;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'inventory.stock_reservation_lines'::regclass
          AND conname = 'fk_stock_reservation_lines_sales_order_line'
    ) THEN
        ALTER TABLE inventory.stock_reservation_lines
            ADD CONSTRAINT fk_stock_reservation_lines_sales_order_line
            FOREIGN KEY (sales_order_line_id)
            REFERENCES sales.sales_order_lines(sales_order_line_id)
            NOT VALID;
    END IF;
END $$;


ALTER TABLE sales.sales_orders
    VALIDATE CONSTRAINT fk_sales_orders_customer;
ALTER TABLE sales.sales_orders
    VALIDATE CONSTRAINT fk_sales_orders_warehouse;
ALTER TABLE sales.sales_orders
    VALIDATE CONSTRAINT fk_sales_orders_created_by;
ALTER TABLE sales.sales_orders
    VALIDATE CONSTRAINT fk_sales_orders_confirmed_by;

ALTER TABLE sales.sales_order_lines
    VALIDATE CONSTRAINT fk_sales_order_lines_product;
ALTER TABLE sales.sales_order_lines
    VALIDATE CONSTRAINT fk_sales_order_lines_unit;

ALTER TABLE inventory.stock_reservations
    VALIDATE CONSTRAINT fk_stock_reservations_sales_order;

ALTER TABLE inventory.stock_reservation_lines
    VALIDATE CONSTRAINT fk_stock_reservation_lines_sales_order_line;


CREATE INDEX IF NOT EXISTS ix_stock_reservations_sales_order
    ON inventory.stock_reservations(sales_order_id)
    WHERE sales_order_id IS NOT NULL;


COMMIT;
