using System.Data;
using System.Data.Common;
using ERP.Application.Inventory.Batches;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Inventory.Batches;

public sealed class BatchRepository : IBatchRepository
{
    private readonly ErpDbContext _db;

    public BatchRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<BatchStockDto>> GetBatchStockAsync(
        long? warehouseId,
        long? productId,
        string expiryStatus,
        int expiryWithinDays,
        int limit,
        int offset,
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
            await using var command = connection.CreateCommand();

            command.CommandText = """
                SELECT
                    s.batch_id,
                    b.batch_number,

                    s.product_id,
                    p.product_code,
                    p.name AS product_name,

                    s.unit_id,
                    u.code AS unit_code,
                    u.name AS unit_name,

                    s.warehouse_id,
                    w.name AS warehouse_name,

                    s.location_id,
                    l.name AS location_name,

                    b.expiry_date,

                    CASE
                        WHEN b.expiry_date IS NULL THEN NULL
                        ELSE (b.expiry_date - CURRENT_DATE)::INTEGER
                    END AS days_until_expiry,

                    CASE
                        WHEN s.batch_id IS NULL THEN 'UNTRACKED'
                        WHEN b.expiry_date IS NULL THEN 'NO_EXPIRY'
                        WHEN b.expiry_date < CURRENT_DATE THEN 'EXPIRED'
                        WHEN b.expiry_date <= CURRENT_DATE + @expiry_days THEN 'EXPIRING'
                        ELSE 'VALID'
                    END AS expiry_status,

                    s.quantity_on_hand,
                    s.quantity_reserved,

                    CASE
                        WHEN b.expiry_date < CURRENT_DATE THEN 0::NUMERIC
                        ELSE s.quantity_on_hand - s.quantity_reserved
                    END AS quantity_available

                FROM inventory.stock_balances s

                INNER JOIN catalog.products p
                    ON p.product_id = s.product_id

                INNER JOIN catalog.units u
                    ON u.unit_id = s.unit_id

                INNER JOIN inventory.warehouses w
                    ON w.warehouse_id = s.warehouse_id

                INNER JOIN inventory.storage_locations l
                    ON l.location_id = s.location_id

                LEFT JOIN inventory.inventory_batches b
                    ON b.batch_id = s.batch_id

                WHERE s.quantity_on_hand > 0
                  AND (@warehouse_id IS NULL OR s.warehouse_id = @warehouse_id)
                  AND (@product_id IS NULL OR s.product_id = @product_id)

                  AND (
                      @expiry_status = 'all'
                      OR (
                          @expiry_status = 'expired'
                          AND b.expiry_date < CURRENT_DATE
                      )
                      OR (
                          @expiry_status = 'expiring'
                          AND b.expiry_date >= CURRENT_DATE
                          AND b.expiry_date <= CURRENT_DATE + @expiry_days
                      )
                      OR (
                          @expiry_status = 'valid'
                          AND b.expiry_date > CURRENT_DATE + @expiry_days
                      )
                      OR (
                          @expiry_status = 'no-expiry'
                          AND s.batch_id IS NOT NULL
                          AND b.expiry_date IS NULL
                      )
                      OR (
                          @expiry_status = 'untracked'
                          AND s.batch_id IS NULL
                      )
                  )

                ORDER BY
                    b.expiry_date NULLS LAST,
                    s.warehouse_id,
                    s.product_id,
                    s.stock_balance_id

                LIMIT @limit
                OFFSET @offset;
                """;

            AddParameter(command, "warehouse_id", DbType.Int64,
                warehouseId.HasValue ? warehouseId.Value : DBNull.Value);

            AddParameter(command, "product_id", DbType.Int64,
                productId.HasValue ? productId.Value : DBNull.Value);

            AddParameter(command, "expiry_status", DbType.String, expiryStatus);
            AddParameter(command, "expiry_days", DbType.Int32, expiryWithinDays);
            AddParameter(command, "limit", DbType.Int32, limit);
            AddParameter(command, "offset", DbType.Int32, offset);

            var results = new List<BatchStockDto>();

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                var batchIdOrdinal = reader.GetOrdinal("batch_id");
                var batchNumberOrdinal = reader.GetOrdinal("batch_number");
                var expiryOrdinal = reader.GetOrdinal("expiry_date");
                var daysOrdinal = reader.GetOrdinal("days_until_expiry");

                results.Add(new BatchStockDto
                {
                    BatchId = reader.IsDBNull(batchIdOrdinal)
                        ? null
                        : reader.GetInt64(batchIdOrdinal),

                    BatchNumber = reader.IsDBNull(batchNumberOrdinal)
                        ? null
                        : reader.GetString(batchNumberOrdinal),

                    ProductId = reader.GetInt64(reader.GetOrdinal("product_id")),
                    ProductCode = reader.GetString(reader.GetOrdinal("product_code")),
                    ProductName = reader.GetString(reader.GetOrdinal("product_name")),

                    UnitId = reader.GetInt64(reader.GetOrdinal("unit_id")),
                    UnitCode = reader.GetString(reader.GetOrdinal("unit_code")),
                    UnitName = reader.GetString(reader.GetOrdinal("unit_name")),

                    WarehouseId = reader.GetInt64(reader.GetOrdinal("warehouse_id")),
                    WarehouseName = reader.GetString(reader.GetOrdinal("warehouse_name")),

                    LocationId = reader.GetInt64(reader.GetOrdinal("location_id")),
                    LocationName = reader.GetString(reader.GetOrdinal("location_name")),

                    ExpiryDate = reader.IsDBNull(expiryOrdinal)
                        ? null
                        : reader.GetDateTime(expiryOrdinal),

                    DaysUntilExpiry = reader.IsDBNull(daysOrdinal)
                        ? null
                        : reader.GetInt32(daysOrdinal),

                    ExpiryStatus = reader.GetString(
                        reader.GetOrdinal("expiry_status")),

                    QuantityOnHand = reader.GetDecimal(
                        reader.GetOrdinal("quantity_on_hand")),

                    QuantityReserved = reader.GetDecimal(
                        reader.GetOrdinal("quantity_reserved")),

                    QuantityAvailable = reader.GetDecimal(
                        reader.GetOrdinal("quantity_available"))
                });
            }

            return results;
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
        object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;

        command.Parameters.Add(parameter);
    }
}
