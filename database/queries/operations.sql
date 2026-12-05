-- All examples are templates: execute the whole business operation in one transaction.
-- Customer / supplier
INSERT INTO party.business_entities(entity_code,entity_type,legal_name,display_name,name,email) VALUES ('CUST-001','ORGANIZATION','Acme Customer','Acme Customer','Acme Customer','ar@acme.example') RETURNING entity_id;
INSERT INTO party.entity_roles(entity_id,role_code) VALUES (:entity_id,'CUSTOMER');
INSERT INTO party.customer_profiles(entity_id,credit_limit,payment_terms_days) VALUES (:entity_id,10000,30);
INSERT INTO party.business_entities(entity_code,entity_type,legal_name,display_name,name,email) VALUES ('SUP-001','ORGANIZATION','Global Supplier','Global Supplier','Global Supplier','ap@global.example') RETURNING entity_id;
INSERT INTO party.entity_roles(entity_id,role_code) VALUES (:entity_id,'SUPPLIER');
INSERT INTO party.supplier_profiles(entity_id,credit_limit,payment_terms_days) VALUES (:entity_id,50000,45);

-- Product and a price history row (never update an old price)
INSERT INTO catalog.products(product_code,barcode,name,category_id,brand_id,base_unit_id) VALUES ('SKU-001','0123456789012','Example Product',:category_id,:brand_id,:base_unit_id) RETURNING product_id;
INSERT INTO catalog.product_units(product_id,unit_id,conversion_factor,is_default_sales_unit,is_default_purchase_unit) VALUES (:product_id,:unit_id,1,true,true);
INSERT INTO pricing.product_prices(price_list_id,product_id,product_unit_id,price,effective_from) VALUES (:price_list_id,:product_id,:product_unit_id,25.0000,now());

-- Receive stock: receipt confirmation, balance lock/update, movement and outbox are one transaction.
BEGIN;
SELECT stock_balance_id FROM inventory.stock_balances WHERE product_id=:product_id AND unit_id=:unit_id AND warehouse_id=:warehouse_id AND location_id=:location_id AND batch_id IS NOT DISTINCT FROM :batch_id FOR UPDATE;
UPDATE inventory.stock_balances SET quantity_on_hand=quantity_on_hand+:qty,version=version+1,updated_at=now() WHERE stock_balance_id=:stock_balance_id;
INSERT INTO inventory.stock_movements(product_id,unit_id,warehouse_id,location_id,batch_id,movement_type,quantity_delta,reference_type,reference_id,performed_by) VALUES(:product_id,:unit_id,:warehouse_id,:location_id,:batch_id,'PURCHASE_RECEIPT',:qty,'WAREHOUSE_RECEIPT',:receipt_id,:user_id);
INSERT INTO integration.outbox_events(aggregate_type,aggregate_id,event_type,payload) VALUES('WAREHOUSE_RECEIPT',:receipt_id,'WarehouseReceiptConfirmed',jsonb_build_object('receipt_id',:receipt_id)); COMMIT;

-- Safe sale: lock, verify, decrement, movement, invoice event.
BEGIN;
SELECT stock_balance_id,quantity_on_hand,quantity_reserved FROM inventory.stock_balances WHERE stock_balance_id=:stock_balance_id FOR UPDATE;
-- Application aborts if quantity_on_hand-quantity_reserved < :qty.
UPDATE inventory.stock_balances SET quantity_on_hand=quantity_on_hand-:qty,version=version+1,updated_at=now() WHERE stock_balance_id=:stock_balance_id AND quantity_on_hand-quantity_reserved>=:qty;
INSERT INTO inventory.stock_movements(product_id,unit_id,warehouse_id,location_id,batch_id,movement_type,quantity_delta,reference_type,reference_id,performed_by) VALUES(:product_id,:unit_id,:warehouse_id,:location_id,:batch_id,'SALE',-:qty,'SALES_INVOICE',:invoice_id,:user_id);
INSERT INTO integration.outbox_events(aggregate_type,aggregate_id,event_type,payload) VALUES('SALES_INVOICE',:invoice_id,'SalesInvoiceConfirmed',jsonb_build_object('invoice_id',:invoice_id)); COMMIT;

-- Reservation / release (lock every affected balance in stable stock_balance_id order)
BEGIN;
SELECT stock_balance_id,quantity_on_hand,quantity_reserved FROM inventory.stock_balances WHERE stock_balance_id=:stock_balance_id FOR UPDATE;
UPDATE inventory.stock_balances SET quantity_reserved=quantity_reserved+:qty,version=version+1 WHERE stock_balance_id=:stock_balance_id AND quantity_on_hand-quantity_reserved>=:qty;
INSERT INTO inventory.stock_movements(product_id,unit_id,warehouse_id,location_id,batch_id,movement_type,quantity_delta,reference_type,reference_id,performed_by) VALUES(:product_id,:unit_id,:warehouse_id,:location_id,:batch_id,'RESERVATION',:qty,'RESERVATION',:reservation_id,:user_id);
-- Release uses the same lock and quantity_reserved=quantity_reserved-:qty, then movement type RELEASE_RESERVATION.
COMMIT;

-- Payment and allocation: lock payment and all target documents, validate remaining amount, then insert both rows.
BEGIN;
SELECT amount FROM finance.payments WHERE payment_id=:payment_id FOR UPDATE;
SELECT COALESCE(sum(amount),0) FROM finance.payment_allocations WHERE payment_id=:payment_id FOR UPDATE;
INSERT INTO finance.payment_allocations(payment_id,document_type,document_id,amount) VALUES(:payment_id,'SALES_INVOICE',:invoice_id,:amount);
INSERT INTO finance.cash_transactions(cash_account_id,transaction_type,amount,direction,reference_type,reference_id,created_by) VALUES(:cash_account_id,'CUSTOMER_PAYMENT',:amount,'C','PAYMENT',:payment_id,:user_id); COMMIT;

-- Returns/refunds: confirm return and create a separate refund only when approved.
INSERT INTO returns.returns(return_number,return_type,source_type,source_id,entity_id,created_by) VALUES(:return_number,'CUSTOMER','SALES_INVOICE',:invoice_id,:customer_id,:user_id) RETURNING return_id;
INSERT INTO returns.refunds(return_id,refund_type,amount) VALUES(:return_id,'CASH',:amount);

-- Common reporting
SELECT * FROM inventory.v_low_stock ORDER BY product_code;
SELECT * FROM inventory.v_current_stock WHERE product_id=:product_id;
SELECT * FROM sales.v_invoice_outstanding WHERE customer_id=:customer_id;
SELECT * FROM finance.v_customer_statement WHERE entity_id=:customer_id ORDER BY statement_date;
SELECT * FROM finance.v_supplier_statement WHERE entity_id=:supplier_id ORDER BY statement_date;
UPDATE sales.sales_invoices SET status='CANCELLED',version=version+1,updated_at=now() WHERE sales_invoice_id=:invoice_id AND status='DRAFT';
INSERT INTO audit.audit_logs(user_id,action,entity_type,entity_id,old_values,new_values,reason,correlation_id) VALUES(:user_id,'STATUS_CHANGE','sales.sales_invoices',:invoice_id,:old_json,:new_json,:reason,:correlation_id);
INSERT INTO integration.outbox_events(aggregate_type,aggregate_id,event_type,payload) VALUES('SALES_INVOICE',:invoice_id,'SalesInvoiceCancelled',:payload);

-- ============================================================================
-- ADDITIVE WORKFLOWS (Database Design v1.0 alignment)
-- These are transaction templates. Bind all parameters and commit only after
-- the application has checked every affected-row count and business rule.
-- ============================================================================

-- A. Multi-category product + multiple barcodes + supplier association.
-- The legacy product insert above sets the primary category; use this section
-- to add additional categories. products.category_id and products.barcode are kept for legacy compatibility;
-- new workflows should write to the relation tables as well.
INSERT INTO catalog.product_category_assignments(product_id, category_id, is_primary)
VALUES (:product_id, :additional_category_id, false)
ON CONFLICT (product_id, category_id) DO NOTHING;
INSERT INTO catalog.product_barcodes(product_id, product_unit_id, barcode, barcode_type, is_primary)
VALUES (:product_id, :product_unit_id, :barcode, 'EAN13', false);
UPDATE catalog.supplier_products SET is_preferred = false
WHERE product_id = :product_id AND supplier_id <> :supplier_id;
INSERT INTO catalog.supplier_products(supplier_id, product_id, supplier_product_code, is_preferred)
VALUES (:supplier_id, :product_id, :supplier_product_code, true)
ON CONFLICT (supplier_id, product_id) DO UPDATE
SET supplier_product_code = EXCLUDED.supplier_product_code,
    is_preferred = EXCLUDED.is_preferred,
    is_active = true,
    updated_at = now();

-- B. Set invoice percentage and distribute it proportionally across purchase
-- lines after line discounts. Free quantity receives the same effective unit
-- cost as paid quantity; the view divides net cost by paid + bonus quantity.
BEGIN;
UPDATE procurement.purchase_invoices
   SET discount_percent = :discount_percent,
       updated_at = now()
 WHERE purchase_invoice_id = :purchase_invoice_id;
SELECT procurement.allocate_purchase_invoice_discount(:purchase_invoice_id);
SELECT *
FROM procurement.v_purchase_line_effective_cost
WHERE purchase_invoice_id = :purchase_invoice_id;
COMMIT;

-- C. Receive a partial delivery. The source invoice line is retained on each
-- receipt line; a product/expiry bucket is shared by receipts, while source
-- provenance (supplier and optional supplier lot) stays separate.
BEGIN;
SELECT procurement.allocate_purchase_invoice_discount(:purchase_invoice_id);
SELECT inventory.get_or_create_expiry_batch(:product_id, :expiry_date) AS batch_id;
-- Use the returned batch_id in the following inserts.
INSERT INTO inventory.warehouse_receipt_lines(
    receipt_id, product_id, unit_id, quantity, bonus_quantity, batch_id,
    expiry_date, purchase_price, discount, purchase_invoice_line_id,
    supplier_lot_number, manufacture_date
) VALUES (
    :receipt_id, :product_id, :unit_id, :received_paid_qty, :received_bonus_qty,
    :batch_id, :expiry_date, :purchase_unit_price, :line_discount,
    :purchase_invoice_line_id, :supplier_lot_number, :manufacture_date
) RETURNING receipt_line_id;
-- Create/lock the physical balance row before updating it.
INSERT INTO inventory.stock_balances(
    product_id, unit_id, warehouse_id, location_id, batch_id,
    quantity_on_hand, quantity_reserved
) VALUES (
    :product_id, :unit_id, :warehouse_id, :location_id, :batch_id,
    :received_paid_qty + :received_bonus_qty, 0
)
ON CONFLICT (product_id, unit_id, warehouse_id, location_id, batch_id)
DO UPDATE SET quantity_on_hand = inventory.stock_balances.quantity_on_hand
                                  + EXCLUDED.quantity_on_hand,
              version = inventory.stock_balances.version + 1,
              updated_at = now();
INSERT INTO inventory.stock_movements(
    product_id, unit_id, warehouse_id, location_id, batch_id,
    movement_type, quantity_delta, reference_type, reference_id, performed_by
) VALUES (
    :product_id, :unit_id, :warehouse_id, :location_id, :batch_id,
    'PURCHASE_RECEIPT', :received_paid_qty + :received_bonus_qty,
    'WAREHOUSE_RECEIPT', :receipt_id, :user_id
) RETURNING movement_id;
-- Fetch the effective unit cost from the purchase line view, then pass the
-- total line cost allocated to this receipt. For a partial receipt, multiply
-- effective_unit_cost by this receipt's paid + bonus quantity.
SELECT effective_unit_cost
FROM procurement.v_purchase_line_effective_cost
WHERE purchase_invoice_line_id = :purchase_invoice_line_id;
SELECT inventory.apply_mwa_receipt(
    :product_id, :warehouse_id, :unit_id,
    :received_paid_qty + :received_bonus_qty,
    :effective_unit_cost * (:received_paid_qty + :received_bonus_qty),
    'WAREHOUSE_RECEIPT', :receipt_id, :movement_id, :user_id
);
UPDATE inventory.inventory_batches
SET source_purchase_invoice_line_id = COALESCE(source_purchase_invoice_line_id, :purchase_invoice_line_id),
    supplier_id = COALESCE(supplier_id, :supplier_id),
    first_received_at = COALESCE(first_received_at, now())
WHERE batch_id = :batch_id;
INSERT INTO inventory.batch_receipt_sources(
    batch_id, receipt_line_id, supplier_id, purchase_invoice_line_id,
    supplier_lot_number, quantity_received, unit_id, effective_unit_cost
) VALUES (
    :batch_id, :receipt_line_id, :supplier_id, :purchase_invoice_line_id,
    :supplier_lot_number, :received_paid_qty + :received_bonus_qty,
    :unit_id, :effective_unit_cost
);
INSERT INTO integration.outbox_events(aggregate_type, aggregate_id, event_type, payload)
VALUES ('WAREHOUSE_RECEIPT', :receipt_id, 'WarehouseReceiptConfirmed',
        jsonb_build_object('receipt_id', :receipt_id));
COMMIT;

-- D. Reserve only physically available stock for a confirmed sales-order line.
-- Lock the order line and candidate balances first. Create the reservation header
-- only after the application has found a positive allocation, and create it once
-- for this reservation (then reuse :reservation_id across FEFO batch allocations).
-- If no stock is available, leave only the sales-order line as a backorder.
-- quantity_on_hand is not reduced by a reservation.
BEGIN;
SELECT sales_order_line_id, requested_quantity, reserved_quantity, fulfilled_quantity
FROM sales.sales_order_lines
WHERE sales_order_line_id = :sales_order_line_id
FOR UPDATE;
SELECT stock_balance_id, quantity_on_hand, quantity_reserved
FROM inventory.stock_balances
WHERE product_id = :product_id
  AND unit_id = :unit_id
  AND warehouse_id = :warehouse_id
  AND location_id = :location_id
  AND batch_id IS NOT DISTINCT FROM :batch_id
FOR UPDATE;
-- The application computes :reserved_now = LEAST(open_backorder, on_hand-reserved).
-- Only when :reserved_now > 0, create the header once:
INSERT INTO inventory.stock_reservations(
    reservation_number, customer_id, sales_order_id, reservation_date,
    status, created_by, confirmed_by, confirmed_at
) VALUES (
    :reservation_number, :customer_id, :sales_order_id, CURRENT_DATE,
    'CONFIRMED', :user_id, :user_id, now()
) RETURNING reservation_id;
-- Execute the following allocation statements only when :reserved_now > 0.
UPDATE inventory.stock_balances
SET quantity_reserved = quantity_reserved + :reserved_now,
    version = version + 1,
    updated_at = now()
WHERE stock_balance_id = :stock_balance_id
  AND quantity_on_hand - quantity_reserved >= :reserved_now;
INSERT INTO inventory.stock_reservation_lines(
    reservation_id, product_id, unit_id, warehouse_id, location_id, batch_id,
    quantity, requested_quantity, reserved_quantity, sales_order_line_id
) VALUES (
    :reservation_id, :product_id, :unit_id, :warehouse_id, :location_id,
    :batch_id, :reserved_now, :reserved_now, :reserved_now,
    :sales_order_line_id
);
UPDATE sales.sales_order_lines
SET reserved_quantity = reserved_quantity + :reserved_now
WHERE sales_order_line_id = :sales_order_line_id
  AND reserved_quantity + fulfilled_quantity + :reserved_now <= requested_quantity;
SELECT sales.refresh_order_status(:sales_order_id);
-- Backorder queue is FIFO by confirmed_at, then order/line id.
SELECT * FROM sales.get_fifo_backorder_candidates(:warehouse_id, :product_id, 100);
-- If candidates are returned, reserve newly received stock against them in this order.
COMMIT;

-- E. Physical issue must use FEFO: earliest non-null expiry first, then batch id.
-- Lock candidate balance rows in a stable order and take only available stock.
BEGIN;
SELECT s.stock_balance_id, s.product_id, s.unit_id, s.warehouse_id,
       s.location_id, s.batch_id, b.expiry_date,
       s.quantity_on_hand, s.quantity_reserved,
       s.quantity_on_hand - s.quantity_reserved AS quantity_available
FROM inventory.stock_balances s
LEFT JOIN inventory.inventory_batches b ON b.batch_id = s.batch_id
WHERE s.product_id = :product_id
  AND s.unit_id = :unit_id
  AND s.warehouse_id = :warehouse_id
  AND s.quantity_on_hand - s.quantity_reserved > 0
ORDER BY b.expiry_date ASC NULLS LAST, s.batch_id, s.stock_balance_id
FOR UPDATE OF s;
-- The service allocates across the locked rows in this order. For each selected
-- batch: decrement on-hand, append one SALE movement, and call apply_mwa_issue.
UPDATE inventory.stock_balances
SET quantity_on_hand = quantity_on_hand - :allocated_qty,
    version = version + 1,
    updated_at = now()
WHERE stock_balance_id = :stock_balance_id
  AND quantity_on_hand - quantity_reserved >= :allocated_qty;
INSERT INTO inventory.stock_movements(
    product_id, unit_id, warehouse_id, location_id, batch_id,
    movement_type, quantity_delta, reference_type, reference_id, performed_by
) VALUES (
    :product_id, :unit_id, :warehouse_id, :location_id, :batch_id,
    'SALE', -:allocated_qty, 'SALES_INVOICE', :invoice_id, :user_id
) RETURNING movement_id;
SELECT inventory.apply_mwa_issue(
    :product_id, :warehouse_id, :unit_id, :allocated_qty,
    'SALES_INVOICE', :invoice_id, :movement_id, :user_id
) AS cost_of_goods_sold;
COMMIT;

-- F. Price lookup: customer override first, then the default wholesale/retail
-- price list. All returned price rows are effective-dated.
SELECT COALESCE(
    (SELECT o.price
       FROM pricing.customer_product_price_overrides o
      WHERE o.customer_id = :customer_id
        AND o.product_id = :product_id
        AND o.product_unit_id = :product_unit_id
        AND o.price_kind = :price_kind
        AND o.effective_from <= now()
        AND (o.effective_to IS NULL OR o.effective_to > now())
      ORDER BY o.effective_from DESC LIMIT 1),
    (SELECT pp.price
       FROM pricing.product_prices pp
       JOIN pricing.price_lists pl USING (price_list_id)
      WHERE pl.code = :default_price_list_code
        AND pp.product_id = :product_id
        AND pp.product_unit_id = :product_unit_id
        AND pp.effective_from <= now()
        AND (pp.effective_to IS NULL OR pp.effective_to > now())
      ORDER BY pp.effective_from DESC LIMIT 1)
) AS effective_selling_price;

-- G. Non-product operating expenses (salary / rent / overhead) are posted as
-- finance expenses and must not be added to inventory MWA unit cost.
INSERT INTO finance.expenses(
    expense_number, expense_category_id, expense_date, description,
    amount, cash_account_id, created_by
) VALUES (
    :expense_number, :expense_category_id, :expense_date, :description,
    :amount, :cash_account_id, :user_id
) RETURNING expense_id;

-- H. Correct a posted journal through a balanced reversal, never by editing it.
SELECT finance.reverse_posted_journal(:journal_entry_id, :user_id, :reason)
AS reversal_journal_entry_id;


-- I. Cancellation approval: request approval before cancelling a confirmed
-- purchase/sales invoice; the backend notifies the accounting manager from
-- the outbox event and only proceeds after an APPROVED decision.
INSERT INTO finance.document_cancellation_requests(
    document_type, document_id, requested_by, reason
) VALUES (
    :document_type, :document_id, :user_id, :reason
) RETURNING cancellation_request_id;
INSERT INTO integration.outbox_events(aggregate_type, aggregate_id, event_type, payload)
VALUES ('DOCUMENT_CANCELLATION_REQUEST', :cancellation_request_id,
        'DocumentCancellationApprovalRequested',
        jsonb_build_object('request_id', :cancellation_request_id,
                           'document_type', :document_type,
                           'document_id', :document_id));


-- J. Fulfil quantities that were already reserved for an order. Decrease both
-- physical on-hand and reserved quantities, increase collected/fulfilled totals,
-- then record the stock issue at the current warehouse MWA.
BEGIN;
SELECT stock_balance_id, quantity_on_hand, quantity_reserved
FROM inventory.stock_balances
WHERE stock_balance_id = :stock_balance_id
FOR UPDATE;
UPDATE inventory.stock_balances
SET quantity_on_hand = quantity_on_hand - :fulfilled_qty,
    quantity_reserved = quantity_reserved - :fulfilled_qty,
    version = version + 1,
    updated_at = now()
WHERE stock_balance_id = :stock_balance_id
  AND quantity_on_hand >= :fulfilled_qty
  AND quantity_reserved >= :fulfilled_qty;
UPDATE inventory.stock_reservation_lines
SET reserved_quantity = reserved_quantity - :fulfilled_qty,
    collected_quantity = collected_quantity + :fulfilled_qty
WHERE reservation_line_id = :reservation_line_id
  AND reserved_quantity >= :fulfilled_qty;
UPDATE sales.sales_order_lines
SET reserved_quantity = reserved_quantity - :fulfilled_qty,
    fulfilled_quantity = fulfilled_quantity + :fulfilled_qty
WHERE sales_order_line_id = :sales_order_line_id
  AND reserved_quantity >= :fulfilled_qty;
SELECT sales.refresh_order_status(:sales_order_id);
INSERT INTO inventory.stock_movements(
    product_id, unit_id, warehouse_id, location_id, batch_id,
    movement_type, quantity_delta, reference_type, reference_id, performed_by
) VALUES (
    :product_id, :unit_id, :warehouse_id, :location_id, :batch_id,
    'SALE', -:fulfilled_qty, 'SALES_ORDER', :sales_order_id, :user_id
) RETURNING movement_id;
SELECT inventory.apply_mwa_issue(
    :product_id, :warehouse_id, :unit_id, :fulfilled_qty,
    'SALES_ORDER', :sales_order_id, :movement_id, :user_id
);
COMMIT;
