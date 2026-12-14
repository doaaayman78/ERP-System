using System.Data;
using System.Data.Common;
using ERP.Application.Inventory.Insights;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Inventory.Insights;

public sealed class InventoryInsightsRepository : IInventoryInsightsRepository
{
    private readonly ErpDbContext _db;

    public InventoryInsightsRepository(ErpDbContext db) => _db = db;

    public Task<IReadOnlyList<StockMovementDto>> GetMovementsAsync(long? warehouseId, long? productId, string? movementType, DateTimeOffset? from, DateTimeOffset? to, int limit, int offset, CancellationToken cancellationToken) =>
        WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT m.movement_id, m.product_id, p.product_code, p.name,
                       m.unit_id, u.code, u.name,
                       m.warehouse_id, w.code, w.name,
                       m.location_id, l.code, l.name,
                       m.batch_id, b.batch_number, b.expiry_date,
                       m.movement_type, m.quantity_delta, m.reference_type, m.reference_id,
                       m.occurred_at, m.performed_by, m.metadata::text
                FROM inventory.stock_movements m
                JOIN catalog.products p ON p.product_id = m.product_id
                JOIN catalog.units u ON u.unit_id = m.unit_id
                JOIN inventory.warehouses w ON w.warehouse_id = m.warehouse_id
                JOIN inventory.storage_locations l ON l.location_id = m.location_id
                LEFT JOIN inventory.inventory_batches b ON b.batch_id = m.batch_id
                WHERE (@warehouse_id IS NULL OR m.warehouse_id = @warehouse_id)
                  AND (@product_id IS NULL OR m.product_id = @product_id)
                  AND (@movement_type IS NULL OR m.movement_type = @movement_type)
                  AND (@from_date IS NULL OR m.occurred_at >= @from_date)
                  AND (@to_date IS NULL OR m.occurred_at < @to_date)
                ORDER BY m.occurred_at DESC, m.movement_id DESC
                LIMIT @limit OFFSET @offset;
                """;
            AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
            AddParameter(command, "product_id", DbType.Int64, productId);
            AddParameter(command, "movement_type", DbType.String, movementType);
            AddParameter(command, "from_date", DbType.DateTimeOffset, from);
            AddParameter(command, "to_date", DbType.DateTimeOffset, to);
            AddParameter(command, "limit", DbType.Int32, limit);
            AddParameter(command, "offset", DbType.Int32, offset);
            var rows = new List<StockMovementDto>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new StockMovementDto
                {
                    MovementId = reader.GetInt64(0), ProductId = reader.GetInt64(1),
                    ProductCode = reader.GetString(2), ProductName = reader.GetString(3),
                    UnitId = reader.GetInt64(4), UnitCode = reader.GetString(5), UnitName = reader.GetString(6),
                    WarehouseId = reader.GetInt64(7), WarehouseCode = reader.GetString(8), WarehouseName = reader.GetString(9),
                    LocationId = reader.GetInt64(10), LocationCode = reader.GetString(11), LocationName = reader.GetString(12),
                    BatchId = reader.IsDBNull(13) ? null : reader.GetInt64(13),
                    BatchNumber = reader.IsDBNull(14) ? null : reader.GetString(14),
                    ExpiryDate = reader.IsDBNull(15) ? null : reader.GetDateTime(15),
                    MovementType = reader.GetString(16), QuantityDelta = reader.GetDecimal(17),
                    ReferenceType = reader.IsDBNull(18) ? null : reader.GetString(18),
                    ReferenceId = reader.IsDBNull(19) ? null : reader.GetString(19),
                    OccurredAt = reader.GetDateTime(20), PerformedBy = reader.IsDBNull(21) ? null : reader.GetInt64(21),
                    Metadata = reader.GetString(22)
                });
            }
            return (IReadOnlyList<StockMovementDto>)rows;
        }, cancellationToken);

    public Task<IReadOnlyList<InventoryMwaDto>> GetMwaAsync(long? warehouseId, long? productId, int limit, int offset, CancellationToken cancellationToken) =>
        WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT v.product_id, p.product_code, p.name,
                       v.warehouse_id, w.code, w.name,
                       v.base_unit_id, u.code, u.name,
                       v.quantity_on_hand, v.average_unit_cost, v.inventory_value, v.updated_at
                FROM inventory.v_mwa_inventory_valuation v
                JOIN catalog.products p ON p.product_id = v.product_id
                JOIN inventory.warehouses w ON w.warehouse_id = v.warehouse_id
                JOIN catalog.units u ON u.unit_id = v.base_unit_id
                WHERE (@warehouse_id IS NULL OR v.warehouse_id = @warehouse_id)
                  AND (@product_id IS NULL OR v.product_id = @product_id)
                ORDER BY w.name, p.name, v.product_id
                LIMIT @limit OFFSET @offset;
                """;
            AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
            AddParameter(command, "product_id", DbType.Int64, productId);
            AddParameter(command, "limit", DbType.Int32, limit);
            AddParameter(command, "offset", DbType.Int32, offset);
            var rows = new List<InventoryMwaDto>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new InventoryMwaDto
                {
                    ProductId = reader.GetInt64(0), ProductCode = reader.GetString(1), ProductName = reader.GetString(2),
                    WarehouseId = reader.GetInt64(3), WarehouseCode = reader.GetString(4), WarehouseName = reader.GetString(5),
                    BaseUnitId = reader.GetInt64(6), BaseUnitCode = reader.GetString(7), BaseUnitName = reader.GetString(8),
                    QuantityOnHand = reader.GetDecimal(9), AverageUnitCost = reader.GetDecimal(10),
                    InventoryValue = reader.GetDecimal(11), UpdatedAt = reader.GetDateTime(12)
                });
            }
            return (IReadOnlyList<InventoryMwaDto>)rows;
        }, cancellationToken);

    public Task<IReadOnlyList<InventoryMwaLedgerEntryDto>> GetMwaLedgerAsync(long? warehouseId, long? productId, int limit, int offset, CancellationToken cancellationToken) =>
        WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT x.mwa_cost_entry_id, x.product_id, p.product_code, p.name,
                       x.warehouse_id, w.name, x.base_unit_id, u.name,
                       x.movement_id, x.reference_type, x.reference_id, x.entry_type,
                       x.quantity_before, x.quantity_delta, x.quantity_after, x.unit_cost,
                       x.value_before, x.value_delta, x.value_after, x.average_unit_cost_after,
                       x.created_by, x.created_at
                FROM inventory.mwa_cost_ledger x
                JOIN catalog.products p ON p.product_id = x.product_id
                JOIN inventory.warehouses w ON w.warehouse_id = x.warehouse_id
                JOIN catalog.units u ON u.unit_id = x.base_unit_id
                WHERE (@warehouse_id IS NULL OR x.warehouse_id = @warehouse_id)
                  AND (@product_id IS NULL OR x.product_id = @product_id)
                ORDER BY x.created_at DESC, x.mwa_cost_entry_id DESC
                LIMIT @limit OFFSET @offset;
                """;
            AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
            AddParameter(command, "product_id", DbType.Int64, productId);
            AddParameter(command, "limit", DbType.Int32, limit);
            AddParameter(command, "offset", DbType.Int32, offset);
            var rows = new List<InventoryMwaLedgerEntryDto>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new InventoryMwaLedgerEntryDto
                {
                    MwaCostEntryId = reader.GetInt64(0), ProductId = reader.GetInt64(1),
                    ProductCode = reader.GetString(2), ProductName = reader.GetString(3),
                    WarehouseId = reader.GetInt64(4), WarehouseName = reader.GetString(5),
                    BaseUnitId = reader.GetInt64(6), BaseUnitName = reader.GetString(7),
                    MovementId = reader.IsDBNull(8) ? null : reader.GetInt64(8),
                    ReferenceType = reader.GetString(9), ReferenceId = reader.GetString(10), EntryType = reader.GetString(11),
                    QuantityBefore = reader.GetDecimal(12), QuantityDelta = reader.GetDecimal(13), QuantityAfter = reader.GetDecimal(14),
                    UnitCost = reader.GetDecimal(15), ValueBefore = reader.GetDecimal(16), ValueDelta = reader.GetDecimal(17),
                    ValueAfter = reader.GetDecimal(18), AverageUnitCostAfter = reader.GetDecimal(19),
                    CreatedBy = reader.IsDBNull(20) ? null : reader.GetInt64(20), CreatedAt = reader.GetDateTime(21)
                });
            }
            return (IReadOnlyList<InventoryMwaLedgerEntryDto>)rows;
        }, cancellationToken);

    public Task<IReadOnlyList<WarehouseInventoryValueDto>> GetTotalInventoryValueAsync(CancellationToken cancellationToken) =>
        WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT v.warehouse_id, w.code, w.name, v.total_inventory_value, v.last_valuation_update
                FROM inventory.v_total_inventory_value_by_warehouse v
                JOIN inventory.warehouses w ON w.warehouse_id = v.warehouse_id
                ORDER BY w.name, w.warehouse_id;
                """;
            var rows = new List<WarehouseInventoryValueDto>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new WarehouseInventoryValueDto
                {
                    WarehouseId = reader.GetInt64(0), WarehouseCode = reader.GetString(1), WarehouseName = reader.GetString(2),
                    TotalInventoryValue = reader.GetDecimal(3), LastValuationUpdate = reader.IsDBNull(4) ? null : reader.GetDateTime(4)
                });
            }
            return (IReadOnlyList<WarehouseInventoryValueDto>)rows;
        }, cancellationToken);

    public Task<IReadOnlyList<InventoryExpiryAlertDto>> GetExpiryAlertsAsync(long? warehouseId, long? productId, int withinDays, int limit, int offset, CancellationToken cancellationToken) =>
        WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT v.product_id, p.product_code, p.name,
                       v.unit_id, u.code, u.name,
                       v.warehouse_id, w.code, w.name,
                       v.location_id, l.code, l.name,
                       v.batch_id, v.batch_number, v.expiry_date,
                       (v.expiry_date - CURRENT_DATE)::integer AS days_until_expiry,
                       v.quantity_available
                FROM inventory.v_expiring_within_21_days v
                JOIN catalog.products p ON p.product_id = v.product_id
                JOIN catalog.units u ON u.unit_id = v.unit_id
                JOIN inventory.warehouses w ON w.warehouse_id = v.warehouse_id
                JOIN inventory.storage_locations l ON l.location_id = v.location_id
                WHERE (@warehouse_id IS NULL OR v.warehouse_id = @warehouse_id)
                  AND (@product_id IS NULL OR v.product_id = @product_id)
                  AND v.expiry_date <= CURRENT_DATE + @within_days
                ORDER BY v.expiry_date, p.name, w.name
                LIMIT @limit OFFSET @offset;
                """;
            AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
            AddParameter(command, "product_id", DbType.Int64, productId);
            AddParameter(command, "within_days", DbType.Int32, withinDays);
            AddParameter(command, "limit", DbType.Int32, limit);
            AddParameter(command, "offset", DbType.Int32, offset);
            var rows = new List<InventoryExpiryAlertDto>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new InventoryExpiryAlertDto
                {
                    ProductId = reader.GetInt64(0), ProductCode = reader.GetString(1), ProductName = reader.GetString(2),
                    UnitId = reader.GetInt64(3), UnitCode = reader.GetString(4), UnitName = reader.GetString(5),
                    WarehouseId = reader.GetInt64(6), WarehouseCode = reader.GetString(7), WarehouseName = reader.GetString(8),
                    LocationId = reader.GetInt64(9), LocationCode = reader.GetString(10), LocationName = reader.GetString(11),
                    BatchId = reader.GetInt64(12), BatchNumber = reader.GetString(13), ExpiryDate = reader.GetDateTime(14),
                    DaysUntilExpiry = reader.GetInt32(15), QuantityAvailable = reader.GetDecimal(16)
                });
            }
            return (IReadOnlyList<InventoryExpiryAlertDto>)rows;
        }, cancellationToken);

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
