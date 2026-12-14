using System.Data;
using System.Data.Common;
using ERP.Application.Catalog;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Catalog;

public sealed class ProductManagementRepository : IProductManagementRepository
{
    private static readonly HashSet<string> BarcodeTypes = ["EAN13", "EAN8", "UPC", "INTERNAL", "OTHER"];
    private readonly ErpDbContext _db;

    public ProductManagementRepository(ErpDbContext db) => _db = db;

    public Task<IReadOnlyList<CatalogUnitDto>> GetUnitsAsync(bool includeInactive, CancellationToken cancellationToken) =>
        WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT unit_id, code, name, is_active
                FROM catalog.units
                WHERE @include_inactive OR is_active
                ORDER BY name, unit_id;
                """;
            AddParameter(command, "include_inactive", DbType.Boolean, includeInactive);
            var rows = new List<CatalogUnitDto>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new CatalogUnitDto
                {
                    UnitId = reader.GetInt64(0),
                    Code = reader.GetString(1),
                    Name = reader.GetString(2),
                    IsActive = reader.GetBoolean(3)
                });
            }
            return (IReadOnlyList<CatalogUnitDto>)rows;
        }, cancellationToken);

    public async Task<ProductDetailDto?> GetProductDetailsAsync(long productId, CancellationToken cancellationToken)
    {
        if (productId <= 0) throw new ArgumentOutOfRangeException(nameof(productId));

        return await WithConnectionAsync(async connection =>
        {
            ProductCatalogItemDto? product;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = ProductSelectSql + " WHERE p.product_id = @product_id;";
                AddParameter(command, "product_id", DbType.Int64, productId);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                product = await reader.ReadAsync(cancellationToken)
                    ? ReadProduct(reader)
                    : null;
            }

            if (product is null) return null;

            var units = new List<ProductUnitDto>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT pu.product_unit_id, pu.product_id, pu.unit_id, u.code, u.name,
                           pu.conversion_factor, (p.base_unit_id = pu.unit_id) AS is_base_unit,
                           pu.is_default_purchase_unit, pu.is_default_sales_unit
                    FROM catalog.product_units pu
                    JOIN catalog.units u ON u.unit_id = pu.unit_id
                    JOIN catalog.products p ON p.product_id = pu.product_id
                    WHERE pu.product_id = @product_id
                    ORDER BY is_base_unit DESC, u.name, pu.product_unit_id;
                    """;
                AddParameter(command, "product_id", DbType.Int64, productId);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    units.Add(new ProductUnitDto
                    {
                        ProductUnitId = reader.GetInt64(0),
                        ProductId = reader.GetInt64(1),
                        UnitId = reader.GetInt64(2),
                        UnitCode = reader.GetString(3),
                        UnitName = reader.GetString(4),
                        ConversionFactor = reader.GetDecimal(5),
                        IsBaseUnit = reader.GetBoolean(6),
                        IsDefaultPurchaseUnit = reader.GetBoolean(7),
                        IsDefaultSalesUnit = reader.GetBoolean(8)
                    });
                }
            }

            var barcodes = new List<ProductBarcodeDto>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT product_barcode_id, product_id, product_unit_id, barcode,
                           barcode_type, is_primary, is_active, source
                    FROM catalog.product_barcodes
                    WHERE product_id = @product_id
                    ORDER BY is_active DESC, is_primary DESC, barcode;
                    """;
                AddParameter(command, "product_id", DbType.Int64, productId);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken)) barcodes.Add(ReadBarcode(reader));
            }

            var categories = new List<ProductCategoryDto>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT c.category_id, c.code, c.name, c.is_active,
                           (SELECT COUNT(*) FROM catalog.product_category_assignments x WHERE x.category_id = c.category_id) AS product_count
                    FROM catalog.product_category_assignments a
                    JOIN catalog.product_categories c ON c.category_id = a.category_id
                    WHERE a.product_id = @product_id
                    ORDER BY a.is_primary DESC, c.name;
                    """;
                AddParameter(command, "product_id", DbType.Int64, productId);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    categories.Add(new ProductCategoryDto
                    {
                        CategoryId = reader.GetInt64(0), Code = reader.GetString(1),
                        Name = reader.GetString(2), IsActive = reader.GetBoolean(3),
                        ProductCount = reader.GetInt64(4)
                    });
                }
            }

            var suppliers = new List<ProductSupplierDto>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT sp.supplier_product_id, sp.supplier_id, COALESCE(e.display_name, e.name),
                           sp.product_id, sp.supplier_product_code, sp.supplier_product_name,
                           sp.last_purchase_price, sp.lead_time_days, sp.is_preferred, sp.is_active
                    FROM catalog.supplier_products sp
                    LEFT JOIN party.business_entities e ON e.entity_id = sp.supplier_id
                    WHERE sp.product_id = @product_id
                    ORDER BY sp.is_preferred DESC, COALESCE(e.display_name, e.name), sp.supplier_id;
                    """;
                AddParameter(command, "product_id", DbType.Int64, productId);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    suppliers.Add(new ProductSupplierDto
                    {
                        SupplierProductId = reader.GetInt64(0), SupplierId = reader.GetInt64(1),
                        SupplierName = reader.IsDBNull(2) ? $"Supplier #{reader.GetInt64(1)}" : reader.GetString(2),
                        ProductId = reader.GetInt64(3),
                        SupplierProductCode = reader.IsDBNull(4) ? null : reader.GetString(4),
                        SupplierProductName = reader.IsDBNull(5) ? null : reader.GetString(5),
                        LastPurchasePrice = reader.IsDBNull(6) ? null : reader.GetDecimal(6),
                        LeadTimeDays = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                        IsPreferred = reader.GetBoolean(8), IsActive = reader.GetBoolean(9)
                    });
                }
            }

            return new ProductDetailDto
            {
                Product = product,
                Units = units,
                Barcodes = barcodes,
                Categories = categories,
                Suppliers = suppliers
            };
        }, cancellationToken);
    }

    public Task<long> CreateProductAsync(CreateProductRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            ValidateProductFields(request.ProductCode, request.Name, request.MinimumStock);
            ValidateBarcodeType(request.PrimaryBarcodeType);
            await EnsureLookupExistsAsync(connection, transaction, "catalog.brands", "brand_id", request.BrandId, "Active brand");
            await EnsureLookupExistsAsync(connection, transaction, "catalog.units", "unit_id", request.BaseUnitId, "Active base unit");
            var (categoryIds, primaryCategoryId) = NormalizeCategories(request.CategoryIds, request.PrimaryCategoryId);
            foreach (var categoryId in categoryIds)
                await EnsureLookupExistsAsync(connection, transaction, "catalog.product_categories", "category_id", categoryId, "Active category");

            var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO catalog.products
                    (product_code, name, category_id, brand_id, base_unit_id, minimum_stock, expiry_required, is_active)
                VALUES
                    (@product_code, @name, @primary_category_id, @brand_id, @base_unit_id, @minimum_stock, @expiry_required, TRUE)
                RETURNING product_id;
                """;
            AddParameter(insert, "product_code", DbType.String, request.ProductCode.Trim());
            AddParameter(insert, "name", DbType.String, request.Name.Trim());
            AddParameter(insert, "primary_category_id", DbType.Int64, primaryCategoryId);
            AddParameter(insert, "brand_id", DbType.Int64, request.BrandId);
            AddParameter(insert, "base_unit_id", DbType.Int64, request.BaseUnitId);
            AddParameter(insert, "minimum_stock", DbType.Decimal, request.MinimumStock);
            AddParameter(insert, "expiry_required", DbType.Boolean, request.ExpiryRequired);
            var productId = Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken));

            var baseUnitCommand = connection.CreateCommand();
            baseUnitCommand.Transaction = transaction;
            baseUnitCommand.CommandText = """
                INSERT INTO catalog.product_units
                    (product_id, unit_id, conversion_factor, is_default_purchase_unit, is_default_sales_unit)
                VALUES (@product_id, @unit_id, 1, TRUE, TRUE)
                RETURNING product_unit_id;
                """;
            AddParameter(baseUnitCommand, "product_id", DbType.Int64, productId);
            AddParameter(baseUnitCommand, "unit_id", DbType.Int64, request.BaseUnitId);
            var baseProductUnitId = Convert.ToInt64(await baseUnitCommand.ExecuteScalarAsync(cancellationToken));

            foreach (var categoryId in categoryIds)
            {
                var categoryCommand = connection.CreateCommand();
                categoryCommand.Transaction = transaction;
                categoryCommand.CommandText = """
                    INSERT INTO catalog.product_category_assignments(product_id, category_id, is_primary)
                    VALUES (@product_id, @category_id, @is_primary)
                    ON CONFLICT (product_id, category_id) DO UPDATE SET is_primary = EXCLUDED.is_primary;
                    """;
                AddParameter(categoryCommand, "product_id", DbType.Int64, productId);
                AddParameter(categoryCommand, "category_id", DbType.Int64, categoryId);
                AddParameter(categoryCommand, "is_primary", DbType.Boolean, primaryCategoryId == categoryId);
                await categoryCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            if (!string.IsNullOrWhiteSpace(request.PrimaryBarcode))
            {
                ValidateBarcode(request.PrimaryBarcode);
                var barcodeCommand = connection.CreateCommand();
                barcodeCommand.Transaction = transaction;
                barcodeCommand.CommandText = """
                    INSERT INTO catalog.product_barcodes
                        (product_id, product_unit_id, barcode, barcode_type, is_primary, is_active, source)
                    VALUES (@product_id, @product_unit_id, @barcode, @barcode_type, TRUE, TRUE, 'MANUAL');
                    """;
                AddParameter(barcodeCommand, "product_id", DbType.Int64, productId);
                AddParameter(barcodeCommand, "product_unit_id", DbType.Int64, baseProductUnitId);
                AddParameter(barcodeCommand, "barcode", DbType.String, request.PrimaryBarcode.Trim());
                AddParameter(barcodeCommand, "barcode_type", DbType.String, request.PrimaryBarcodeType.Trim().ToUpperInvariant());
                await barcodeCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            return productId;
        }, cancellationToken);

    public Task UpdateProductAsync(long productId, UpdateProductRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            if (productId <= 0) throw new ArgumentOutOfRangeException(nameof(productId));
            ValidateProductFields(request.ProductCode, request.Name, request.MinimumStock);
            await EnsureProductExistsAsync(connection, transaction, productId);
            await EnsureLookupExistsAsync(connection, transaction, "catalog.brands", "brand_id", request.BrandId, "Active brand");

            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE catalog.products
                   SET product_code = @product_code,
                       name = @name,
                       brand_id = @brand_id,
                       minimum_stock = @minimum_stock,
                       expiry_required = @expiry_required,
                       is_active = @is_active,
                       updated_at = now(),
                       version = version + 1
                 WHERE product_id = @product_id;
                """;
            AddParameter(command, "product_code", DbType.String, request.ProductCode.Trim());
            AddParameter(command, "name", DbType.String, request.Name.Trim());
            AddParameter(command, "brand_id", DbType.Int64, request.BrandId);
            AddParameter(command, "minimum_stock", DbType.Decimal, request.MinimumStock);
            AddParameter(command, "expiry_required", DbType.Boolean, request.ExpiryRequired);
            AddParameter(command, "is_active", DbType.Boolean, request.IsActive);
            AddParameter(command, "product_id", DbType.Int64, productId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public Task SetProductCategoriesAsync(long productId, SetProductCategoriesRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureProductExistsAsync(connection, transaction, productId);
            var (categoryIds, primaryCategoryId) = NormalizeCategories(request.CategoryIds, request.PrimaryCategoryId);
            foreach (var categoryId in categoryIds)
                await EnsureLookupExistsAsync(connection, transaction, "catalog.product_categories", "category_id", categoryId, "Active category");

            var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM catalog.product_category_assignments WHERE product_id = @product_id;";
            AddParameter(delete, "product_id", DbType.Int64, productId);
            await delete.ExecuteNonQueryAsync(cancellationToken);

            foreach (var categoryId in categoryIds)
            {
                var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO catalog.product_category_assignments(product_id, category_id, is_primary)
                    VALUES (@product_id, @category_id, @is_primary);
                    """;
                AddParameter(insert, "product_id", DbType.Int64, productId);
                AddParameter(insert, "category_id", DbType.Int64, categoryId);
                AddParameter(insert, "is_primary", DbType.Boolean, primaryCategoryId == categoryId);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }
            return true;
        }, cancellationToken);

    public Task<long> AddProductUnitAsync(long productId, UpsertProductUnitRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            ValidateProductUnitRequest(request);
            var baseUnitId = await GetBaseUnitIdAsync(connection, transaction, productId);
            await EnsureLookupExistsAsync(connection, transaction, "catalog.units", "unit_id", request.UnitId, "Active unit");
            if (request.UnitId == baseUnitId && request.ConversionFactor != 1m)
                throw new InvalidOperationException("The product base unit must have a conversion factor of exactly 1.");

            await ResetDefaultUnitFlagsAsync(connection, transaction, productId, request.IsDefaultPurchaseUnit, request.IsDefaultSalesUnit);
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO catalog.product_units
                    (product_id, unit_id, conversion_factor, is_default_purchase_unit, is_default_sales_unit)
                VALUES (@product_id, @unit_id, @conversion_factor, @default_purchase, @default_sales)
                RETURNING product_unit_id;
                """;
            AddParameter(command, "product_id", DbType.Int64, productId);
            AddParameter(command, "unit_id", DbType.Int64, request.UnitId);
            AddParameter(command, "conversion_factor", DbType.Decimal, request.ConversionFactor);
            AddParameter(command, "default_purchase", DbType.Boolean, request.IsDefaultPurchaseUnit);
            AddParameter(command, "default_sales", DbType.Boolean, request.IsDefaultSalesUnit);
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
        }, cancellationToken);

    public Task UpdateProductUnitAsync(long productId, long productUnitId, UpsertProductUnitRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            ValidateProductUnitRequest(request);
            var baseUnitId = await GetBaseUnitIdAsync(connection, transaction, productId);
            var oldUnitId = await GetProductUnitIdAsync(connection, transaction, productId, productUnitId);
            await EnsureLookupExistsAsync(connection, transaction, "catalog.units", "unit_id", request.UnitId, "Active unit");
            if (request.UnitId == baseUnitId && request.ConversionFactor != 1m)
                throw new InvalidOperationException("The product base unit must have a conversion factor of exactly 1.");

            var oldConversion = await GetProductUnitConversionAsync(connection, transaction, productId, productUnitId);
            var hasHistory = await HasProductUnitHistoryAsync(connection, transaction, productId, oldUnitId, productUnitId);
            if (hasHistory && (oldUnitId != request.UnitId || oldConversion != request.ConversionFactor))
                throw new InvalidOperationException("This product unit is already used by stock or commercial history and its unit or conversion cannot be changed. Add a new unit instead.");

            await ResetDefaultUnitFlagsAsync(connection, transaction, productId, request.IsDefaultPurchaseUnit, request.IsDefaultSalesUnit, productUnitId);
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE catalog.product_units
                   SET unit_id = @unit_id,
                       conversion_factor = @conversion_factor,
                       is_default_purchase_unit = @default_purchase,
                       is_default_sales_unit = @default_sales
                 WHERE product_unit_id = @product_unit_id AND product_id = @product_id;
                """;
            AddParameter(command, "unit_id", DbType.Int64, request.UnitId);
            AddParameter(command, "conversion_factor", DbType.Decimal, request.ConversionFactor);
            AddParameter(command, "default_purchase", DbType.Boolean, request.IsDefaultPurchaseUnit);
            AddParameter(command, "default_sales", DbType.Boolean, request.IsDefaultSalesUnit);
            AddParameter(command, "product_unit_id", DbType.Int64, productUnitId);
            AddParameter(command, "product_id", DbType.Int64, productId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public Task DeleteProductUnitAsync(long productId, long productUnitId, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            var unitId = await GetProductUnitIdAsync(connection, transaction, productId, productUnitId);
            var baseUnitId = await GetBaseUnitIdAsync(connection, transaction, productId);
            if (unitId == baseUnitId)
                throw new InvalidOperationException("The base unit cannot be removed from a product.");
            if (await HasProductUnitHistoryAsync(connection, transaction, productId, unitId, productUnitId))
                throw new InvalidOperationException("This product unit is used by barcodes, prices, stock, or documents and cannot be deleted.");

            var flags = await GetProductUnitDefaultFlagsAsync(connection, transaction, productId, productUnitId);
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM catalog.product_units WHERE product_id = @product_id AND product_unit_id = @product_unit_id;";
            AddParameter(command, "product_id", DbType.Int64, productId);
            AddParameter(command, "product_unit_id", DbType.Int64, productUnitId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            if (flags.IsDefaultPurchaseUnit || flags.IsDefaultSalesUnit)
            {
                var restore = connection.CreateCommand();
                restore.Transaction = transaction;
                restore.CommandText = """
                    UPDATE catalog.product_units
                       SET is_default_purchase_unit = is_default_purchase_unit OR @default_purchase,
                           is_default_sales_unit = is_default_sales_unit OR @default_sales
                     WHERE product_id = @product_id AND unit_id = @base_unit_id;
                    """;
                AddParameter(restore, "default_purchase", DbType.Boolean, flags.IsDefaultPurchaseUnit);
                AddParameter(restore, "default_sales", DbType.Boolean, flags.IsDefaultSalesUnit);
                AddParameter(restore, "product_id", DbType.Int64, productId);
                AddParameter(restore, "base_unit_id", DbType.Int64, baseUnitId);
                await restore.ExecuteNonQueryAsync(cancellationToken);
            }
            return true;
        }, cancellationToken);

    public Task<long> AddProductBarcodeAsync(long productId, UpsertProductBarcodeRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            ValidateBarcode(request.Barcode);
            ValidateBarcodeType(request.BarcodeType);
            await EnsureProductExistsAsync(connection, transaction, productId);
            await EnsureProductUnitBelongsAsync(connection, transaction, productId, request.ProductUnitId);
            if (request.IsPrimary) await ClearPrimaryBarcodeAsync(connection, transaction, productId, null);

            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO catalog.product_barcodes
                    (product_id, product_unit_id, barcode, barcode_type, is_primary, is_active, source)
                VALUES (@product_id, @product_unit_id, @barcode, @barcode_type, @is_primary, TRUE, 'MANUAL')
                RETURNING product_barcode_id;
                """;
            AddParameter(command, "product_id", DbType.Int64, productId);
            AddParameter(command, "product_unit_id", DbType.Int64, request.ProductUnitId);
            AddParameter(command, "barcode", DbType.String, request.Barcode.Trim());
            AddParameter(command, "barcode_type", DbType.String, request.BarcodeType.Trim().ToUpperInvariant());
            AddParameter(command, "is_primary", DbType.Boolean, request.IsPrimary);
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
        }, cancellationToken);

    public Task UpdateProductBarcodeAsync(long productId, long barcodeId, UpsertProductBarcodeRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            ValidateBarcode(request.Barcode);
            ValidateBarcodeType(request.BarcodeType);
            await EnsureProductUnitBelongsAsync(connection, transaction, productId, request.ProductUnitId);
            await EnsureBarcodeBelongsAsync(connection, transaction, productId, barcodeId);
            if (request.IsPrimary) await ClearPrimaryBarcodeAsync(connection, transaction, productId, barcodeId);

            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE catalog.product_barcodes
                   SET product_unit_id = @product_unit_id,
                       barcode = @barcode,
                       barcode_type = @barcode_type,
                       is_primary = @is_primary,
                       is_active = TRUE
                 WHERE product_id = @product_id AND product_barcode_id = @barcode_id;
                """;
            AddParameter(command, "product_unit_id", DbType.Int64, request.ProductUnitId);
            AddParameter(command, "barcode", DbType.String, request.Barcode.Trim());
            AddParameter(command, "barcode_type", DbType.String, request.BarcodeType.Trim().ToUpperInvariant());
            AddParameter(command, "is_primary", DbType.Boolean, request.IsPrimary);
            AddParameter(command, "product_id", DbType.Int64, productId);
            AddParameter(command, "barcode_id", DbType.Int64, barcodeId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public Task DeactivateProductBarcodeAsync(long productId, long barcodeId, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureBarcodeBelongsAsync(connection, transaction, productId, barcodeId);
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE catalog.product_barcodes
                   SET is_active = FALSE, is_primary = FALSE
                 WHERE product_id = @product_id AND product_barcode_id = @barcode_id;
                """;
            AddParameter(command, "product_id", DbType.Int64, productId);
            AddParameter(command, "barcode_id", DbType.Int64, barcodeId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public Task<long> UpsertProductSupplierAsync(long productId, UpsertProductSupplierRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            if (request.SupplierId <= 0) throw new ArgumentException("SupplierId must be positive.");
            if (request.LastPurchasePrice is < 0) throw new ArgumentException("LastPurchasePrice cannot be negative.");
            if (request.LeadTimeDays is < 0) throw new ArgumentException("LeadTimeDays cannot be negative.");
            await EnsureProductExistsAsync(connection, transaction, productId);
            var validSupplier = await ScalarAsync<bool>(connection, transaction, """
                SELECT EXISTS (
                    SELECT 1
                    FROM party.business_entities e
                    JOIN party.entity_roles r ON r.entity_id = e.entity_id AND r.role_code = 'SUPPLIER'
                    JOIN party.supplier_profiles sp ON sp.entity_id = e.entity_id
                    WHERE e.entity_id = @supplier_id AND e.status = 'ACTIVE' AND sp.status = 'ACTIVE'
                );
                """, cancellationToken, ("supplier_id", DbType.Int64, request.SupplierId));
            if (!validSupplier) throw new ArgumentException("The selected supplier does not exist or is not active.");

            if (request.IsPreferred)
            {
                var reset = connection.CreateCommand();
                reset.Transaction = transaction;
                reset.CommandText = "UPDATE catalog.supplier_products SET is_preferred = FALSE WHERE product_id = @product_id AND supplier_id <> @supplier_id AND is_preferred;";
                AddParameter(reset, "product_id", DbType.Int64, productId);
                AddParameter(reset, "supplier_id", DbType.Int64, request.SupplierId);
                await reset.ExecuteNonQueryAsync(cancellationToken);
            }

            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO catalog.supplier_products
                    (supplier_id, product_id, supplier_product_code, supplier_product_name,
                     last_purchase_price, lead_time_days, is_preferred, is_active, updated_at)
                VALUES
                    (@supplier_id, @product_id, @supplier_product_code, @supplier_product_name,
                     @last_purchase_price, @lead_time_days, @is_preferred, @is_active, now())
                ON CONFLICT (supplier_id, product_id) DO UPDATE SET
                    supplier_product_code = EXCLUDED.supplier_product_code,
                    supplier_product_name = EXCLUDED.supplier_product_name,
                    last_purchase_price = EXCLUDED.last_purchase_price,
                    lead_time_days = EXCLUDED.lead_time_days,
                    is_preferred = EXCLUDED.is_preferred,
                    is_active = EXCLUDED.is_active,
                    updated_at = now()
                RETURNING supplier_product_id;
                """;
            AddParameter(command, "supplier_id", DbType.Int64, request.SupplierId);
            AddParameter(command, "product_id", DbType.Int64, productId);
            AddParameter(command, "supplier_product_code", DbType.String, request.SupplierProductCode);
            AddParameter(command, "supplier_product_name", DbType.String, request.SupplierProductName);
            AddParameter(command, "last_purchase_price", DbType.Decimal, request.LastPurchasePrice);
            AddParameter(command, "lead_time_days", DbType.Int32, request.LeadTimeDays);
            AddParameter(command, "is_preferred", DbType.Boolean, request.IsPreferred);
            AddParameter(command, "is_active", DbType.Boolean, request.IsActive);
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
        }, cancellationToken);

    public Task DeactivateProductSupplierAsync(long productId, long supplierProductId, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE catalog.supplier_products SET is_active = FALSE, is_preferred = FALSE, updated_at = now() WHERE product_id = @product_id AND supplier_product_id = @supplier_product_id;";
            AddParameter(command, "product_id", DbType.Int64, productId);
            AddParameter(command, "supplier_product_id", DbType.Int64, supplierProductId);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                throw new KeyNotFoundException("Supplier-product link was not found.");
            return true;
        }, cancellationToken);

    public Task<long> CreateBrandAsync(CreateCatalogLookupRequest request, CancellationToken cancellationToken) =>
        CreateLookupAsync("catalog.brands", request, cancellationToken);

    public Task UpdateBrandAsync(long brandId, UpdateCatalogLookupRequest request, CancellationToken cancellationToken) =>
        UpdateLookupAsync("catalog.brands", "brand_id", brandId, request, cancellationToken);

    public Task<long> CreateCategoryAsync(CreateCatalogLookupRequest request, CancellationToken cancellationToken) =>
        CreateLookupAsync("catalog.product_categories", request, cancellationToken);

    public Task UpdateCategoryAsync(long categoryId, UpdateCatalogLookupRequest request, CancellationToken cancellationToken) =>
        UpdateLookupAsync("catalog.product_categories", "category_id", categoryId, request, cancellationToken);

    public Task<long> CreateUnitAsync(CreateCatalogLookupRequest request, CancellationToken cancellationToken) =>
        CreateLookupAsync("catalog.units", request, cancellationToken);

    public Task UpdateUnitAsync(long unitId, UpdateCatalogLookupRequest request, CancellationToken cancellationToken) =>
        UpdateLookupAsync("catalog.units", "unit_id", unitId, request, cancellationToken);

    private Task<long> CreateLookupAsync(string table, CreateCatalogLookupRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            ValidateLookup(request.Code, request.Name, table == "catalog.units" ? 30 : 80);
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"INSERT INTO {table}(code, name, is_active) VALUES (@code, @name, @is_active) RETURNING {LookupIdColumn(table)};";
            AddParameter(command, "code", DbType.String, request.Code.Trim());
            AddParameter(command, "name", DbType.String, request.Name.Trim());
            AddParameter(command, "is_active", DbType.Boolean, request.IsActive);
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
        }, cancellationToken);

    private Task UpdateLookupAsync(string table, string idColumn, long id, UpdateCatalogLookupRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
            ValidateLookup(request.Code, request.Name, table == "catalog.units" ? 30 : 80);
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            var updatedAt = table == "catalog.units" ? "" : ", updated_at = now()";
            command.CommandText = $"UPDATE {table} SET code = @code, name = @name, is_active = @is_active{updatedAt} WHERE {idColumn} = @id;";
            AddParameter(command, "code", DbType.String, request.Code.Trim());
            AddParameter(command, "name", DbType.String, request.Name.Trim());
            AddParameter(command, "is_active", DbType.Boolean, request.IsActive);
            AddParameter(command, "id", DbType.Int64, id);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                throw new KeyNotFoundException("Lookup record was not found.");
            return true;
        }, cancellationToken);

    private static string LookupIdColumn(string table) => table switch
    {
        "catalog.brands" => "brand_id",
        "catalog.product_categories" => "category_id",
        "catalog.units" => "unit_id",
        _ => throw new ArgumentOutOfRangeException(nameof(table))
    };

    private static string ProductSelectSql => """
        SELECT
            p.product_id, p.product_code, p.name,
            COALESCE((SELECT pb.barcode FROM catalog.product_barcodes pb
                      WHERE pb.product_id = p.product_id AND pb.is_active
                      ORDER BY pb.is_primary DESC, pb.product_barcode_id LIMIT 1), p.barcode) AS barcode,
            p.brand_id, b.name AS brand_name,
            p.base_unit_id, u.name AS base_unit_name,
            p.minimum_stock, p.expiry_required, p.is_active, p.created_at,
            COALESCE((SELECT array_agg(a.category_id ORDER BY a.is_primary DESC, a.category_id)
                      FROM catalog.product_category_assignments a WHERE a.product_id = p.product_id), ARRAY[]::bigint[]) AS category_ids,
            COALESCE((SELECT array_agg(c.name ORDER BY a.is_primary DESC, c.name)
                      FROM catalog.product_category_assignments a JOIN catalog.product_categories c ON c.category_id = a.category_id
                      WHERE a.product_id = p.product_id), ARRAY[]::text[]) AS category_names,
            (SELECT COUNT(*) FROM catalog.product_units pu WHERE pu.product_id = p.product_id) AS units_count,
            (SELECT COUNT(*) FROM catalog.product_barcodes pb WHERE pb.product_id = p.product_id AND pb.is_active) AS barcodes_count,
            (SELECT COUNT(*) FROM catalog.supplier_products sp WHERE sp.product_id = p.product_id AND sp.is_active) AS suppliers_count
        FROM catalog.products p
        LEFT JOIN catalog.brands b ON b.brand_id = p.brand_id
        LEFT JOIN catalog.units u ON u.unit_id = p.base_unit_id
        """;

    private static ProductCatalogItemDto ReadProduct(DbDataReader reader) => new()
    {
        ProductId = reader.GetInt64(0), ProductCode = reader.GetString(1), Name = reader.GetString(2),
        Barcode = reader.IsDBNull(3) ? null : reader.GetString(3),
        BrandId = reader.IsDBNull(4) ? null : reader.GetInt64(4),
        BrandName = reader.IsDBNull(5) ? null : reader.GetString(5),
        BaseUnitId = reader.IsDBNull(6) ? null : reader.GetInt64(6),
        BaseUnitName = reader.IsDBNull(7) ? null : reader.GetString(7),
        MinimumStock = reader.GetDecimal(8), ExpiryRequired = reader.GetBoolean(9),
        IsActive = reader.GetBoolean(10), CreatedAt = reader.GetDateTime(11),
        CategoryIds = reader.GetFieldValue<long[]>(12), CategoryNames = reader.GetFieldValue<string[]>(13),
        UnitsCount = reader.GetInt64(14), BarcodesCount = reader.GetInt64(15), SuppliersCount = reader.GetInt64(16)
    };

    private static ProductBarcodeDto ReadBarcode(DbDataReader reader) => new()
    {
        ProductBarcodeId = reader.GetInt64(0), ProductId = reader.GetInt64(1),
        ProductUnitId = reader.IsDBNull(2) ? null : reader.GetInt64(2),
        Barcode = reader.GetString(3), BarcodeType = reader.GetString(4),
        IsPrimary = reader.GetBoolean(5), IsActive = reader.GetBoolean(6), Source = reader.GetString(7)
    };

    private static async Task EnsureProductExistsAsync(DbConnection connection, DbTransaction transaction, long productId)
    {
        if (productId <= 0) throw new ArgumentOutOfRangeException(nameof(productId));
        var existingId = await ScalarAsync<object?>(connection, transaction,
            "SELECT product_id FROM catalog.products WHERE product_id = @id FOR UPDATE;", CancellationToken.None,
            ("id", DbType.Int64, productId));
        if (existingId is null || existingId == DBNull.Value) throw new KeyNotFoundException("Product was not found.");
    }

    private static async Task EnsureLookupExistsAsync(DbConnection connection, DbTransaction transaction, string table, string idColumn, long id, string label)
    {
        if (id <= 0) throw new ArgumentException($"{label} ID must be positive.");
        var exists = await ScalarAsync<bool>(connection, transaction,
            $"SELECT EXISTS (SELECT 1 FROM {table} WHERE {idColumn} = @id AND is_active);", CancellationToken.None,
            ("id", DbType.Int64, id));
        if (!exists) throw new ArgumentException($"{label} was not found or is inactive.");
    }

    private static async Task<long> GetBaseUnitIdAsync(DbConnection connection, DbTransaction transaction, long productId)
    {
        var value = await ScalarAsync<object?>(connection, transaction,
            "SELECT base_unit_id FROM catalog.products WHERE product_id = @product_id FOR UPDATE;", CancellationToken.None,
            ("product_id", DbType.Int64, productId));
        if (value is null || value == DBNull.Value) throw new KeyNotFoundException("Product was not found or has no base unit.");
        return Convert.ToInt64(value);
    }

    private static async Task<long> GetProductUnitIdAsync(DbConnection connection, DbTransaction transaction, long productId, long productUnitId)
    {
        var value = await ScalarAsync<object?>(connection, transaction,
            "SELECT unit_id FROM catalog.product_units WHERE product_id = @product_id AND product_unit_id = @product_unit_id;", CancellationToken.None,
            ("product_id", DbType.Int64, productId), ("product_unit_id", DbType.Int64, productUnitId));
        if (value is null || value == DBNull.Value) throw new KeyNotFoundException("Product unit was not found.");
        return Convert.ToInt64(value);
    }

    private static async Task<(bool IsDefaultPurchaseUnit, bool IsDefaultSalesUnit)> GetProductUnitDefaultFlagsAsync(DbConnection connection, DbTransaction transaction, long productId, long productUnitId)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT is_default_purchase_unit, is_default_sales_unit FROM catalog.product_units WHERE product_id = @product_id AND product_unit_id = @product_unit_id;";
        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "product_unit_id", DbType.Int64, productUnitId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) throw new KeyNotFoundException("Product unit was not found.");
        return (reader.GetBoolean(0), reader.GetBoolean(1));
    }

    private static async Task<decimal> GetProductUnitConversionAsync(DbConnection connection, DbTransaction transaction, long productId, long productUnitId)
    {
        var value = await ScalarAsync<object?>(connection, transaction,
            "SELECT conversion_factor FROM catalog.product_units WHERE product_id = @product_id AND product_unit_id = @product_unit_id;", CancellationToken.None,
            ("product_id", DbType.Int64, productId), ("product_unit_id", DbType.Int64, productUnitId));
        if (value is null || value == DBNull.Value) throw new KeyNotFoundException("Product unit was not found.");
        return Convert.ToDecimal(value);
    }

    private static async Task EnsureProductUnitBelongsAsync(DbConnection connection, DbTransaction transaction, long productId, long? productUnitId)
    {
        if (productUnitId is null) return;
        var exists = await ScalarAsync<bool>(connection, transaction,
            "SELECT EXISTS (SELECT 1 FROM catalog.product_units WHERE product_id = @product_id AND product_unit_id = @product_unit_id);", CancellationToken.None,
            ("product_id", DbType.Int64, productId), ("product_unit_id", DbType.Int64, productUnitId.Value));
        if (!exists) throw new ArgumentException("ProductUnitId does not belong to this product.");
    }

    private static async Task EnsureBarcodeBelongsAsync(DbConnection connection, DbTransaction transaction, long productId, long barcodeId)
    {
        var exists = await ScalarAsync<bool>(connection, transaction,
            "SELECT EXISTS (SELECT 1 FROM catalog.product_barcodes WHERE product_id = @product_id AND product_barcode_id = @barcode_id);", CancellationToken.None,
            ("product_id", DbType.Int64, productId), ("barcode_id", DbType.Int64, barcodeId));
        if (!exists) throw new KeyNotFoundException("Product barcode was not found.");
    }

    private static async Task ClearPrimaryBarcodeAsync(DbConnection connection, DbTransaction transaction, long productId, long? exceptBarcodeId)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE catalog.product_barcodes SET is_primary = FALSE WHERE product_id = @product_id AND is_primary AND (@except_id IS NULL OR product_barcode_id <> @except_id);";
        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "except_id", DbType.Int64, exceptBarcodeId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ResetDefaultUnitFlagsAsync(DbConnection connection, DbTransaction transaction, long productId, bool defaultPurchase, bool defaultSales, long? exceptProductUnitId = null)
    {
        if (!defaultPurchase && !defaultSales) return;
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE catalog.product_units
               SET is_default_purchase_unit = CASE WHEN @default_purchase THEN FALSE ELSE is_default_purchase_unit END,
                   is_default_sales_unit = CASE WHEN @default_sales THEN FALSE ELSE is_default_sales_unit END
             WHERE product_id = @product_id
               AND (@except_id IS NULL OR product_unit_id <> @except_id);
            """;
        AddParameter(command, "default_purchase", DbType.Boolean, defaultPurchase);
        AddParameter(command, "default_sales", DbType.Boolean, defaultSales);
        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "except_id", DbType.Int64, exceptProductUnitId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<bool> HasProductUnitHistoryAsync(DbConnection connection, DbTransaction transaction, long productId, long unitId, long productUnitId)
    {
        return await ScalarAsync<bool>(connection, transaction, """
            SELECT
                EXISTS (SELECT 1 FROM inventory.stock_balances WHERE product_id = @product_id AND unit_id = @unit_id)
                OR EXISTS (SELECT 1 FROM inventory.stock_movements WHERE product_id = @product_id AND unit_id = @unit_id)
                OR EXISTS (SELECT 1 FROM inventory.stock_reservation_lines WHERE product_id = @product_id AND unit_id = @unit_id)
                OR EXISTS (SELECT 1 FROM inventory.warehouse_receipt_lines WHERE product_id = @product_id AND unit_id = @unit_id)
                OR EXISTS (SELECT 1 FROM procurement.purchase_invoice_lines WHERE product_id = @product_id AND unit_id = @unit_id)
                OR EXISTS (SELECT 1 FROM sales.sales_invoice_lines WHERE product_id = @product_id AND unit_id = @unit_id)
                OR EXISTS (SELECT 1 FROM sales.sales_order_lines WHERE product_id = @product_id AND unit_id = @unit_id)
                OR EXISTS (SELECT 1 FROM returns.return_lines WHERE product_id = @product_id AND unit_id = @unit_id)
                OR EXISTS (SELECT 1 FROM catalog.product_barcodes WHERE product_unit_id = @product_unit_id)
                OR EXISTS (SELECT 1 FROM pricing.product_prices WHERE product_unit_id = @product_unit_id);
            """, CancellationToken.None,
            ("product_id", DbType.Int64, productId), ("unit_id", DbType.Int64, unitId), ("product_unit_id", DbType.Int64, productUnitId));
    }

    private static (long[] Ids, long? PrimaryId) NormalizeCategories(long[]? ids, long? primaryId)
    {
        var normalized = (ids ?? []).Where(x => x > 0).Distinct().ToArray();
        if (ids is not null && ids.Any(x => x <= 0)) throw new ArgumentException("Category IDs must be positive.");
        if (primaryId.HasValue && !normalized.Contains(primaryId.Value))
            throw new ArgumentException("PrimaryCategoryId must be included in CategoryIds.");
        var effectivePrimary = primaryId;
        if (!effectivePrimary.HasValue && normalized.Length > 0) effectivePrimary = normalized[0];
        return (normalized, effectivePrimary);
    }

    private static void ValidateProductFields(string productCode, string name, decimal minimumStock)
    {
        if (string.IsNullOrWhiteSpace(productCode) || productCode.Trim().Length > 100)
            throw new ArgumentException("ProductCode is required and cannot exceed 100 characters.");
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Product name is required.");
        if (name.Trim().Length > 500) throw new ArgumentException("Product name cannot exceed 500 characters.");
        if (minimumStock < 0) throw new ArgumentException("MinimumStock cannot be negative.");
    }

    private static void ValidateProductUnitRequest(UpsertProductUnitRequest request)
    {
        if (request.UnitId <= 0) throw new ArgumentException("UnitId must be positive.");
        if (request.ConversionFactor <= 0) throw new ArgumentException("ConversionFactor must be greater than zero.");
    }

    private static void ValidateBarcode(string barcode)
    {
        if (string.IsNullOrWhiteSpace(barcode) || barcode.Trim().Length > 100)
            throw new ArgumentException("Barcode is required and cannot exceed 100 characters.");
    }

    private static void ValidateBarcodeType(string? barcodeType)
    {
        if (string.IsNullOrWhiteSpace(barcodeType) || !BarcodeTypes.Contains(barcodeType.Trim().ToUpperInvariant()))
            throw new ArgumentException("BarcodeType must be one of EAN13, EAN8, UPC, INTERNAL, OTHER.");
    }

    private static void ValidateLookup(string code, string name, int maximumCodeLength)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Length > maximumCodeLength)
            throw new ArgumentException($"Code is required and cannot exceed {maximumCodeLength} characters.");
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 250)
            throw new ArgumentException("Name is required and cannot exceed 250 characters.");
    }

    private static async Task<T> ScalarAsync<T>(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken cancellationToken, params (string Name, DbType Type, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var item in parameters) AddParameter(command, item.Name, item.Type, item.Value);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        if (value is null || value == DBNull.Value) return default!;
        if (typeof(T) == typeof(object) || typeof(T).IsAssignableFrom(value.GetType())) return (T)value;
        return (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    private async Task<T> InTransactionAsync<T>(Func<DbConnection, DbTransaction, Task<T>> operation, CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;
        if (shouldClose) await _db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            try
            {
                var result = await operation(connection, transaction);
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }
        finally
        {
            if (shouldClose) await _db.Database.CloseConnectionAsync();
        }
    }

    private async Task<T> WithConnectionAsync<T>(Func<DbConnection, Task<T>> operation, CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;
        if (shouldClose) await _db.Database.OpenConnectionAsync(cancellationToken);
        try { return await operation(connection); }
        finally { if (shouldClose) await _db.Database.CloseConnectionAsync(); }
    }

    private static void AddParameter(DbCommand command, string name, DbType type, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
