# Database alignment with ERP Database Design v1.0

## What changed

The current database implementation was retained and extended. No existing schema, table, or column was dropped. Legacy single-value fields remain available while new workflows can use the normalized structures.

| Area | Additive implementation |
|---|---|
| Brands | New products must be assigned one brand. Existing products with no brand are reported by `catalog.v_products_missing_brand`; their brand is not guessed. |
| Categories | `catalog.product_category_assignments` supports multiple categories per product. The old `products.category_id` remains as the legacy primary-category field and stays synchronized with normalized primary-category changes. New category hierarchy links are blocked for release 1; the old `parent_category_id` column remains. |
| Barcodes | `catalog.product_barcodes` supports multiple active barcode values tied to a product unit. Existing `products.barcode` values are copied; changes in either the legacy field or normalized primary barcode keep the old field synchronized during transition. |
| Supplier/product filters | `catalog.supplier_products` links a supplier to its supplied products, with preferred supplier and supplier-side code support. Historical links are seeded from non-cancelled purchase documents without overwriting manually maintained rows. `catalog.v_supplier_products_by_category` supports supplier → category → product filtering. |
| Supplier contacts / customer addresses | `party.supplier_representatives`, `party.entity_contacts`, and `party.entity_addresses` support external supplier reps and multiple customer/supplier contact details and addresses. |
| Customer-specific pricing | `pricing.customer_product_price_overrides` supports effective-dated retail and wholesale overrides per customer/product/unit. The existing price lists remain the fallback. |
| Purchase discount and free goods | `procurement.allocate_purchase_invoice_discount()` distributes invoice-level discount proportionally across line values after line discounts. `procurement.v_purchase_line_effective_cost` divides net cost across paid plus bonus quantity. |
| Receipt traceability | Receipt lines can reference their purchase-invoice line; `inventory.batch_receipt_sources` preserves each delivery's supplier, optional supplier lot, quantity, and effective cost. |
| Expiry batches | `inventory.get_or_create_expiry_batch()` creates/reuses a product + expiry-date bucket. Supplier lot number is optional and stored as source provenance, not as the mandatory internal batch identity. |
| FEFO | `inventory.v_fefo_available_stock` and the ordered/locked query in `database/queries/operations.sql` expose physical allocation in earliest-expiry-first order. |
| Moving weighted average | `inventory.moving_average_cost` stores quantity, value, and average cost by product + warehouse. `inventory.mwa_cost_ledger` is append-only. Receipt and issue functions update the valuation within the caller's transaction. |
| Backorders | `sales.sales_orders` and `sales.sales_order_lines` record requested, reserved, and remaining quantities. A sales order can be partially reserved; the balance remains a backorder. `sales.get_fifo_backorder_candidates()` returns and locks the oldest confirmed demand first, and `sales.refresh_order_status()` recalculates the order status after reservations or fulfilment. |
| Reservation deposits | `finance.reservation_deposits` keeps deposits separate from sales invoices until applied or refunded. |
| Salaries and overhead | `finance.expenses` and `finance.expense_categories` represent operating expenses separately from inventory/product cost. |
| Journals | Posted entries and lines are protected from edits/deletes; the balanced-line check is deferred to transaction commit. `finance.reverse_posted_journal()` creates a reversal instead of editing a posted entry. |
| Cancellation approvals | `finance.document_cancellation_requests` stores approval requests for confirmed sales/purchase invoice cancellations; the outbox event notifies the accounting manager. The `ACCOUNTANT` role receives an approval permission. |
| Owner reporting | An `OWNER` read-only dashboard permission is added. `inventory.v_total_inventory_value_by_warehouse` exposes aggregate warehouse value without product-level details. |
| Currency | New rows default to EGP. Existing currency values are not automatically converted because no historical exchange-rate policy was supplied. NOT VALID checks prevent new non-EGP rows while allowing the migration to preserve historic rows. |

## Compatibility strategy

- Do not drop `catalog.products.category_id` or `catalog.products.barcode`; old callers may still read/write them during transition.
- Do not remove existing `inventory.inventory_batches.batch_number`. New system-generated buckets receive an internal `AUTO-...` number automatically; supplier lot identifiers are optional provenance fields.
- The existing `inventory.stock_reservation_lines.quantity` remains as the legacy quantity for each physical stock allocation. Cross-schema links (receipt-to-purchase line, reservation-to-order line, and MWA-to-product/unit) are stored as identifiers and validated by the service layer, following this repository’s no-cross-schema-FK convention. Intra-schema relationships retain database foreign keys. New code writes allocation-level `requested_quantity` and `reserved_quantity`; total demand and the remaining backorder live on `sales.sales_order_lines` (`requested_quantity`, `reserved_quantity`, `fulfilled_quantity`, and `open_backordered_quantity`). If no stock can be reserved, keep the sales-order line and do not create an empty physical allocation row.
- The existing frontend is not connected to PostgreSQL. `frontend-react` currently uses mock authentication and mock dashboard content. There is no ASP.NET Core backend source project in this archive, so database functions and SQL workflows are implemented here, but API endpoints and frontend CRUD flows still need backend implementation.

## Running the changes

### New database

Run `database/schema.sql`. It contains the original schema plus the new additive migration. Docker runs this automatically only when the PostgreSQL data volume is first initialized.

### Existing database

Take a tested backup first, then run:

```bash
psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f database/migrations/002_additive_erp_alignment.sql
```

Changing `schema.sql` does not modify an already initialized Docker volume. Do not use `docker compose down -v` on a database that contains data: `-v` deletes the named PostgreSQL volume.

## Preflight / follow-up data review

Run `database/queries/preflight_alignment.sql` before enabling the new flows. In particular, review products without brands/base units, historic non-EGP rows, current stock without MWA opening values, and existing duplicate product/expiry batches. These are reported, not silently rewritten.

## Decisions still requiring business confirmation

1. Whether expiry is mandatory for every product or only products flagged `expiry_required`, and how non-expiring goods should be represented.
2. Whether receiving above the purchase-invoice quantity requires supervisor approval.
3. How to load opening warehouse quantities and opening MWA values at cutover from VisionERP.
4. Tax treatment in purchase cost, sales, returns, and accounting.
5. Final commercial rounding policy (the SQL uses `NUMERIC` with 4 decimal money precision and 6 decimal quantity/cost precision as a technical baseline).
6. Whether warehouse storage locations need more detailed bins/racks in release 1.

The functions do not replace application transaction orchestration. Receipt confirmation, FEFO allocation, stock balance changes, MWA updates, movements, invoice status changes, audit records, and outbox events must be committed atomically by the backend.

## Validation status

The migration and consolidated schema were checked for transaction boundaries, dollar-quote pairing, balanced parentheses outside comments/literals, matching migration content, and absence of destructive table/column drops. This workspace does not have `psql`, a PostgreSQL server, or Docker available, so the SQL has **not** been executed against a live PostgreSQL instance. Apply it to a backup/test database first and resolve all preflight findings before production use.
