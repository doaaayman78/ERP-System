using System.Data;
using System.Data.Common;
using ERP.Application.Inventory.Stock;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Inventory.Stock;

public sealed class StockRepository : IStockRepository
{
    private readonly ErpDbContext _db;

    public StockRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<StockBalanceDto>> GetBalancesAsync(
        long? warehouseId,
        long? productId,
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
                    s.stock_balance_id,

                    s.product_id,
                    p.product_code,
                    p.name AS product_name,

                    s.unit_id,
                    u.code AS unit_code,
                    u.name AS unit_name,

                    s.warehouse_id,
                    w.code AS warehouse_code,
                    w.name AS warehouse_name,

                    s.location_id,
                    l.code AS location_code,
                    l.name AS location_name,

                    s.batch_id,
                    b.batch_number,
                    b.expiry_date,

                    s.quantity_on_hand,
                    s.quantity_reserved,

                    CASE
                        WHEN b.expiry_date < CURRENT_DATE
                        THEN 0::numeric
                        ELSE s.quantity_on_hand - s.quantity_reserved
                    END AS quantity_available,

                    (
                        b.expiry_date IS NOT NULL
                        AND b.expiry_date < CURRENT_DATE
                    ) AS is_expired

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

                WHERE
                    (@warehouse_id IS NULL OR s.warehouse_id = @warehouse_id)
                    AND
                    (@product_id IS NULL OR s.product_id = @product_id)

                ORDER BY
                    s.warehouse_id,
                    s.product_id,
                    b.expiry_date NULLS LAST,
                    s.stock_balance_id

                LIMIT @limit
                OFFSET @offset;
                """;

            AddParameter(
                command, "warehouse_id", DbType.Int64,
                warehouseId.HasValue ? (object)warehouseId.Value : DBNull.Value);

            AddParameter(
                command, "product_id", DbType.Int64,
                productId.HasValue ? (object)productId.Value : DBNull.Value);

            AddParameter(command, "limit", DbType.Int32, limit);
            AddParameter(command, "offset", DbType.Int32, offset);

            var results = new List<StockBalanceDto>();

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                results.Add(new StockBalanceDto
                {
                    StockBalanceId = reader.GetInt64(
                        reader.GetOrdinal("stock_balance_id")),

                    ProductId = reader.GetInt64(
                        reader.GetOrdinal("product_id")),

                    ProductCode = reader.GetString(
                        reader.GetOrdinal("product_code")),

                    ProductName = reader.GetString(
                        reader.GetOrdinal("product_name")),

                    UnitId = reader.GetInt64(
                        reader.GetOrdinal("unit_id")),

                    UnitCode = reader.GetString(
                        reader.GetOrdinal("unit_code")),

                    UnitName = reader.GetString(
                        reader.GetOrdinal("unit_name")),

                    WarehouseId = reader.GetInt64(
                        reader.GetOrdinal("warehouse_id")),

                    WarehouseCode = reader.GetString(
                        reader.GetOrdinal("warehouse_code")),

                    WarehouseName = reader.GetString(
                        reader.GetOrdinal("warehouse_name")),

                    LocationId = reader.GetInt64(
                        reader.GetOrdinal("location_id")),

                    LocationCode = reader.GetString(
                        reader.GetOrdinal("location_code")),

                    LocationName = reader.GetString(
                        reader.GetOrdinal("location_name")),

                    BatchId = reader.IsDBNull(reader.GetOrdinal("batch_id"))
                        ? null
                        : reader.GetInt64(reader.GetOrdinal("batch_id")),

                    BatchNumber = reader.IsDBNull(reader.GetOrdinal("batch_number"))
                        ? null
                        : reader.GetString(reader.GetOrdinal("batch_number")),

                    ExpiryDate = reader.IsDBNull(reader.GetOrdinal("expiry_date"))
                        ? null
                        : reader.GetDateTime(reader.GetOrdinal("expiry_date")),

                    QuantityOnHand = reader.GetDecimal(
                        reader.GetOrdinal("quantity_on_hand")),

                    QuantityReserved = reader.GetDecimal(
                        reader.GetOrdinal("quantity_reserved")),

                    QuantityAvailable = reader.GetDecimal(
                        reader.GetOrdinal("quantity_available")),

                    IsExpired = reader.GetBoolean(
                        reader.GetOrdinal("is_expired"))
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
