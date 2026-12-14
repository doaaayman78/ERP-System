using System.Data;
using System.Data.Common;
using ERP.Application.Catalog;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Catalog;

public sealed class CatalogRepository : ICatalogRepository
{
    private readonly ErpDbContext _db;

    public CatalogRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<ProductCatalogItemDto>> GetProductsAsync(
        string? search,
        long? categoryId,
        long? brandId,
        bool includeInactive,
        int limit,
        int offset,
        CancellationToken cancellationToken)
    {
        return await WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();

            command.CommandText = """
                SELECT
                    p.product_id,
                    p.product_code,
                    p.name,

                    COALESCE(
                        (
                            SELECT pb.barcode
                            FROM catalog.product_barcodes pb
                            WHERE pb.product_id = p.product_id
                              AND pb.is_active = TRUE
                            ORDER BY
                                pb.is_primary DESC,
                                pb.created_at,
                                pb.product_barcode_id
                            LIMIT 1
                        ),
                        p.barcode
                    ) AS barcode,

                    b.brand_id,
                    b.name AS brand_name,
                    u.unit_id AS base_unit_id,
                    u.name AS base_unit_name,

                    p.minimum_stock,
                    p.expiry_required,
                    p.is_active,
                    p.created_at,

                    COALESCE(
                        (
                            SELECT array_agg(a.category_id ORDER BY a.category_id)
                            FROM catalog.product_category_assignments a
                            WHERE a.product_id = p.product_id
                        ),
                        ARRAY[]::bigint[]
                    ) AS category_ids,

                    COALESCE(
                        (
                            SELECT array_agg(c.name ORDER BY c.name)
                            FROM catalog.product_category_assignments a
                            JOIN catalog.product_categories c
                              ON c.category_id = a.category_id
                            WHERE a.product_id = p.product_id
                        ),
                        ARRAY[]::text[]
                    ) AS category_names,

                    (
                        SELECT COUNT(*)
                        FROM catalog.product_units pu
                        WHERE pu.product_id = p.product_id
                    ) AS units_count,

                    (
                        SELECT COUNT(*)
                        FROM catalog.product_barcodes pb
                        WHERE pb.product_id = p.product_id
                          AND pb.is_active = TRUE
                    ) AS barcodes_count,

                    (
                        SELECT COUNT(*)
                        FROM catalog.supplier_products sp
                        WHERE sp.product_id = p.product_id
                          AND sp.is_active = TRUE
                    ) AS suppliers_count

                FROM catalog.products p

                LEFT JOIN catalog.brands b
                    ON b.brand_id = p.brand_id

                LEFT JOIN catalog.units u
                    ON u.unit_id = p.base_unit_id

                WHERE
                    (@include_inactive = TRUE OR p.is_active = TRUE)

                    AND (
                        @category_id IS NULL
                        OR p.category_id = @category_id
                        OR EXISTS (
                            SELECT 1
                            FROM catalog.product_category_assignments a
                            WHERE a.product_id = p.product_id
                              AND a.category_id = @category_id
                        )
                    )

                    AND (
                        @brand_id IS NULL
                        OR p.brand_id = @brand_id
                    )

                    AND (
                        @search IS NULL
                        OR p.name ILIKE @search
                        OR p.product_code ILIKE @search
                        OR COALESCE(p.barcode, '') ILIKE @search
                        OR EXISTS (
                            SELECT 1
                            FROM catalog.product_barcodes pb
                            WHERE pb.product_id = p.product_id
                              AND pb.is_active = TRUE
                              AND pb.barcode ILIKE @search
                        )
                    )

                ORDER BY p.name, p.product_id
                LIMIT @limit
                OFFSET @offset;
                """;

            AddParameter(command, "include_inactive", DbType.Boolean, includeInactive);
            AddParameter(command, "category_id", DbType.Int64, categoryId);
            AddParameter(command, "brand_id", DbType.Int64, brandId);
            AddParameter(
                command,
                "search",
                DbType.String,
                string.IsNullOrWhiteSpace(search) ? null : $"%{search.Trim()}%");
            AddParameter(command, "limit", DbType.Int32, limit);
            AddParameter(command, "offset", DbType.Int32, offset);

            var products = new List<ProductCatalogItemDto>();

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                products.Add(new ProductCatalogItemDto
                {
                    ProductId = reader.GetInt64(0),
                    ProductCode = reader.GetString(1),
                    Name = reader.GetString(2),
                    Barcode = reader.IsDBNull(3) ? null : reader.GetString(3),

                    BrandId = reader.IsDBNull(4) ? null : reader.GetInt64(4),
                    BrandName = reader.IsDBNull(5) ? null : reader.GetString(5),

                    BaseUnitId = reader.IsDBNull(6) ? null : reader.GetInt64(6),
                    BaseUnitName = reader.IsDBNull(7) ? null : reader.GetString(7),

                    MinimumStock = reader.GetDecimal(8),
                    ExpiryRequired = reader.GetBoolean(9),
                    IsActive = reader.GetBoolean(10),
                    CreatedAt = reader.GetDateTime(11),

                    CategoryIds = reader.GetFieldValue<long[]>(12),
                    CategoryNames = reader.GetFieldValue<string[]>(13),

                    UnitsCount = reader.GetInt64(14),
                    BarcodesCount = reader.GetInt64(15),
                    SuppliersCount = reader.GetInt64(16)
                });
            }

            return (IReadOnlyList<ProductCatalogItemDto>)products;
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<ProductCategoryDto>> GetCategoriesAsync(
        bool includeInactive,
        CancellationToken cancellationToken)
    {
        return await WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();

            command.CommandText = """
                SELECT
                    c.category_id,
                    c.code,
                    c.name,
                    c.is_active,
                    COUNT(DISTINCT p.product_id) AS product_count
                FROM catalog.product_categories c

                LEFT JOIN catalog.product_category_assignments a
                    ON a.category_id = c.category_id

                LEFT JOIN catalog.products p
                    ON p.product_id = a.product_id
                   AND (@include_inactive = TRUE OR p.is_active = TRUE)

                WHERE (@include_inactive = TRUE OR c.is_active = TRUE)

                GROUP BY
                    c.category_id,
                    c.code,
                    c.name,
                    c.is_active

                ORDER BY c.name, c.category_id;
                """;

            AddParameter(command, "include_inactive", DbType.Boolean, includeInactive);

            var categories = new List<ProductCategoryDto>();

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                categories.Add(new ProductCategoryDto
                {
                    CategoryId = reader.GetInt64(0),
                    Code = reader.GetString(1),
                    Name = reader.GetString(2),
                    IsActive = reader.GetBoolean(3),
                    ProductCount = reader.GetInt64(4)
                });
            }

            return (IReadOnlyList<ProductCategoryDto>)categories;
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<ProductBrandDto>> GetBrandsAsync(
        bool includeInactive,
        CancellationToken cancellationToken)
    {
        return await WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();

            command.CommandText = """
                SELECT
                    b.brand_id,
                    b.code,
                    b.name,
                    b.is_active,
                    COUNT(p.product_id) AS product_count
                FROM catalog.brands b

                LEFT JOIN catalog.products p
                    ON p.brand_id = b.brand_id
                   AND (@include_inactive = TRUE OR p.is_active = TRUE)

                WHERE (@include_inactive = TRUE OR b.is_active = TRUE)

                GROUP BY
                    b.brand_id,
                    b.code,
                    b.name,
                    b.is_active

                ORDER BY b.name, b.brand_id;
                """;

            AddParameter(command, "include_inactive", DbType.Boolean, includeInactive);

            var brands = new List<ProductBrandDto>();

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                brands.Add(new ProductBrandDto
                {
                    BrandId = reader.GetInt64(0),
                    Code = reader.GetString(1),
                    Name = reader.GetString(2),
                    IsActive = reader.GetBoolean(3),
                    ProductCount = reader.GetInt64(4)
                });
            }

            return (IReadOnlyList<ProductBrandDto>)brands;
        }, cancellationToken);
    }

    private async Task<T> WithConnectionAsync<T>(
        Func<DbConnection, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;

        if (shouldClose)
        {
            await _db.Database.OpenConnectionAsync(cancellationToken);
        }

        try
        {
            return await operation(connection);
        }
        finally
        {
            if (shouldClose)
            {
                await _db.Database.CloseConnectionAsync();
            }
        }
    }

    private static void AddParameter(
        DbCommand command,
        string name,
        DbType type,
        object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
