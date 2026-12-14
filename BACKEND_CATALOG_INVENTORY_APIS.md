# Catalog + Inventory API completion patch

This patch adds the backend API layer for the existing catalog and inventory data model. It does not change SQL schema or delete/migrate data.

## Product and catalog endpoints

| Method | Route | Purpose |
|---|---|---|
| GET | `/api/v1/catalog/units` | Active unit lookup (`includeInactive=true` includes inactive) |
| GET | `/api/v1/catalog/products/{productId}` | Product detail + categories + product units + barcodes + supplier links |
| POST | `/api/v1/catalog/products` | Create product and its mandatory base-unit mapping; optionally categories and primary barcode |
| PUT | `/api/v1/catalog/products/{productId}` | Update code, name, brand, minimum stock, expiry policy, active state |
| PUT | `/api/v1/catalog/products/{productId}/categories` | Replace product category assignments and primary category |
| GET/POST | `/api/v1/catalog/products/{productId}/units` | Read / add product-specific unit conversions |
| PUT/DELETE | `/api/v1/catalog/products/{productId}/units/{productUnitId}` | Update or safely remove an unused product-unit mapping |
| GET/POST | `/api/v1/catalog/products/{productId}/barcodes` | Read / add barcode rows |
| PUT/DELETE | `/api/v1/catalog/products/{productId}/barcodes/{barcodeId}` | Update or deactivate barcode (no hard delete) |
| GET/POST | `/api/v1/catalog/products/{productId}/suppliers` | Read / add or update supplier-product association |
| DELETE | `/api/v1/catalog/products/{productId}/suppliers/{supplierProductId}` | Deactivate supplier-product association |
| POST/PUT | `/api/v1/catalog/brands[/{brandId}]` | Create / update brand lookup |
| POST/PUT | `/api/v1/catalog/categories[/{categoryId}]` | Create / update flat category lookup |
| POST/PUT | `/api/v1/catalog/units[/{unitId}]` | Create / update unit lookup |

Existing GET `/api/v1/catalog/products`, `/categories`, and `/brands` remain in `CatalogController` unchanged.

### Create product example

```json
{
  "productCode": "SKU-NEW-001",
  "name": "اسم المنتج",
  "brandId": 34,
  "baseUnitId": 35,
  "minimumStock": 5,
  "expiryRequired": true,
  "categoryIds": [35, 36],
  "primaryCategoryId": 35,
  "primaryBarcode": "6220000000000",
  "primaryBarcodeType": "EAN13"
}
```

The brand and base unit are mandatory. The service creates a `catalog.product_units` row for the base unit with conversion factor `1`. Base-unit changes are intentionally not exposed through PUT because changing a stock unit after movement history exists would reinterpret historical quantities and costs. An additional unit is added separately.

### Add an additional product unit

```json
{
  "unitId": 38,
  "conversionFactor": 12,
  "isDefaultPurchaseUnit": true,
  "isDefaultSalesUnit": false
}
```

`conversionFactor` means the number of product base units represented by one selected unit, matching the schema comments. For example, one carton containing 12 pieces has factor 12 when piece is the base unit.

### Add an additional barcode

```json
{
  "productUnitId": 123,
  "barcode": "6220000000001",
  "barcodeType": "EAN13",
  "isPrimary": false
}
```

Active barcode values are globally unique. At most one active primary barcode is allowed per product. Barcode deletion is a soft deactivation so historical identifiers remain auditable.

### Link a supplier

```json
{
  "supplierId": 8,
  "supplierProductCode": "SUP-ITEM-01",
  "supplierProductName": "اسم الصنف عند المورد",
  "lastPurchasePrice": 125.50,
  "leadTimeDays": 2,
  "isPreferred": true,
  "isActive": true
}
```

The supplier ID is validated against an active party with a `SUPPLIER` role and an active supplier profile.

## Inventory insight endpoints

| Method | Route | Purpose |
|---|---|---|
| GET | `/api/v1/inventory/movements` | Append-only stock movement history with warehouse/product/type/date filters |
| GET | `/api/v1/inventory/mwa` | Moving weighted-average balance by product and warehouse |
| GET | `/api/v1/inventory/mwa/ledger` | Cost ledger history for receipts, issues, adjustments, openings, and reversals |
| GET | `/api/v1/inventory/mwa/total-value` | Aggregate inventory value by warehouse (does not expose SKU-level cost) |
| GET | `/api/v1/inventory/expiry-alerts` | Available quantities expiring within the configured 21-day window |

All list endpoints support `limit` (1–200) and `offset`. Product/warehouse filters are optional. Expiry alert `withinDays` is 1–21 because the existing source view is explicitly defined for the next 21 days.

Examples:

```bash
curl "http://localhost:5080/api/v1/inventory/movements?warehouseId=1&productId=2&limit=50"
curl "http://localhost:5080/api/v1/inventory/mwa?warehouseId=1"
curl "http://localhost:5080/api/v1/inventory/mwa/ledger?productId=2&warehouseId=1"
curl "http://localhost:5080/api/v1/inventory/mwa/total-value"
curl "http://localhost:5080/api/v1/inventory/expiry-alerts?withinDays=21"
```

## Integrity and compatibility safeguards

- Product brand and base unit are validated as active lookups before creation.
- Product category IDs are validated; release 1 categories remain flat.
- Product base-unit mapping is created automatically with factor `1`.
- Product-unit conversion or reassignment is blocked once stock, movement, receipt, reservation, purchase/sales, returns, barcode, or price history references it.
- The base unit cannot be removed. If a default alternative unit is removed while unused, the base unit is restored as the default.
- Product barcodes and supplier links are deactivated rather than hard-deleted.
- Supplier links require an active supplier profile.
- Writes use database transactions. The patch is additive and leaves existing controllers and repositories in place.

## Apply and validate

1. Apply the script `APPLY_BACKEND_CATALOG_INVENTORY_PATCH.sh` from the repository root.
2. Stop the currently running API process with Ctrl+C.
3. Run `dotnet build backend/ERP.slnx`.
4. Run `dotnet test backend/ERP.slnx`.
5. Restart the API and run `VERIFY_BACKEND_CATALOG_INVENTORY_APIS.sh`.

The development container used to prepare this patch did not have the .NET SDK or a PostgreSQL instance, so it could not run a C# build or database integration test. Those must be run on the Fedora development machine against its configured database before treating the APIs as verified.

## Security note before deployment

The current API host in this project does not yet configure server-side authentication/authorization. The new MWA detail and cost-ledger endpoints expose SKU-level inventory cost. Keep this patch in the trusted local development environment; do not expose these cost routes to end users or the public network until backend identity/RBAC policies are implemented and applied to the cost endpoints. The aggregate total-value endpoint is the less detailed owner-reporting view, but it also still needs the appropriate server-side policy.
