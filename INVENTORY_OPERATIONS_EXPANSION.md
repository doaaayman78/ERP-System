# Inventory Operations Expansion — Backend & Database

This is an additive expansion for the current ERP Inventory module. It builds on the Catalog/Inventory API patch already installed in the repository and does not replace existing controllers or repositories.

## Scope added

- Warehouse creation and update (deactivation is blocked while stock is on hand or reserved).
- Storage-location creation and update (deactivation is blocked while stock is on hand or reserved).
- Standalone stock issue documents, with FEFO allocation from available stock, immutable stock movements, and source-warehouse MWA issue valuation.
- Inter-warehouse transfers with dispatch and receipt steps. Dispatch removes stock and values it at source MWA; receipt adds the same batch to the destination and carries the source transfer value into destination MWA.
- Physical stock counts: capture a system snapshot, enter actual counts, submit for review, approve by a user other than the creator, then post adjustments. Posting checks the captured stock-balance version and refuses to post if the balance changed during counting.
- Independent reservations. These use new request/allocation tables while preserving the existing `stock_reservation_lines` used by the sales-order workflow. Confirmation allocates FEFO and changes reserved quantity only; collection decreases physical stock and applies MWA; release frees uncollected allocations.
- Inventory report endpoints for warehouse summary, low stock, and out of stock. Existing movement, MWA, value, and expiry insight endpoints remain available.

## Delivery boundary

This patch adds the additive PostgreSQL migration and ASP.NET Core backend APIs. It does not yet add the corresponding Inventory screens or frontend API calls. Apply and verify the backend/database layer first; the matching UI work should then consume these routes inside the existing Inventory module. The endpoints currently accept actor IDs supplied in request bodies/query strings because the repository's authentication is still mock/local; do not treat that as production authorization. Enforce authenticated user identity and role/permission checks before production use.

## Important behavior and controls

- Stock issue and transfer dispatch allocate only `quantity_on_hand - quantity_reserved` and exclude expired batches. A failed allocation rolls back the entire document posting.
- Stock issue, transfer, count adjustment, and reservation collection are posted through PostgreSQL functions so the stock balance, movement ledger, MWA state, and MWA ledger are changed within one database transaction.
- Reservations never reduce on-hand quantity until collection.
- Transfer documents move through `DRAFT -> IN_TRANSIT -> RECEIVED`.
- Stock counts move through `COUNTING -> REVIEW -> APPROVED -> POSTED`. The creator cannot approve their own count.
- A posted count cannot silently overwrite a stock balance that changed after the snapshot. The posting function fails and requires a new count/recount.
- Product quantities are converted using `catalog.products.base_unit_id` and `catalog.product_units.conversion_factor`.
- Master data and documents are audited in `audit.audit_logs`.
- Warehouses and storage locations are deactivated, not hard-deleted.

## Apply sequence on Fedora

1. Apply this code patch from the repository root:

   ```bash
   cd ~/ERP-System
   bash /tmp/ERP-Inventory-Operations-Expansion-Patch/APPLY_INVENTORY_OPERATIONS_PATCH.sh
   ```

2. Run the read-only prerequisite checks and back up the PostgreSQL database before running the migration. Do not use `docker compose down -v`.

   ```bash
   cd ~/ERP-System
   docker exec -i erp-postgres sh -lc 'psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' \
     < database/queries/preflight_inventory_operations.sql
   docker exec erp-postgres sh -lc 'pg_dump -U "$POSTGRES_USER" "$POSTGRES_DB"' \
     > "$HOME/Downloads/erp-before-inventory-operations-$(date +%Y%m%d-%H%M%S).sql"
   ```

3. Apply the additive migration to the existing `erp-postgres` container:

   ```bash
   cd ~/ERP-System
   docker exec -i erp-postgres sh -lc 'psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' \
     < database/migrations/004_inventory_operations.sql
   ```

4. Stop the running API with `Ctrl+C`, then build and test:

   ```bash
   dotnet build backend/ERP.slnx
   dotnet test backend/ERP.slnx
   ```

5. Start the API with the normal Development launch profile (do not use `--no-launch-profile`, because the existing database settings are loaded from that profile):

   ```bash
   dotnet run --project backend/src/ERP.Api/ERP.Api.csproj --urls http://localhost:5080
   ```

6. Run the read-only endpoint verification:

   ```bash
   bash /tmp/ERP-Inventory-Operations-Expansion-Patch/VERIFY_INVENTORY_OPERATIONS_APIS.sh
   ```

## New endpoints

### Warehouse and location management

- `POST /api/v1/inventory/warehouses`
- `PUT /api/v1/inventory/warehouses/{warehouseId}`
- `POST /api/v1/inventory/warehouses/{warehouseId}/locations`
- `PUT /api/v1/inventory/warehouses/{warehouseId}/locations/{locationId}`

`WarehouseUpsertRequest` includes `code`, `name`, `address`, `managerUserId`, `isActive`, and `performedBy`. `StorageLocationUpsertRequest` includes `code`, `name`, `isActive`, and `performedBy`.

### Standalone stock issues

- `GET /api/v1/inventory/stock-issues?warehouseId=&limit=&offset=`
- `POST /api/v1/inventory/stock-issues`
- `GET /api/v1/inventory/stock-issues/{stockIssueId}`
- `POST /api/v1/inventory/stock-issues/{stockIssueId}/post?postedBy=`

Create body has `warehouseId`, `createdBy`, `reasonCode`, `notes`, and `lines[]` (`productId`, `unitId`, `quantity`, optional `sourceLocationId`, optional `batchId`, `notes`).

### Inter-warehouse transfers

- `GET /api/v1/inventory/stock-transfers?warehouseId=&limit=&offset=`
- `POST /api/v1/inventory/stock-transfers`
- `GET /api/v1/inventory/stock-transfers/{stockTransferId}`
- `POST /api/v1/inventory/stock-transfers/{stockTransferId}/dispatch?dispatchedBy=`
- `POST /api/v1/inventory/stock-transfers/{stockTransferId}/receive?receivedBy=`

Create body has `fromWarehouseId`, `toWarehouseId`, `createdBy`, `notes`, and `lines[]` (`productId`, `unitId`, `quantity`, optional `sourceLocationId`, `destinationLocationId`, optional `batchId`, `notes`).

### Physical stock counts

- `GET /api/v1/inventory/stock-counts?warehouseId=&status=&limit=&offset=`
- `POST /api/v1/inventory/stock-counts` — captures the current system snapshot for the warehouse.
- `GET /api/v1/inventory/stock-counts/{stockCountId}`
- `POST /api/v1/inventory/stock-counts/{stockCountId}/lines` — add a counted item not in the initial snapshot.
- `PUT /api/v1/inventory/stock-counts/{stockCountId}/lines/{lineId}` — enter actual count and optional positive-adjustment cost per base unit.
- `POST /api/v1/inventory/stock-counts/{stockCountId}/submit?submittedBy=`
- `POST /api/v1/inventory/stock-counts/{stockCountId}/approve?approvedBy=`
- `POST /api/v1/inventory/stock-counts/{stockCountId}/post?postedBy=`

Positive count differences use the current warehouse/product MWA. If no usable MWA exists, `countedUnitCostEgp` (per product base unit) is required. Negative differences are valued using current MWA. Counted quantity cannot be below currently reserved quantity.

### Independent reservations

- `GET /api/v1/inventory/reservations?customerId=&status=&limit=&offset=`
- `POST /api/v1/inventory/reservations`
- `GET /api/v1/inventory/reservations/{reservationId}`
- `POST /api/v1/inventory/reservations/{reservationId}/confirm?confirmedBy=`
- `POST /api/v1/inventory/reservations/{reservationId}/allocate-backorders?allocatedBy=` — reserve newly available stock for remaining demand.
- `POST /api/v1/inventory/reservations/{reservationId}/release?cancelledBy=&reason=`
- `POST /api/v1/inventory/reservations/{reservationId}/collect?collectedBy=`

Create body has `customerId`, `createdBy`, optional `expiryDate`, `notes`, and `lines[]` (`productId`, `unitId`, `warehouseId`, `quantity`). Confirmation reserves what is available in FEFO order and leaves any shortfall in `backorderedBaseQuantity`. The current collect endpoint collects all remaining allocated quantities for the reservation.

### Inventory reports

- `GET /api/v1/inventory/reports/warehouse-summary`
- `GET /api/v1/inventory/reports/low-stock?limit=&offset=`
- `GET /api/v1/inventory/reports/out-of-stock?limit=&offset=`

Warehouse summary separates totals by unit; it does not sum kilograms and pieces into one meaningless number. It also reports the warehouse inventory value from the current MWA states.

## Test scenarios to run after migration

1. Create a warehouse and a location; read them from the existing GET endpoints.
2. Try to deactivate a warehouse/location with positive or reserved stock; expect conflict.
3. Create a stock issue against a warehouse/product with available, non-expired stock; post it; confirm on-hand falls, reserved is unchanged, movement uses the existing `ADJUSTMENT` type with `reference_type=STOCK_ISSUE`, and MWA ledger contains `ISSUE`.
4. Try to issue more than available; expect conflict and no partial stock changes.
5. Create a transfer; dispatch it; verify source stock decreases and destination is unchanged; receive it; verify destination stock increases under the same batch and destination MWA receives the source value.
6. Create a stock count; enter actual counts; submit; approve as a different user; post; verify movement uses the existing `ADJUSTMENT` type with `reference_type=STOCK_COUNT`, stock balances and MWA ledger.
7. Change stock after count snapshot and try to post; expect a recount conflict, not a blind overwrite.
8. Create an independent reservation; confirm it; verify reserved increases while on-hand does not change; release it and verify available stock returns.
9. Confirm then collect a reservation; verify on-hand and reserved both decrease and MWA issue ledger is written.
10. Compare warehouse summary, low-stock, out-of-stock, movement and MWA reports with the underlying stock records.

The source environment used to prepare this patch did not contain .NET SDK or PostgreSQL, so this expansion is not represented as build- or database-executed here. The installer was exercised against a temporary copy of the uploaded repository to verify file placement, dependency-injection registration, backup creation, and idempotent schema marker behavior. Run the database preflight, migration, `dotnet build`, and the API verification on your Fedora project/database; share the first failing output if any.
