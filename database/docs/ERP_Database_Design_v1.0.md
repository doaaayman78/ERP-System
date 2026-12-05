# ERP Database Design v1.0

**Document ID:** ERP-DBD-001  
**Version:** 1.0  
**Status:** Design baseline for implementation  
**Date:** 28 November 2026  
**Database:** PostgreSQL 16  
**Currency:** EGP only in release 1  
**Scope:** Core ERP database for Inventory, Purchasing, Sales, Returns, and Finance

---

## 1. Purpose and design principles

This document defines the proposed relational database design for the ERP replacement system. It is the implementation baseline for schema migrations, backend services, reporting, and legacy-data migration. It is not evidence that the current repository schema has already been changed.

The design is based on the agreed business requirements and the decisions listed in Section 2. It intentionally separates operational documents, inventory quantities, inventory valuation, and accounting entries so that each can be audited and reconciled.

### 1.1 Design principles

1. **PostgreSQL as the system of record.** Use PostgreSQL 16 and versioned schema migrations. Do not maintain a hand-edited production schema as the only source of truth.
2. **Document-led operations.** Stock and financial effects originate from approved/posted business documents. Do not update stock or balances directly from UI screens.
3. **Append-only history for consequential events.** Posted invoices, stock movements, cost ledger entries, journal entries, and audit events are immutable. Corrections use cancellation/reversal documents.
4. **Snapshot historical commercial facts.** Invoice lines preserve the product name, unit, quantity, and price as they were at the time of the transaction, even when current catalog data changes.
5. **Traceability.** Every stock movement must point to its source document and user/time audit context. Receipt sources remain traceable even when compatible expiry batches are consolidated.
6. **Separate quantity from value.** Stock balances answer how much exists; the inventory cost ledger answers how that stock is valued.
7. **Least privilege.** Sensitive cost, margin, payroll, and finance information is protected by role-based permissions and backend authorization.
8. **No hard deletion of operational master data.** Products, suppliers, customers, users, and categories are deactivated/archived rather than deleted once referenced.
9. **Explicit business rules.** Constraints that can be safely enforced in SQL should be database constraints; cross-row and workflow rules must also be enforced transactionally in backend services.
10. **No AI in release 1.** The schema should support future analytics/ML but no AI workflow is part of this database release.

## 2. Confirmed decisions and scope boundaries

| Area | Confirmed decision |
|---|---|
| Database | PostgreSQL 16 |
| Currency | EGP only in release 1; monetary columns use `NUMERIC`, not floating point |
| Product brand | Exactly one brand per SKU; `brand_id` is mandatory |
| Product categories | Many-to-many; categories are flat/non-hierarchical in release 1 |
| Branches | Branch implementation is deferred; do not introduce branch workflows now. Keep warehouse ownership and document structure extensible |
| Units | Product-specific units and conversion factors; cartons are common, pieces are supported where configured |
| Barcodes | Multiple barcodes; barcode belongs to a product unit; active barcode value is globally unique |
| Supplier representative | External contact, not an internal application user; one contact may represent more than one supplier |
| Batch grouping | One batch bucket per product and expiry date; receipts from different deliveries can contribute to the same batch |
| Batch provenance | Keep every receipt source in a separate provenance table |
| Expiry | Expiry is tracked at batch level; expiry-less products need an explicit product policy |
| Costing | Moving Weighted Average (MWA) per product per warehouse |
| Reservations | Reservations reduce available stock, not physical on-hand stock |
| Deposit | Optional reservation deposit; separate from sales invoice and treated as a liability until applied or refunded |
| Purchase order | Not mandatory before receiving a supplier invoice/delivery |
| Partial receiving | Supported; receipt lines reference purchase invoice lines and cumulative received quantity is controlled |
| Invoice discount | Purchase invoice discount is a percentage of invoice gross total, allocated proportionally across lines |
| Free quantity | Recorded separately per purchase line; its cost is absorbed by paid plus free units of that same product line |
| General expenses | Transport, loading, salaries, rent, utilities, and other overhead do not enter product purchase cost |
| Accounting | Double-entry journal; posting validates balance; posted journals are immutable and corrected by reversal |
| Data migration | Preserve legacy invoice numbers and references; old system remains read-only after cutover |

### 2.1 Deferred or policy decisions

These points require business confirmation before the corresponding workflows are finalized. The schema must not silently guess them:

- Whether an expiry date may be null only for products explicitly marked `expiry_required = false` (recommended).
- Whether over-receipt is always blocked or can be allowed with manager approval and a recorded reason (recommended: block by default; controlled exception).
- Opening inventory quantity and opening inventory value used to seed warehouse-level MWA.
- Return valuation policy where the original cost layer is unavailable or the return is accepted into a different warehouse.
- Whether bank accounts are operationally used in release 1, in addition to cash drawers and transfer references.
- Deposit treatment on cancelled reservations (recommended default: refund; forfeiture requires explicit approval and policy).
- Backorder allocation priority (recommended FIFO by confirmed order timestamp, with an auditable manual override).
- Applicable tax treatment and whether tax is entered or calculated in release 1.
- Monetary rounding policy (recommended two decimal places for EGP postings; retain higher internal precision for allocations if required).
- Whether every stock quantity must be assigned to a storage location or whether warehouse-level/unlocated stock is allowed.
- Whether cancellation of an approved sales invoice requires the same approval level as purchase invoice cancellation.
- Supplier price-history semantics: the design stores effective-dated price observations. Confirm whether an observed supplier price is allowed to remain unchanged for long periods and how users identify a new price quote.

## 3. Logical schemas

Use PostgreSQL schemas to separate business domains. Table names below are logical names; implementation may prefix or qualify them as shown.

| Schema | Responsibility | Main entities |
|---|---|---|
| `identity` | Login, roles, permissions | users, roles, permissions, user_roles, role_permissions |
| `party` | Shared business parties and contacts | business_entities, customer_profiles, supplier_profiles, contacts, supplier_contacts, addresses |
| `catalog` | Products, brands, categories, units, barcodes | brands, products, product_categories, product_category_assignments, units, product_units, product_barcodes |
| `pricing` | Sales price lists and customer-specific prices | price_lists, product_prices, customer_price_list_assignments, customer_product_prices, quantity_price_tiers |
| `procurement` | Supplier sourcing and purchase documents | supplier_products, supplier_product_prices, purchase_invoices, purchase_invoice_lines |
| `inventory` | Warehouses, receipts, batches, movements, balances, valuation | warehouses, storage_locations, warehouse_receipts, warehouse_receipt_lines, inventory_batches, batch_receipt_sources, stock_balances, stock_movements, inventory_cost_states, inventory_cost_ledger, stock_counts, stock_transfers |
| `sales` | Orders, reservations, backorders, invoices, deposits | sales_orders, sales_order_lines, reservation_allocations, backorder_lines, reservation_deposits, sales_invoices, sales_invoice_lines |
| `returns` | Customer and supplier returns, inspection, refunds | returns, return_lines, return_inspections, refunds |
| `finance` | Payments, allocations, cash, journal, expenses, settlements | cash_accounts, payments, payment_allocations, cash_transactions, financial_accounts, journal_entries, journal_lines, expenses, expense_categories, third_party_settlements, third_party_settlement_lines |
| `audit` | Audit, approvals, attachments | audit_logs, approval_requests, attachments |
| `integration` | Legacy identifiers and migration control | migration_batches, migration_errors, external_references |
| `reporting` | Read-only reporting views/materialized views | customer balances, supplier balances, stock valuation, sales summaries |

## 4. Common database conventions

### 4.1 Primary keys and timestamps

- Use `BIGINT GENERATED BY DEFAULT AS IDENTITY` for internal numeric primary keys, or UUID if distributed/offline identity is required by the implementation. For the first single-server deployment, `BIGINT` is acceptable.
- Every mutable master/document header should have `created_at`, `created_by`, `updated_at`, `updated_by`.
- Use `TIMESTAMPTZ` for event timestamps, stored in UTC. The UI displays local business time.
- Use `DATE` for business dates such as invoice date and expiry date.
- Store document numbers as text with a separate internal primary key. A readable invoice number is not a database key.

### 4.2 Monetary and quantity precision

- Use `NUMERIC(18,2)` for EGP document amounts and posted journal amounts.
- Use `NUMERIC(18,6)` for unit costs and weighted-average costs.
- Use `NUMERIC(18,3)` for quantities where fractional units may be required; enforce whole-number quantities for units that do not support fractions at the service layer or with unit metadata.
- Never use `REAL` or `DOUBLE PRECISION` for money.
- Use `CHECK (amount >= 0)` on non-negative amount fields unless a signed amount is explicitly part of the ledger model.

### 4.3 Statuses

Prefer constrained text or lookup tables with stable codes. Common document lifecycle:

`DRAFT -> APPROVED (when required) -> POSTED -> REVERSED/CANCELLED`

A posted document must not be edited in place. A reversal must reference the original document and create compensating stock/finance events.

### 4.4 Referential integrity

- Use foreign keys for all normal relational references.
- Avoid polymorphic `source_type/source_id` as the only reference for financially or operationally critical documents. Use typed foreign keys or a source-document supertype with enforceable relationships.
- Use `ON DELETE RESTRICT` for referenced business records. Physical deletion is limited to unreferenced drafts or temporary records.
- Add indexes to all foreign-key columns used in joins and filters; PostgreSQL does not automatically create indexes on referencing columns.

## 5. Table design

The following is the logical table contract. Column lists describe important fields, not an instruction to omit standard audit timestamps or indexes. Exact SQL types and names may be normalized during implementation without changing the business rules.

### 5.1 `identity` schema

#### `identity.users`
- `user_id` PK
- `username` UNIQUE NOT NULL
- `password_hash` NOT NULL (server-side password hashing; never store clear text)
- `display_name` NOT NULL
- `is_active` NOT NULL DEFAULT true
- `last_login_at`
- audit timestamps/user references

When an employee leaves, suspend the account (`is_active = false`); do not delete it.

#### `identity.roles`
- `role_id` PK
- `role_code` UNIQUE NOT NULL
- `role_name` NOT NULL
- `description`
- `is_active`

#### `identity.permissions`
- `permission_id` PK
- `permission_code` UNIQUE NOT NULL
- `description`

#### `identity.user_roles`
- PK (`user_id`, `role_id`)
- FK to users and roles

#### `identity.role_permissions`
- PK (`role_id`, `permission_id`)
- FK to roles and permissions

Authorization must be checked in backend services and not trusted to frontend visibility alone.

### 5.2 `party` schema

#### `party.business_entities`
One common party record can act as a customer, supplier, or both.
- `entity_id` PK
- `entity_code` UNIQUE NOT NULL
- `entity_name` NOT NULL
- `phone_primary`
- `address_text`
- `area`
- `credit_limit_egp` NUMERIC(18,2) NOT NULL DEFAULT 0
- `payment_terms_days`
- `is_active` NOT NULL DEFAULT true
- audit columns

#### `party.customer_profiles`
- `entity_id` PK/FK to business_entities
- `customer_type` (`RETAIL`, `WHOLESALE`, `KEY_TRADER`, `ONE_TIME`)
- `default_price_list_id` nullable FK to `pricing.price_lists`
- optional customer-specific notes

#### `party.supplier_profiles`
- `entity_id` PK/FK to business_entities
- `supplier_type` (`COMPANY`, `DISTRIBUTOR`, `TRADER`, `OTHER`)
- `payment_terms_days`
- `credit_limit_egp`
- `relationship_start_date`
- optional notes

#### `party.contacts`
External contact person:
- `contact_id` PK
- `contact_name` NOT NULL
- `phone`
- `email` optional
- `is_active`

#### `party.supplier_contacts`
- PK (`supplier_entity_id`, `contact_id`)
- FK `supplier_entity_id` to supplier profile/business entity
- FK `contact_id` to contacts
- `role_title`, `is_primary`, `valid_from`, `valid_to`
- A contact may be related to more than one supplier.
- Supplier representative is not linked to `identity.users`.

#### `party.entity_addresses` (optional for release 1)
- `address_id` PK
- `entity_id` FK
- `address_type`, `address_text`, `area`, `is_default`, `is_active`

**Integrity:** A business entity must have a customer profile, supplier profile, or both to be used in those roles. Enforce by service or a deferred constraint trigger.

### 5.3 `catalog` schema

#### `catalog.brands`
- `brand_id` PK
- `brand_name` UNIQUE NOT NULL
- `is_active`

#### `catalog.products`
One row represents one sellable SKU.
- `product_id` PK
- `product_code` UNIQUE NOT NULL
- `product_name` NOT NULL
- `brand_id` FK NOT NULL
- `base_unit_id` FK NOT NULL
- `expiry_required` BOOLEAN NOT NULL
- optional `weight`, `volume`, `product_type`, `country_of_origin`
- `is_active` NOT NULL DEFAULT true
- audit columns

A SKU has exactly one brand. Do not place multiple brand IDs on a product. Create separate SKUs if the same commercial item is sold under different brands.

#### `catalog.product_categories`
- `category_id` PK
- `category_name` UNIQUE NOT NULL
- `is_active`
- No parent category in release 1; categories are flat.

#### `catalog.product_category_assignments`
- PK (`product_id`, `category_id`)
- FKs to products and product_categories
- A product may have multiple categories; a category may contain many products.

#### `catalog.units`
- `unit_id` PK
- `unit_code` UNIQUE NOT NULL (e.g. `CARTON`, `PIECE`, `BAG`)
- `unit_name`
- `supports_fraction` BOOLEAN NOT NULL DEFAULT false

#### `catalog.product_units`
Defines the units in which a specific SKU can be purchased, stocked, or sold.
- `product_unit_id` PK
- `product_id` FK NOT NULL
- `unit_id` FK NOT NULL
- `conversion_to_base` NUMERIC(18,6) NOT NULL CHECK > 0
- `is_base_unit` BOOLEAN NOT NULL DEFAULT false
- `is_purchase_allowed`, `is_sale_allowed`
- `is_active`
- UNIQUE (`product_id`, `unit_id`)

Exactly one active base unit per product. The base unit has conversion factor 1. Example: if the base unit is piece and one carton contains 12 pieces, carton conversion is 12. If the business chooses carton as the product's base unit, conversions must consistently express each configured unit in cartons. Pick one convention globally; recommended technical base is the smallest stock-countable unit, with UI defaults favoring carton where appropriate.

#### `catalog.product_barcodes`
- `barcode_id` PK
- `product_unit_id` FK NOT NULL
- `barcode_value` TEXT NOT NULL
- `is_primary` BOOLEAN NOT NULL DEFAULT false
- `is_active` BOOLEAN NOT NULL DEFAULT true
- `valid_from`, `valid_to`
- UNIQUE active barcode value globally (partial unique index on `barcode_value` WHERE `is_active = true`)
- At most one active primary barcode per product unit (partial unique index)

Barcodes belong to a product unit, not just to the product, so carton and piece may scan differently.

### 5.4 `pricing` schema

#### `pricing.price_lists`
- `price_list_id` PK
- `price_list_code` UNIQUE
- `price_list_name`
- `customer_segment` (`RETAIL`, `WHOLESALE`, `KEY_TRADER`, `GENERAL`)
- `currency_code` constrained to `EGP`
- `is_active`

#### `pricing.product_prices`
- PK or unique key (`price_list_id`, `product_unit_id`, `valid_from`)
- `unit_price_egp` NUMERIC(18,2) CHECK >= 0
- `valid_from`, `valid_to`
- effective-dated history; do not overwrite old prices.

#### `pricing.customer_price_list_assignments`
- `entity_id` FK to customer profile
- `price_list_id` FK
- `valid_from`, `valid_to`
- customer-specific assigned list history

#### `pricing.customer_product_prices`
- customer + product unit + effective dates + `unit_price_egp`
- used for negotiated prices that override the default price list.

#### `pricing.quantity_price_tiers`
- product unit + price list/customer scope + min quantity + unit price
- enforce non-overlapping quantity ranges for the same scope and validity period in service logic or an exclusion constraint where feasible.

The backend resolves price in this order: active customer-product override, applicable quantity tier, assigned customer price list, default segment price list. Manual override is permission-controlled and records old/new price and reason. Selling below configured minimum price requires a warning and elevated permission; it does not modify cost.

### 5.5 `procurement` schema

#### `procurement.supplier_products`
- `supplier_product_id` PK
- `supplier_entity_id` FK to supplier profile
- `product_id` FK
- `supplier_item_code` optional
- `is_preferred`, `is_active`
- UNIQUE (`supplier_entity_id`, `product_id`)

Supports the same product being sourced from several suppliers and supplier/category/product filters.

#### `procurement.supplier_product_prices`
Append-only supplier price observations:
- `supplier_product_price_id` PK
- `supplier_product_id` FK
- `unit_id` or `product_unit_id` FK
- `price_egp` NUMERIC(18,6) CHECK >= 0
- `observed_at` TIMESTAMPTZ NOT NULL
- `effective_from`, `effective_to`
- `source_reference`, `notes`, `recorded_by`
- Do not overwrite old rows; close the previous validity period when a new confirmed quote replaces it. Purchase invoice line actual prices remain authoritative transaction facts.

#### `procurement.purchase_invoices`
- `purchase_invoice_id` PK
- `internal_document_no` UNIQUE NOT NULL
- `supplier_entity_id` FK NOT NULL
- `supplier_invoice_no`
- `invoice_date`, `due_date`
- `status` (`DRAFT`, `PENDING_APPROVAL`, `APPROVED`, `PARTIALLY_RECEIVED`, `RECEIVED`, `POSTED`, `CANCELLED`, `REVERSED`)
- `discount_percent` NUMERIC(7,4) DEFAULT 0 CHECK 0..100
- `gross_total_egp`, `discount_amount_egp`, `net_total_egp`
- `notes`
- audit columns

A purchase order is not required before the invoice. The model may later add optional purchase orders without changing receipt-to-invoice-line traceability.

#### `procurement.purchase_invoice_lines`
- `purchase_invoice_line_id` PK
- `purchase_invoice_id` FK NOT NULL
- `product_id` FK NOT NULL
- `product_unit_id` FK NOT NULL
- `product_name_snapshot`, `unit_name_snapshot`
- `paid_quantity` NUMERIC(18,3) NOT NULL CHECK >= 0
- `free_quantity` NUMERIC(18,3) NOT NULL DEFAULT 0 CHECK >= 0
- `unit_price_egp` NUMERIC(18,6) NOT NULL CHECK >= 0
- `gross_line_amount_egp`
- `allocated_invoice_discount_egp`
- `net_line_amount_egp`
- `expected_total_quantity` (normally paid + free; separate if supplier invoice quantities differ)
- `notes`

Invoice discount allocation:
`allocated_line_discount = invoice_discount_amount * gross_line_amount / invoice_gross_total`.
Apply deterministic rounding; assign any rounding remainder to the final eligible line so line allocations sum exactly to header discount.

Effective unit cost for the line:
`net_line_amount / (paid_quantity + free_quantity)`, converted to the product's technical base unit. General overhead is excluded. If a line has zero paid and zero free quantity, reject it.

### 5.6 `inventory` schema

#### `inventory.warehouses`
- `warehouse_id` PK
- `warehouse_code` UNIQUE NOT NULL
- `warehouse_name` NOT NULL
- `is_active`
- audit columns

No branch table is introduced in release 1. Warehouse structure should not hard-code a single warehouse.

#### `inventory.storage_locations`
- `location_id` PK
- `warehouse_id` FK
- `location_code`
- `location_name`
- `is_active`
- UNIQUE (`warehouse_id`, `location_code`)

#### `inventory.warehouse_receipts`
A physical receipt event against a supplier invoice.
- `receipt_id` PK
- `receipt_no` UNIQUE
- `purchase_invoice_id` FK NOT NULL
- `warehouse_id` FK NOT NULL
- `receipt_date`
- `status` (`DRAFT`, `POSTED`, `REVERSED`)
- `received_by`
- audit columns

#### `inventory.warehouse_receipt_lines`
- `receipt_line_id` PK
- `receipt_id` FK NOT NULL
- `purchase_invoice_line_id` FK NOT NULL
- `product_id` FK NOT NULL (must match invoice line)
- `product_unit_id` FK NOT NULL
- `received_quantity` NUMERIC(18,3) NOT NULL CHECK > 0
- `received_base_quantity` NUMERIC(18,6) NOT NULL CHECK > 0
- `expiry_date` DATE nullable only if product does not require expiry
- optional `supplier_lot_number`
- optional `location_id` FK
- `unit_cost_egp` NUMERIC(18,6) NOT NULL CHECK >= 0

A receipt line must reference the exact purchase invoice line it fulfills. The transaction locks the purchase invoice line, validates product/unit consistency, and checks cumulative posted received quantity. Over-receipt is blocked by default. If an exception is allowed, it requires manager approval, reason, and audit record.

#### `inventory.inventory_batches`
One expiry bucket per product and expiry date within the global catalog:
- `batch_id` PK
- `batch_number` UNIQUE generated internally
- `product_id` FK NOT NULL
- `expiry_date` DATE nullable only for `expiry_required = false`
- `created_at`
- UNIQUE (`product_id`, `expiry_date`) using PostgreSQL NULL semantics carefully (use `NULLS NOT DISTINCT` if one NULL bucket per product is intended, or a partial unique index).
- Do not require a user-entered supplier lot number.

Same product + same expiry date joins the same batch even when it arrives from different receipts. Batches are not supplier-specific.

#### `inventory.batch_receipt_sources`
Preserves provenance for each batch contribution:
- `batch_receipt_source_id` PK
- `batch_id` FK NOT NULL
- `receipt_line_id` FK NOT NULL
- `received_base_quantity` NUMERIC(18,6) NOT NULL CHECK > 0
- `remaining_base_quantity` NUMERIC(18,6) NOT NULL CHECK >= 0
- optional `supplier_lot_number`
- UNIQUE (`batch_id`, `receipt_line_id`)

This table makes the consolidated batch traceable back to every supplier receipt and invoice line. Consumption should decrement source quantities using a deterministic rule (FEFO first, then source order) when source-level traceability is required.

#### `inventory.stock_balances`
Current quantity by warehouse, product, batch, and optional storage location:
- `stock_balance_id` PK
- `warehouse_id` FK NOT NULL
- `product_id` FK NOT NULL
- `batch_id` FK NOT NULL
- `location_id` FK nullable
- `on_hand_base_quantity` NUMERIC(18,6) NOT NULL DEFAULT 0 CHECK >= 0
- `reserved_base_quantity` NUMERIC(18,6) NOT NULL DEFAULT 0 CHECK >= 0
- `available_base_quantity` generated or computed as `on_hand - reserved`
- UNIQUE over warehouse/product/batch/location (handle NULL location consistently)
- CHECK `reserved <= on_hand`

Available stock is not stored as an independently editable number. Use a generated column or a view. Reservations change reserved quantity only. Dispatch/issue decreases on-hand and reserved together as appropriate. Prevent negative available and on-hand quantities transactionally.

#### `inventory.stock_movements`
Append-only stock event log:
- `stock_movement_id` PK
- `warehouse_id`, `product_id`, `batch_id`, optional `location_id`
- `movement_type` (`RECEIPT`, `SALE_ISSUE`, `CUSTOMER_RETURN`, `SUPPLIER_RETURN`, `TRANSFER_IN`, `TRANSFER_OUT`, `DAMAGE`, `EXPIRY_WRITE_OFF`, `COUNT_ADJUSTMENT`, `OPENING_BALANCE`, `REVERSAL`)
- `quantity_delta_base` signed NUMERIC(18,6), non-zero
- `unit_cost_egp` and `extended_value_egp` where relevant
- `source_document_type` constrained code plus typed source FK where required
- `source_document_id` only supplemental; do not rely on the pair without validation
- `occurred_at`, `posted_at`, `posted_by`
- `reversal_of_movement_id` nullable FK
- `notes`

Posted movements are immutable. Corrections create reversal movements and replacement movements. Use a typed source reference or dedicated source-link tables so that audit and referential integrity remain enforceable.

#### `inventory.inventory_cost_states`
One Moving Weighted Average state per product per warehouse:
- PK (`warehouse_id`, `product_id`)
- `quantity_base` NUMERIC(18,6) NOT NULL CHECK >= 0
- `inventory_value_egp` NUMERIC(18,6) NOT NULL CHECK >= 0
- `moving_average_cost_egp` NUMERIC(18,6) NOT NULL CHECK >= 0
- `row_version` BIGINT NOT NULL DEFAULT 0
- `updated_at`
- Invariant: if quantity > 0, average cost = inventory value / quantity (within defined rounding tolerance); if quantity = 0, value and MWA are zero unless a deliberate policy says otherwise.

#### `inventory.inventory_cost_ledger`
Immutable valuation events:
- `cost_ledger_id` PK
- `warehouse_id`, `product_id`
- `stock_movement_id` FK UNIQUE or one-to-many when split valuation events are needed
- `event_type` (`RECEIPT`, `ISSUE`, `TRANSFER_IN`, `TRANSFER_OUT`, `RETURN`, `ADJUSTMENT`, `OPENING_BALANCE`, `REVERSAL`)
- `quantity_delta_base`
- `value_delta_egp`
- `quantity_after_base`
- `value_after_egp`
- `mwa_after_egp`
- `posted_at`, `posted_by`

MWA is warehouse-level per product, not batch-level. Expiry batches govern physical allocation; the cost state values the aggregate product quantity in a warehouse.

**MWA receipt formula:**
`new_mwa = (old_inventory_value + received_base_qty * incoming_unit_cost) / (old_qty + received_base_qty)`

**MWA issue formula:**
Issue quantity at the current warehouse/product MWA. Reduce quantity and inventory value by issue quantity multiplied by current MWA.

**Transfer formula:**
Transfer OUT values at source warehouse MWA. Transfer IN carries the transferred value and recomputes destination MWA using destination quantity/value plus transferred value. Do not reprice the transfer at destination current MWA.

**Concurrency:** lock the `(warehouse_id, product_id)` cost-state row (`SELECT ... FOR UPDATE`) while posting receipts/issues/transfers. Update state and append ledger in the same database transaction. `row_version` may support optimistic concurrency but does not replace row locking.

#### `inventory.stock_counts`
- `stock_count_id` PK
- `count_no` UNIQUE
- `warehouse_id` FK
- `status` (`DRAFT`, `COUNTING`, `REVIEW`, `POSTED`, `CANCELLED`)
- `count_date`, `created_by`, `approved_by`, `posted_at`

#### `inventory.stock_count_lines`
- `stock_count_line_id` PK
- `stock_count_id` FK
- `product_id`, `batch_id`, optional `location_id`
- `system_quantity_base`
- `counted_quantity_base`
- `difference_quantity_base`
- `reason_code`, `notes`

Posting a count creates stock movements and cost adjustments; never overwrite a stock balance silently.

#### `inventory.stock_transfers`
- `stock_transfer_id` PK
- `transfer_no` UNIQUE
- `from_warehouse_id`, `to_warehouse_id` FKs (must differ)
- `status` (`DRAFT`, `IN_TRANSIT`, `RECEIVED`, `CANCELLED`)
- `transfer_date`, `created_by`, `received_by`
- `notes`

#### `inventory.stock_transfer_lines`
- `stock_transfer_line_id` PK
- `stock_transfer_id` FK
- `product_id`, `batch_id`
- `quantity_base`
- `source_cost_egp`
- Optional per-line source/destination location fields.

Transfer workflow creates paired OUT and IN movements. A transfer does not create revenue or expense. No approval is mandatory by default, but all actions are audited.

### 5.7 `sales` schema

#### `sales.sales_orders`
- `sales_order_id` PK
- `order_no` UNIQUE
- `customer_entity_id` FK to customer profile
- `order_date`
- `status` (`DRAFT`, `CONFIRMED`, `PARTIALLY_RESERVED`, `RESERVED`, `PARTIALLY_FULFILLED`, `FULFILLED`, `CANCELLED`)
- `sales_rep_user_id` FK to identity.users
- `notes`

#### `sales.sales_order_lines`
- `sales_order_line_id` PK
- `sales_order_id` FK
- `product_id`, `product_unit_id`
- `product_name_snapshot`, `unit_name_snapshot`
- `ordered_quantity`
- `reserved_quantity`
- `backordered_quantity`
- `unit_price_egp` (quote/snapshot)
- `line_status`

#### `sales.reservation_allocations`
- `reservation_allocation_id` PK
- `sales_order_line_id` FK
- `stock_balance_id` FK
- `allocated_base_quantity`
- `released_base_quantity` DEFAULT 0
- `created_at`, `created_by`
- Active reserved quantity cannot exceed order outstanding quantity or stock available quantity.
- Reservation changes reserved quantity, not on-hand quantity.

#### `sales.backorder_lines`
- `backorder_line_id` PK
- `sales_order_line_id` FK UNIQUE
- `remaining_quantity_base`
- `priority_timestamp`
- `status` (`OPEN`, `PARTIALLY_ALLOCATED`, `FULFILLED`, `CANCELLED`)
- When stock arrives, allocate to backorders by FIFO default. Manual priority override requires permission and audit.

#### `sales.reservation_deposits`
- `reservation_deposit_id` PK
- `sales_order_id` FK
- `customer_entity_id` FK
- `amount_egp` NUMERIC(18,2) CHECK > 0
- `received_payment_id` FK to finance payments
- `status` (`HELD`, `PARTIALLY_APPLIED`, `APPLIED`, `REFUNDED`, `PARTIALLY_REFUNDED`, `FORFEITED`)
- `applied_amount_egp`, `refunded_amount_egp`
- Deposit is optional and separate from the sales invoice. While held, it is a liability/customer credit, not sales revenue. Application to an invoice or refund must create corresponding finance allocation/journal events. Forfeiture requires an explicit approved policy.

#### `sales.sales_invoices`
- `sales_invoice_id` PK
- `invoice_no` UNIQUE
- `customer_entity_id` FK
- `sales_order_id` nullable FK
- `invoice_date`, `due_date`
- `status` (`DRAFT`, `PENDING_APPROVAL`, `POSTED`, `CANCELLED`, `REVERSED`)
- `discount_type` (`PERCENT`, `AMOUNT`) and corresponding value
- `gross_total_egp`, `discount_amount_egp`, `net_total_egp`
- `sales_rep_user_id` FK
- audit columns

#### `sales.sales_invoice_lines`
- `sales_invoice_line_id` PK
- `sales_invoice_id` FK
- `product_id` FK
- `product_unit_id` FK
- `product_code_snapshot`, `product_name_snapshot`, `brand_name_snapshot`, `unit_name_snapshot`
- `quantity`
- `quantity_base`
- `unit_price_egp`
- `discount_amount_egp`
- `line_total_egp`
- optional `cost_snapshot_egp` restricted from sales role
- The invoice keeps snapshots even if product master data changes.
- Posting creates stock issue allocations by batch using FEFO and creates finance journal effects.

### 5.8 `returns` schema

#### `returns.returns`
- `return_id` PK
- `return_no` UNIQUE
- `return_direction` (`CUSTOMER`, `SUPPLIER`)
- `customer_sales_invoice_id` nullable FK
- `supplier_purchase_invoice_id` nullable FK
- `entity_id` FK
- `return_date`
- `status` (`DRAFT`, `INSPECTION`, `APPROVED`, `POSTED`, `REJECTED`, `REVERSED`)
- Exactly one source invoice FK must be populated according to direction. Enforce with CHECK.
- Partial return quantities are supported; cumulative accepted/returned quantity cannot exceed eligible original line quantities.

#### `returns.return_lines`
- `return_line_id` PK
- `return_id` FK
- source sales/purchase invoice line reference (use separate nullable typed FKs or dedicated source-link tables)
- `product_id`, `product_unit_id`
- `quantity`, `quantity_base`
- `reason_code`, `notes`

#### `returns.return_inspections`
- `inspection_id` PK
- `return_line_id` FK
- `accepted_quantity_base`
- `rejected_quantity_base`
- `disposition` (`RESTOCK`, `QUARANTINE`, `DAMAGE`, `REJECT`)
- `inspected_by`, `inspected_at`, `notes`
- Accepted sellable quantity returns to stock with batch/expiry traceability. Damaged or rejected quantities do not become available stock.

#### `returns.refunds`
- `refund_id` PK
- `return_id` FK
- `refund_type` (`CASH`, `CUSTOMER_CREDIT`, `SUPPLIER_CREDIT`, `OFFSET`)
- `amount_egp`
- `payment_id` nullable FK
- `status`, `processed_at`, `processed_by`

For supplier returns, settlement may be a supplier credit or cash refund; for customer returns, cash refund or customer credit. Finance effects must be linked to the return.

### 5.9 `finance` schema

#### `finance.cash_accounts`
- `cash_account_id` PK
- `account_code` UNIQUE
- `account_name`
- `account_type` (`CASH_DRAWER`, `BANK`, `OTHER`)
- `currency_code` constrained to `EGP`
- `is_active`

Do not assume multiple bank accounts exist; the model permits them if confirmed. Cash accounts are explicit to support reconciliation and future expansion.

#### `finance.payments`
- `payment_id` PK
- `payment_no` UNIQUE
- `entity_id` FK nullable for non-party receipts/payments
- `direction` (`IN`, `OUT`)
- `payment_method` (`CASH`, `BANK_TRANSFER`, `OTHER`)
- `cash_account_id` FK
- `amount_egp` NUMERIC(18,2) CHECK > 0
- `payment_date`
- `reference_no`, `notes`
- `status` (`DRAFT`, `POSTED`, `CANCELLED`, `REVERSED`)
- audit columns

#### `finance.payment_allocations`
- `payment_allocation_id` PK
- `payment_id` FK
- `target_document_type` and typed target FK or separate allocation tables for invoice/deposit/settlement
- `allocated_amount_egp` NUMERIC(18,2) CHECK > 0
- Allocation total must never exceed payment amount. Enforce with transaction-level locking and validation, not a simple row CHECK alone.
- A payment may be split across documents, and a document may be settled by multiple payments.

#### `finance.cash_transactions`
- `cash_transaction_id` PK
- `cash_account_id` FK
- `payment_id` nullable FK
- `transaction_date`
- `direction`, `amount_egp`
- `source_type`, `source_id` supplemental only
- `status`, audit fields
- Cash account balance is derived/reconciled from posted cash transactions and opening balance.

#### `finance.financial_accounts`
Chart of accounts:
- `financial_account_id` PK
- `account_code` UNIQUE
- `account_name`
- `account_type` (`ASSET`, `LIABILITY`, `EQUITY`, `REVENUE`, `EXPENSE`)
- `parent_account_id` nullable FK
- `is_active`

#### `finance.journal_entries`
- `journal_entry_id` PK
- `journal_no` UNIQUE
- `entry_date`
- `source_module`, typed source-document link where possible
- `description`
- `status` (`DRAFT`, `POSTED`, `REVERSED`)
- `posted_at`, `posted_by`
- `reversal_of_journal_entry_id` nullable FK

#### `finance.journal_lines`
- `journal_line_id` PK
- `journal_entry_id` FK
- `financial_account_id` FK
- `debit_egp` NUMERIC(18,2) DEFAULT 0 CHECK >= 0
- `credit_egp` NUMERIC(18,2) DEFAULT 0 CHECK >= 0
- `entity_id` nullable FK
- `cash_account_id` nullable FK
- `description`
- CHECK exactly one of debit or credit is positive per line.

**Posting controls:** On posting, lock the journal header, validate at least two lines, and ensure total debit equals total credit. After posting, reject UPDATE/DELETE of header and lines. Corrections use a new reversal journal. Validation must run when posting and must not be limited to a trigger on the header table; line-level mutations while draft must be validated again at posting.

#### `finance.expense_categories`
- `expense_category_id` PK
- `category_name` UNIQUE
- `requires_approval` BOOLEAN DEFAULT true
- `is_active`

#### `finance.expenses`
- `expense_id` PK
- `expense_no` UNIQUE
- `expense_category_id` FK
- `expense_date`
- `description`
- `amount_egp`
- `cash_account_id` FK
- `status` (`DRAFT`, `PENDING_APPROVAL`, `APPROVED`, `POSTED`, `CANCELLED`)
- `created_by`, `approved_by`, `posted_by`
- optional attachment relationship
- Expenses are separate from product purchase cost and pricing calculations. Payroll visibility is restricted.

#### `finance.third_party_settlements`
- `settlement_id` PK
- `settlement_no` UNIQUE
- `settlement_date`
- `intermediary_entity_id` nullable FK (company may act as intermediary)
- `status` (`DRAFT`, `APPROVED`, `POSTED`, `REVERSED`)
- `description`

#### `finance.third_party_settlement_lines`
- `settlement_line_id` PK
- `settlement_id` FK
- `party_entity_id` FK
- `role` (`DEBTOR`, `CREDITOR`, `CASH_MOVEMENT`, `GOODS_OR_SERVICE`)
- `amount_egp`
- optional related document
- This is a clearing/settlement operation, not company revenue or expense unless an explicitly identified fee is charged. Any fee is recorded separately.

### 5.10 `audit` schema

#### `audit.audit_logs`
- `audit_log_id` PK
- `actor_user_id` FK nullable for system actor
- `event_at` TIMESTAMPTZ
- `action` (`INSERT`, `UPDATE`, `POST`, `APPROVE`, `CANCEL`, `REVERSE`, `LOGIN`, `EXPORT`)
- `entity_type`, `entity_id`
- `old_values` JSONB, `new_values` JSONB
- `request_id`, `ip_address`, `reason`
- Write through trusted backend/database audit mechanism. Do not expose log modification to normal application roles.

#### `audit.approval_requests`
- `approval_request_id` PK
- `document_type`, typed document FK or dedicated approval link tables
- `requested_by`, `requested_at`
- `approver_user_id`, `decision_at`
- `decision` (`PENDING`, `APPROVED`, `REJECTED`)
- `reason`, `decision_note`

#### `audit.attachments`
- `attachment_id` PK
- `owner_document_type`, typed owner FK/link table
- `original_file_name`, `storage_key`, `mime_type`, `file_size_bytes`, `checksum_sha256`
- `uploaded_by`, `uploaded_at`
- Store file bytes outside PostgreSQL (private object/file storage); PostgreSQL stores metadata and an opaque storage key. Validate file type, size, access rights, and malware scanning policy.

### 5.11 `integration` schema

#### `integration.external_references`
- `external_reference_id` PK
- `source_system` (e.g. `VISIONERP`)
- `entity_type`
- `internal_entity_id`
- `external_key`
- UNIQUE (`source_system`, `entity_type`, `external_key`)
- Preserve old invoice numbers and legacy entity IDs without forcing them to become new primary keys.

#### `integration.migration_batches`
- `migration_batch_id` PK
- `source_system`
- `started_at`, `completed_at`
- `status` (`PLANNED`, `RUNNING`, `VALIDATED`, `FAILED`, `COMPLETED`)
- `records_read`, `records_inserted`, `records_rejected`
- `executed_by`, `notes`

#### `integration.migration_errors`
- `migration_error_id` PK
- `migration_batch_id` FK
- `source_table`, `source_key`
- `error_code`, `error_detail`
- `resolution_status`, `resolved_by`, `resolved_at`

### 5.12 `reporting` schema

Create views/materialized views from posted source documents and ledger facts; never treat hand-maintained balance columns as the sole financial truth.

Recommended read models:
- `reporting.v_customer_balance`: posted sales invoices - customer payments allocated - accepted customer credits/returns +/- journal adjustments.
- `reporting.v_supplier_balance`: posted purchase invoices - supplier payments allocated - supplier credits/returns +/- journal adjustments.
- `reporting.v_stock_on_hand`: sum posted stock balances by warehouse/product/batch.
- `reporting.v_stock_available`: on-hand less active reservations.
- `reporting.v_inventory_valuation`: warehouse/product quantity, inventory value, and MWA from cost state/ledger.
- `reporting.v_expenses_by_period`, `v_sales_by_period`, `v_gross_margin`, `v_net_profit`.
- Ensure reports use posted documents only and apply the same accounting policy as the general ledger.

## 6. Core relationships

The Mermaid ERD is supplied separately as `ERP_Core_ERD_v1.0.mmd`. Its purpose is to show the high-value relationships, not every audit or lookup field. The major cardinalities are:

- Brand 1:N Products; Product 1:N Product Units; Product M:N Categories.
- Product Unit 1:N Barcodes.
- Supplier M:N Products through Supplier Products; each supplier-product pair has 1:N price observations.
- Supplier 1:N Purchase Invoices; Purchase Invoice 1:N Purchase Invoice Lines.
- Purchase Invoice 1:N Warehouse Receipts; Purchase Invoice Line 1:N Receipt Lines.
- Product 1:N expiry batches; Batch 1:N Receipt Sources; Receipt Line 1:N Batch Receipt Sources.
- Warehouse/Product 1:1 Cost State; Warehouse/Product/Batch/Location 1:N Stock Balances over time.
- Sales Order 1:N Order Lines; Order Line 1:N Reservation Allocations; Order Line 0..1 Backorder line.
- Sales Order 1:N optional reservation deposits and 0..N invoices.
- Sales Invoice 1:N invoice lines; returns reference their source sales or purchase document.
- Payment 1:N allocations; Journal Entry 1:N Journal Lines.

## 7. Critical business workflows and transaction boundaries

### 7.1 Purchase invoice and partial receipt

1. Create or import a supplier purchase invoice in DRAFT.
2. Enter line product/unit, paid quantity, free quantity, unit purchase price, supplier invoice number, and invoice discount percentage.
3. Calculate invoice gross, discount value, proportional line discount allocation, and net line amount.
4. Submit for approval where required. Purchase cancellation requires accounts-manager approval.
5. For each physical delivery, create a warehouse receipt and receipt lines linked to the exact purchase invoice lines.
6. Lock each invoice line; validate remaining receivable quantity and product/unit consistency.
7. For each receipt line, find or create the unique Product + Expiry batch; insert batch receipt source row.
8. Post receipt: append stock movement, update stock balance, update warehouse/product MWA cost state, append cost ledger, and create appropriate accounting journal entries in one transaction.
9. Update invoice receiving status from cumulative posted quantities.

### 7.2 Reservation and order fulfillment

1. Confirm a sales order.
2. Convert requested quantities to product base units.
3. Lock eligible stock balances and allocate only available quantities.
4. Create reservation allocation rows and increment reserved quantity; do not decrement on-hand.
5. Put shortfall into a backorder line.
6. When new stock is received, allocate backorders by FIFO default; maintain FEFO by batch among available stock.
7. On dispatch/invoice posting, decrement on-hand and reserved quantities and create sale issue stock movements at current MWA.
8. Release unused reservations on cancellation or expiry of the reservation policy.

### 7.3 FEFO issue

- Select only eligible batches with expiry date on or after the business date, ordered by earliest expiry first.
- Allocate within the same warehouse and product; exclude expired or quarantined stock.
- Apply optional storage-location policy after batch order.
- Lock selected stock balance rows and re-check availability before posting.
- If stock is insufficient, fail or create/retain backorder according to order workflow; never create negative stock.

### 7.4 Returns

- Require reference to original invoice and line.
- Validate cumulative returned quantity against original sold/purchased eligible quantity.
- Record physical inspection and accepted/rejected quantities.
- Accepted customer return stock receives batch/expiry traceability; damaged stock is written to damage/quarantine rather than sellable availability.
- Supplier return reduces stock and creates supplier credit/payment offset.
- Create financial refund/credit and journal effects in the same business transaction or through a reliable outbox pattern.

### 7.5 Payment allocation

- Payment posting locks payment row and all relevant document balances.
- Sum existing posted allocations plus requested allocation; reject if the sum exceeds payment amount.
- Also reject allocations exceeding document outstanding balance unless the business explicitly supports customer/supplier credit balances.
- Payment and allocation postings create cash transaction and journal effects exactly once.
- Use an idempotency key for API requests to prevent duplicate payment posting on retries.

### 7.6 Journal posting

- Draft journal can be edited by authorized roles.
- Posting checks balanced debit/credit totals, active accounts, business date, and source-document uniqueness/idempotency.
- Once posted, header and lines are immutable.
- Reversal references original journal and creates opposite debit/credit values.
- Period close/lock policy should prevent back-dated postings into closed periods.

### 7.7 Inventory count and adjustment

- Capture system quantity at count start and actual counted quantity.
- Require review/approval for material differences.
- Posting creates positive/negative stock movements and corresponding valuation ledger entries.
- Never directly update quantity or MWA without a posted movement and cost ledger event.

## 8. Database constraints, indexes, and enforcement

### 8.1 Essential database constraints

- Unique: usernames, role/permission codes, product codes, brand names, category names, warehouse codes, document numbers within their document type, active barcode values globally, supplier-product pair, product-category pair.
- Mandatory: Product brand, base unit, product expiry policy; invoice/receipt source links; warehouse/product keys on stock and cost records.
- Nonnegative: prices, quantities, payment amounts, inventory balances, reserved quantity, expense amounts, journal debit/credit.
- Checks: `reserved <= on_hand`; transfer source differs from destination; one return source invoice according to direction; a journal line cannot have both debit and credit positive; EGP currency only.
- Effective periods: `valid_to IS NULL OR valid_to >= valid_from`.
- No overlap for effective-dated active prices in the same scope. Use PostgreSQL exclusion constraints on ranges where practical or transactional validation.
- All posted documents have posting user/time and a valid audit trail.

### 8.2 Partial unique indexes

Examples:
- `CREATE UNIQUE INDEX uq_product_barcodes_active_value ON catalog.product_barcodes (barcode_value) WHERE is_active;`
- `CREATE UNIQUE INDEX uq_primary_barcode_per_unit ON catalog.product_barcodes (product_unit_id) WHERE is_active AND is_primary;`
- Active primary product price per scope/period should be enforced using an exclusion constraint where feasible.

### 8.3 Important indexes

- All foreign key columns used in joins.
- `products(product_code)`, `products(product_name)`, `product_category_assignments(category_id, product_id)`, `product_units(product_id, unit_id)`.
- `supplier_products(supplier_entity_id, product_id)` and `(product_id, supplier_entity_id)`.
- `supplier_product_prices(supplier_product_id, observed_at DESC)`.
- `purchase_invoices(supplier_entity_id, invoice_date DESC, status)`.
- `purchase_invoice_lines(purchase_invoice_id, product_id)`.
- `warehouse_receipt_lines(purchase_invoice_line_id)`.
- `inventory_batches(product_id, expiry_date)`.
- `stock_balances(warehouse_id, product_id, batch_id)` and partial indexes for positive on-hand/available stock.
- `stock_movements(warehouse_id, product_id, occurred_at DESC)` and source references.
- `inventory_cost_ledger(warehouse_id, product_id, posted_at)`.
- `sales_orders(customer_entity_id, order_date DESC, status)`.
- `sales_invoice_lines(product_id, sales_invoice_id)`.
- `payments(entity_id, payment_date DESC, status)`, `payment_allocations(payment_id)`.
- `journal_entries(entry_date, status)`, `journal_lines(financial_account_id, journal_entry_id)`.
- `audit_logs(entity_type, entity_id, event_at DESC)`.

### 8.4 Transactional rules that cannot be guaranteed with a simple CHECK

Enforce in a single database transaction (and test with concurrent requests):
- cumulative receipt quantity cannot exceed invoice line quantity unless approved;
- reservations cannot exceed available stock;
- issue cannot make stock negative;
- payment allocations cannot exceed payment or document balance;
- MWA state and ledger stay synchronized;
- journal balances at posting;
- cumulative return quantity cannot exceed eligible original quantity;
- FEFO allocation locks and rechecks candidate balances;
- invoice, stock, cost, and journal postings are idempotent.

Use `SELECT ... FOR UPDATE`, unique idempotency keys, and retry handling for serialization/deadlock failures.

## 9. Security, privacy, and operational controls

- Use separate database roles for schema migration, application runtime, read-only reporting, and backup.
- Application runtime must not own schema objects or have unrestricted DDL.
- Restrict cost and margin fields through backend response models and permission checks; hiding columns in the UI is insufficient.
- Restrict payroll and employee-level expense details to designated management roles.
- Keep audit rows write-only to application role where feasible.
- Store uploaded invoice scans and attachments in private storage; use checksums, malware scanning, access control, and retention policy.
- Encrypt backups and restrict backup credentials.
- Daily backup plus an off-device/off-site copy; test restoration regularly. Consider WAL archiving/PITR for business recovery requirements.
- Define retention policy for audit logs, attachments, and archived legacy data.
- Use TLS even on internal network segments where practical.

## 10. Legacy migration plan: VisionERP / Microsoft SQL Server to PostgreSQL

### 10.1 Migration objectives

- Preserve customers, suppliers, products, inactive master records, invoice details, old invoice numbers, payment/receivable/payable history, returns, expenses, journals, and historical inventory data where extractable.
- Keep a read-only archive/reference to the legacy system after cutover.
- Retain original legacy keys in `integration.external_references`.
- Do not mix imported historical facts with new operational posting without clear source flags and migration batch references.

### 10.2 Phase 0 — Discovery and source protection

1. Confirm the active SQL Server instance/database name and access method.
2. Obtain a full verified SQL Server backup before extraction.
3. Inventory tables, views, stored procedures, triggers, jobs, and attachment/file storage.
4. Identify primary keys, foreign keys, soft-delete flags, document statuses, date ranges, and numbering rules.
5. Profile nulls, duplicates, orphan rows, inconsistent units, negative balances, and Arabic text encodings.
6. Export a source data dictionary and row counts per table.
7. Freeze a source snapshot for repeatable dry runs.

The previously observed running Windows SQL Server service was `MSSQL$DEXEFERP`, but the actual database name and complete schema still need direct confirmation from the legacy host.

### 10.3 Phase 1 — Mapping and staging

1. Create read-only extraction scripts for SQL Server.
2. Load source tables into isolated PostgreSQL staging tables or controlled CSV/Parquet files.
3. Keep source columns and keys unchanged in staging.
4. Create explicit mapping documents from each source table/column to target entity/column.
5. Normalize Arabic names carefully without destructive transliteration.
6. Map legacy units, products, customers, suppliers, warehouses, document statuses, and currencies.
7. Preserve source document number and source date as separate fields.

### 10.4 Phase 2 — Master data migration

Recommended order:
1. Brands and units.
2. Products and product codes.
3. Product categories and product-category assignments.
4. Customers and suppliers.
5. Supplier contacts and supplier-product links.
6. Warehouses and locations.
7. Price lists and historical supplier price observations where reliable.

Do not merge two records solely because their names are similar. Use reviewed matching rules and store crosswalks in `external_references`.

### 10.5 Phase 3 — Opening balances and historical documents

1. Decide whether to migrate all history into normalized operational tables or retain older periods in read-only archive tables.
2. Import opening customer and supplier balances with explicit opening-balance documents/journals.
3. Import warehouse opening quantities by product, batch/expiry where known, and warehouse.
4. Establish opening inventory values for MWA; never seed quantity without a documented valuation decision.
5. Import invoice headers and lines with original numbers, dates, names, units, quantities, and prices.
6. Import payments and allocations; validate that allocated totals match payment amounts.
7. Import returns, expenses, cash transactions, and journals.
8. Preserve documents that cannot be normalized in a legacy archive with searchable original keys and attachments where available.

### 10.6 Phase 4 — Reconciliation and validation

Run side-by-side checks for each migration batch:
- Source vs target row counts by entity and date period.
- Duplicate and missing external keys.
- Customer balances per party.
- Supplier balances per party.
- Cash account balances.
- Stock quantity by warehouse/product and expiry bucket where data supports it.
- Stock valuation and opening MWA by warehouse/product.
- Purchase/sales totals by month.
- Return totals and payment allocation totals.
- Journal debit total equals credit total for every posted journal.
- Sample original invoices compared line-by-line with the legacy screen/printout.
- Arabic text, invoice numbering, dates, and decimal formatting.

Record every mismatch in `migration_errors`; do not silently drop or auto-correct rows. A responsible business user signs off the reconciliation before cutover.

### 10.7 Phase 5 — Parallel run and cutover

1. Complete at least one representative parallel-run cycle with real employees and real scenarios.
2. Keep the legacy system as the authoritative system until final cutover.
3. During parallel run, define which system may accept live transactions; avoid independent unsynchronized writes to both systems.
4. Freeze legacy writes for final extraction.
5. Run final delta migration and reconciliation.
6. Switch the new ERP to production and keep VisionERP read-only.
7. Retain tested backups and a documented rollback decision window.
8. Monitor errors, stock discrepancies, payment allocation, and accounting reports closely after cutover.

## 11. Versioned schema migration sequence

Use a versioned migration tool (for example, EF Core migrations or a dedicated SQL migration runner) and commit each migration to source control. Each migration must have a reviewable `Up` and, where safe, `Down` strategy. Irreversible data transformations require a forward-fix plan rather than a destructive rollback.

| Migration | Scope |
|---|---|
| V001 | Migration framework, schemas, common conventions |
| V002 | EGP-only currency constraints and monetary precision |
| V003 | Catalog redesign: mandatory brand, flat categories, product units, multiple barcodes |
| V004 | Party contacts, supplier-product sourcing, supplier price observations |
| V005 | Purchase invoices, discount allocation, partial receiving |
| V006 | Expiry batches and receipt-source provenance |
| V007 | Stock balances, movements, MWA state and cost ledger |
| V008 | Sales orders, reservations, backorders, optional deposits |
| V009 | Sales invoices and historical snapshots |
| V010 | Customer/supplier returns, inspections, refunds |
| V011 | Payments, allocations, cash transactions, journals, expenses, settlements |
| V012 | Audit, approvals, attachment metadata |
| V013 | Reporting views, indexes, performance tuning |
| V014 | Migration crosswalks, cutover support, reconciliation reports |

## 12. Recommended release-1 acceptance gates

Do not declare the database ready for production until all gates pass:

1. Schema migrations apply cleanly to a fresh database and an upgrade database.
2. Automated tests cover mandatory fields, unique active barcodes, category assignments, and supplier-product relationships.
3. Partial receipt test proves that multiple receipts cannot exceed purchase invoice line quantity without an approved exception.
4. Same product/same expiry received twice creates one batch and two provenance sources.
5. FEFO test issues the earliest eligible expiry first and never issues expired stock.
6. Reservation test proves available quantity decreases while on-hand remains unchanged.
7. Concurrent reservation/issue tests prove no negative stock.
8. MWA tests cover receipt, issue, transfer across warehouses, return, adjustment, and opening balance.
9. Payment allocation tests prove no over-allocation under concurrent posting.
10. Journal test rejects unbalanced posting and all post-posting line edits/deletes.
11. Return tests prevent cumulative returns above original eligible quantity.
12. Role tests prove sales users cannot retrieve purchase cost, margin, or payroll details.
13. Audit tests prove create/update/post/approve/cancel/reverse actions retain actor, time, and old/new values.
14. Backup restoration is demonstrated on a separate environment.
15. Migration reconciliation has signed-off customer, supplier, cash, stock, and journal checks.
16. Representative users complete a parallel-run acceptance cycle.

## 13. Known limitations and implementation notes

- This is a logical and physical design baseline, not an executable complete DDL script. Exact PostgreSQL DDL, indexes, triggers, and migration files should be implemented and tested incrementally.
- Cross-schema foreign keys are valid in PostgreSQL, but migration order must respect dependencies.
- Enforce critical workflow rules in backend transaction services even when supporting database triggers are added.
- For offline operation, distinguish internet loss while the internal LAN/server remains reachable from complete server/network loss. Multi-device offline writes require durable client queues, idempotency keys, conflict resolution, and synchronization; that is a separate architecture workstream.
- Branches are deferred, but avoid hard-coding a single warehouse or a single cash account. Add branch ownership later through explicit document/warehouse relationships.
- No GitHub repository files are changed by producing this design document.

---

**End of document — ERP Database Design v1.0**
