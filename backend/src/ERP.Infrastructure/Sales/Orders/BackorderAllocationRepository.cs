using System.Data;
using System.Data.Common;
using ERP.Application.Sales.Orders;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Sales.Orders;

public sealed class BackorderAllocationRepository : IBackorderAllocationRepository
{
    private const decimal QuantityScale = 1_000_000m;
    private readonly ErpDbContext _db;

    private sealed record PendingLine(
        long SalesOrderId,
        long CustomerId,
        long WarehouseId,
        long CreatedBy,
        long SalesOrderLineId,
        long ProductId,
        long OrderUnitId,
        decimal OpenBackorderedQuantity,
        decimal OrderUnitToBaseFactor);

    private sealed record StockCandidate(
        long StockBalanceId,
        long UnitId,
        long LocationId,
        long? BatchId,
        decimal QuantityOnHand,
        decimal QuantityReserved,
        decimal UnitToBaseFactor);

    public BackorderAllocationRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<BackorderAllocationResult> AllocateForWarehouseAsync(
        long warehouseId,
        long allocatedBy,
        long? productId,
        CancellationToken cancellationToken)
    {
        if (warehouseId <= 0 || allocatedBy <= 0 || (productId.HasValue && productId.Value <= 0))
            throw new ArgumentOutOfRangeException(nameof(warehouseId), "Warehouse, user, and optional product IDs must be positive.");

        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;
        if (shouldClose)
            await _db.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            await using var transaction =
                await connection.BeginTransactionAsync(cancellationToken);

            await ValidateAllocatorAsync(connection, transaction, warehouseId, allocatedBy, cancellationToken);

            // Lock eligible sales orders and lines in FIFO order. Concurrent allocation
            // workers serialize on these rows, so a later order cannot take stock first.
            var pendingLines = await GetPendingLinesAsync(
                connection, transaction, warehouseId, productId, cancellationToken);

            var reservationIds = new Dictionary<long, long>();
            var updatedOrders = new HashSet<long>();
            var allocatedLineIds = new HashSet<long>();
            var reservationLinesCreated = 0;

            foreach (var line in pendingLines)
            {
                if (line.OpenBackorderedQuantity <= 0)
                    continue;
                if (line.OrderUnitToBaseFactor <= 0)
                    throw new InvalidOperationException(
                        $"Sales order line {line.SalesOrderLineId} has no valid order-unit conversion.");

                var candidates = await GetEligibleStockAsync(
                    connection,
                    transaction,
                    line.ProductId,
                    warehouseId,
                    cancellationToken);

                var remainingOrderQuantity = line.OpenBackorderedQuantity;
                var lineAllocated = false;

                foreach (var candidate in candidates)
                {
                    if (remainingOrderQuantity <= 0)
                        break;
                    if (candidate.UnitToBaseFactor <= 0)
                        continue;

                    var availableStockQuantity =
                        candidate.QuantityOnHand - candidate.QuantityReserved;
                    if (availableStockQuantity <= 0)
                        continue;

                    var remainingBaseQuantity =
                        remainingOrderQuantity * line.OrderUnitToBaseFactor;
                    var availableBaseQuantity =
                        availableStockQuantity * candidate.UnitToBaseFactor;
                    var desiredBaseQuantity = Math.Min(
                        remainingBaseQuantity,
                        availableBaseQuantity);

                    // Match the existing confirmation algorithm and NUMERIC(19,6) storage.
                    var stockQuantity = decimal.Ceiling(
                        (desiredBaseQuantity / candidate.UnitToBaseFactor) * QuantityScale)
                        / QuantityScale;
                    if (stockQuantity > availableStockQuantity)
                        stockQuantity = availableStockQuantity;
                    if (stockQuantity <= 0)
                        continue;

                    var physicallyCoveredBaseQuantity =
                        stockQuantity * candidate.UnitToBaseFactor;
                    var coveredBaseQuantity = Math.Min(
                        remainingBaseQuantity,
                        physicallyCoveredBaseQuantity);
                    var orderQuantity = decimal.Floor(
                        (coveredBaseQuantity / line.OrderUnitToBaseFactor) * QuantityScale)
                        / QuantityScale;

                    if (orderQuantity <= 0)
                        continue;

                    if (!reservationIds.TryGetValue(line.SalesOrderId, out var reservationId))
                    {
                        reservationId = await GetOrCreateReservationHeaderAsync(
                            connection,
                            transaction,
                            line,
                            allocatedBy,
                            cancellationToken);
                        reservationIds.Add(line.SalesOrderId, reservationId);
                    }

                    await IncreaseStockReservationAsync(
                        connection, transaction, candidate.StockBalanceId,
                        stockQuantity, cancellationToken);

                    await InsertReservationMovementAsync(
                        connection, transaction, line.ProductId, candidate.UnitId,
                        warehouseId, candidate.LocationId, candidate.BatchId,
                        stockQuantity, reservationId, allocatedBy, cancellationToken);

                    await InsertReservationLineAsync(
                        connection, transaction, reservationId, line,
                        candidate, stockQuantity, cancellationToken);

                    await IncreaseSalesOrderLineReservationAsync(
                        connection, transaction, line.SalesOrderLineId,
                        orderQuantity, cancellationToken);

                    var allocatedBaseQuantity = orderQuantity * line.OrderUnitToBaseFactor;
                    remainingOrderQuantity = Math.Max(
                        0m,
                        remainingOrderQuantity - (allocatedBaseQuantity / line.OrderUnitToBaseFactor));

                    lineAllocated = true;
                    reservationLinesCreated++;
                }

                if (lineAllocated)
                {
                    allocatedLineIds.Add(line.SalesOrderLineId);
                    updatedOrders.Add(line.SalesOrderId);
                }
            }

            foreach (var salesOrderId in updatedOrders.OrderBy(x => x))
            {
                await RefreshSalesOrderStatusAsync(
                    connection, transaction, salesOrderId, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);

            return new BackorderAllocationResult(
                updatedOrders.Count,
                allocatedLineIds.Count,
                reservationLinesCreated);
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    private static async Task ValidateAllocatorAsync(
        DbConnection connection,
        DbTransaction transaction,
        long warehouseId,
        long allocatedBy,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT
                EXISTS (SELECT 1 FROM inventory.warehouses WHERE warehouse_id = @warehouse_id AND is_active = TRUE),
                EXISTS (SELECT 1 FROM identity.users WHERE user_id = @allocated_by AND status = 'ACTIVE' AND is_active = TRUE);
            """;
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
        AddParameter(command, "allocated_by", DbType.Int64, allocatedBy);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) || !reader.GetBoolean(0) || !reader.GetBoolean(1))
            throw new InvalidOperationException("The warehouse or allocating user is invalid or inactive.");
    }

    private static async Task<List<PendingLine>> GetPendingLinesAsync(
        DbConnection connection,
        DbTransaction transaction,
        long warehouseId,
        long? productId,
        CancellationToken cancellationToken)
    {
        var lines = new List<PendingLine>();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT
                so.sales_order_id,
                so.customer_id,
                so.warehouse_id,
                so.created_by,
                sol.sales_order_line_id,
                sol.product_id,
                sol.unit_id AS order_unit_id,
                sol.open_backordered_quantity,
                CASE
                    WHEN sol.unit_id = p.base_unit_id THEN 1::numeric
                    ELSE pu.conversion_factor
                END AS order_unit_to_base_factor
            FROM sales.sales_orders so
            JOIN sales.sales_order_lines sol
                ON sol.sales_order_id = so.sales_order_id
            JOIN catalog.products p
                ON p.product_id = sol.product_id
            LEFT JOIN catalog.product_units pu
                ON pu.product_id = sol.product_id
               AND pu.unit_id = sol.unit_id
            WHERE so.warehouse_id = @warehouse_id
              AND (@product_id IS NULL OR sol.product_id = @product_id)
              AND so.status IN ('CONFIRMED', 'PARTIALLY_RESERVED', 'BACKORDERED', 'PARTIALLY_FULFILLED')
              AND sol.open_backordered_quantity > 0
            ORDER BY so.confirmed_at ASC NULLS LAST,
                     so.sales_order_id ASC,
                     sol.sales_order_line_id ASC
            FOR UPDATE OF so, sol;
            """;
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
        AddParameter(command, "product_id", DbType.Int64, productId.HasValue ? productId.Value : DBNull.Value);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var factorOrdinal = reader.GetOrdinal("order_unit_to_base_factor");
            if (reader.IsDBNull(factorOrdinal))
            {
                throw new InvalidOperationException(
                    $"Sales order line {reader.GetInt64(reader.GetOrdinal("sales_order_line_id"))} has no product-unit conversion.");
            }

            lines.Add(new PendingLine(
                reader.GetInt64(reader.GetOrdinal("sales_order_id")),
                reader.GetInt64(reader.GetOrdinal("customer_id")),
                reader.GetInt64(reader.GetOrdinal("warehouse_id")),
                reader.GetInt64(reader.GetOrdinal("created_by")),
                reader.GetInt64(reader.GetOrdinal("sales_order_line_id")),
                reader.GetInt64(reader.GetOrdinal("product_id")),
                reader.GetInt64(reader.GetOrdinal("order_unit_id")),
                reader.GetDecimal(reader.GetOrdinal("open_backordered_quantity")),
                reader.GetDecimal(factorOrdinal)));
        }

        return lines;
    }

    private static async Task<List<StockCandidate>> GetEligibleStockAsync(
        DbConnection connection,
        DbTransaction transaction,
        long productId,
        long warehouseId,
        CancellationToken cancellationToken)
    {
        var candidates = new List<StockCandidate>();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT
                sb.stock_balance_id,
                sb.unit_id,
                sb.location_id,
                sb.batch_id,
                sb.quantity_on_hand,
                sb.quantity_reserved,
                CASE
                    WHEN sb.unit_id = p.base_unit_id THEN 1::numeric
                    ELSE pu.conversion_factor
                END AS unit_to_base_factor
            FROM inventory.stock_balances sb
            JOIN catalog.products p
                ON p.product_id = sb.product_id
            LEFT JOIN catalog.product_units pu
                ON pu.product_id = sb.product_id
               AND pu.unit_id = sb.unit_id
            LEFT JOIN inventory.inventory_batches b
                ON b.batch_id = sb.batch_id
            WHERE sb.product_id = @product_id
              AND sb.warehouse_id = @warehouse_id
              AND sb.quantity_on_hand - sb.quantity_reserved > 0
              AND (
                    (p.expiry_required = FALSE
                     AND (b.expiry_date IS NULL OR b.expiry_date >= CURRENT_DATE))
                    OR
                    (p.expiry_required = TRUE
                     AND sb.batch_id IS NOT NULL
                     AND b.expiry_date IS NOT NULL
                     AND b.expiry_date >= CURRENT_DATE)
              )
            ORDER BY b.expiry_date ASC NULLS LAST,
                     sb.batch_id ASC NULLS LAST,
                     sb.location_id ASC,
                     sb.stock_balance_id ASC
            FOR UPDATE OF sb;
            """;
        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var factorOrdinal = reader.GetOrdinal("unit_to_base_factor");
            if (reader.IsDBNull(factorOrdinal))
                continue;

            candidates.Add(new StockCandidate(
                reader.GetInt64(reader.GetOrdinal("stock_balance_id")),
                reader.GetInt64(reader.GetOrdinal("unit_id")),
                reader.GetInt64(reader.GetOrdinal("location_id")),
                reader.IsDBNull(reader.GetOrdinal("batch_id")) ? null : reader.GetInt64(reader.GetOrdinal("batch_id")),
                reader.GetDecimal(reader.GetOrdinal("quantity_on_hand")),
                reader.GetDecimal(reader.GetOrdinal("quantity_reserved")),
                reader.GetDecimal(factorOrdinal)));
        }

        return candidates;
    }

    private static async Task<long> GetOrCreateReservationHeaderAsync(
        DbConnection connection,
        DbTransaction transaction,
        PendingLine line,
        long allocatedBy,
        CancellationToken cancellationToken)
    {
        await using (var lookup = connection.CreateCommand())
        {
            lookup.Transaction = transaction;
            lookup.CommandText = """
                SELECT reservation_id
                FROM inventory.stock_reservations
                WHERE sales_order_id = @sales_order_id
                  AND status IN ('CONFIRMED', 'PARTIALLY_COLLECTED')
                ORDER BY reservation_id DESC
                LIMIT 1
                FOR UPDATE;
                """;
            AddParameter(lookup, "sales_order_id", DbType.Int64, line.SalesOrderId);
            var existing = await lookup.ExecuteScalarAsync(cancellationToken);
            if (existing is long reservationId)
                return reservationId;
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO inventory.stock_reservations (
                reservation_number,
                customer_id,
                sales_order_id,
                reservation_date,
                status,
                created_by,
                confirmed_by,
                confirmed_at
            )
            VALUES (
                @reservation_number,
                @customer_id,
                @sales_order_id,
                CURRENT_DATE,
                'CONFIRMED',
                @created_by,
                @confirmed_by,
                now()
            )
            RETURNING reservation_id;
            """;
        AddParameter(command, "reservation_number", DbType.String,
            $"BR-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}");
        AddParameter(command, "customer_id", DbType.Int64, line.CustomerId);
        AddParameter(command, "sales_order_id", DbType.Int64, line.SalesOrderId);
        AddParameter(command, "created_by", DbType.Int64, line.CreatedBy);
        AddParameter(command, "confirmed_by", DbType.Int64, allocatedBy);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is long id
            ? id
            : throw new InvalidOperationException("Backorder reservation header could not be created.");
    }

    private static async Task IncreaseStockReservationAsync(
        DbConnection connection,
        DbTransaction transaction,
        long stockBalanceId,
        decimal quantity,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE inventory.stock_balances
            SET quantity_reserved = quantity_reserved + @quantity,
                version = version + 1,
                updated_at = now()
            WHERE stock_balance_id = @stock_balance_id
              AND quantity_on_hand - quantity_reserved >= @quantity;
            """;
        AddParameter(command, "stock_balance_id", DbType.Int64, stockBalanceId);
        AddParameter(command, "quantity", DbType.Decimal, quantity);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("Stock availability changed during backorder allocation.");
    }

    private static async Task InsertReservationMovementAsync(
        DbConnection connection,
        DbTransaction transaction,
        long productId,
        long unitId,
        long warehouseId,
        long locationId,
        long? batchId,
        decimal quantity,
        long reservationId,
        long allocatedBy,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO inventory.stock_movements (
                product_id, unit_id, warehouse_id, location_id, batch_id,
                movement_type, quantity_delta, reference_type, reference_id, performed_by
            )
            VALUES (
                @product_id, @unit_id, @warehouse_id, @location_id, @batch_id,
                'RESERVATION', @quantity, 'RESERVATION', @reference_id, @performed_by
            );
            """;
        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "unit_id", DbType.Int64, unitId);
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
        AddParameter(command, "location_id", DbType.Int64, locationId);
        AddParameter(command, "batch_id", DbType.Int64, batchId.HasValue ? batchId.Value : DBNull.Value);
        AddParameter(command, "quantity", DbType.Decimal, quantity);
        AddParameter(command, "reference_id", DbType.String, reservationId.ToString());
        AddParameter(command, "performed_by", DbType.Int64, allocatedBy);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task InsertReservationLineAsync(
        DbConnection connection,
        DbTransaction transaction,
        long reservationId,
        PendingLine line,
        StockCandidate candidate,
        decimal stockQuantity,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO inventory.stock_reservation_lines (
                reservation_id, product_id, unit_id, warehouse_id, location_id,
                batch_id, quantity, requested_quantity, reserved_quantity,
                sales_order_line_id
            )
            VALUES (
                @reservation_id, @product_id, @unit_id, @warehouse_id, @location_id,
                @batch_id, @quantity, @requested_quantity, @reserved_quantity,
                @sales_order_line_id
            );
            """;
        AddParameter(command, "reservation_id", DbType.Int64, reservationId);
        AddParameter(command, "product_id", DbType.Int64, line.ProductId);
        AddParameter(command, "unit_id", DbType.Int64, candidate.UnitId);
        AddParameter(command, "warehouse_id", DbType.Int64, line.WarehouseId);
        AddParameter(command, "location_id", DbType.Int64, candidate.LocationId);
        AddParameter(command, "batch_id", DbType.Int64, candidate.BatchId.HasValue ? candidate.BatchId.Value : DBNull.Value);
        AddParameter(command, "quantity", DbType.Decimal, stockQuantity);
        AddParameter(command, "requested_quantity", DbType.Decimal, stockQuantity);
        AddParameter(command, "reserved_quantity", DbType.Decimal, stockQuantity);
        AddParameter(command, "sales_order_line_id", DbType.Int64, line.SalesOrderLineId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task IncreaseSalesOrderLineReservationAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderLineId,
        decimal orderQuantity,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE sales.sales_order_lines
            SET reserved_quantity = reserved_quantity + @quantity
            WHERE sales_order_line_id = @sales_order_line_id
              AND reserved_quantity + fulfilled_quantity + @quantity <= requested_quantity;
            """;
        AddParameter(command, "sales_order_line_id", DbType.Int64, salesOrderLineId);
        AddParameter(command, "quantity", DbType.Decimal, orderQuantity);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The sales order line changed during backorder allocation.");
    }

    private static async Task RefreshSalesOrderStatusAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT sales.refresh_order_status(@sales_order_id);";
        AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);
        await command.ExecuteScalarAsync(cancellationToken);
    }

    private static void AddParameter(DbCommand command, string name, DbType type, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
