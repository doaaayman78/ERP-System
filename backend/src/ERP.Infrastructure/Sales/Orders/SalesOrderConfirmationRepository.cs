using System.Data;
using System.Data.Common;
using ERP.Application.Sales.Orders;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Sales.Orders;

public sealed class SalesOrderConfirmationRepository
    : ISalesOrderConfirmationRepository
{
    private const decimal QuantityScale = 1_000_000m;

    private readonly ErpDbContext _db;

    public SalesOrderConfirmationRepository(ErpDbContext db)
    {
        _db = db;
    }

    private sealed record OrderLine(
        long LineId,
        long ProductId,
        long UnitId,
        decimal RequestedQuantity,
        decimal ReservedQuantity,
        decimal FulfilledQuantity);

    private sealed record StockCandidate(
        long StockBalanceId,
        long UnitId,
        long LocationId,
        long? BatchId,
        decimal QuantityOnHand,
        decimal QuantityReserved,
        decimal UnitToBaseFactor);

    public async Task<bool> ConfirmAsync(
        long salesOrderId,
        long confirmedBy,
        string reservationNumber,
        CancellationToken cancellationToken)
    {
        if (salesOrderId <= 0 ||
            confirmedBy <= 0 ||
            string.IsNullOrWhiteSpace(reservationNumber))
        {
            return false;
        }

        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;

        if (shouldClose)
            await _db.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            await using var transaction =
                await connection.BeginTransactionAsync(cancellationToken);

            // Lock the order header and revalidate the customer,
            // warehouse, and confirming user.
            long customerId;
            long warehouseId;
            long createdBy;
            string status;
            bool customerActive;
            bool warehouseActive;
            bool userActive;

            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;

                command.CommandText = """
                    SELECT
                        so.customer_id,
                        so.warehouse_id,
                        so.created_by,
                        so.status,

                        EXISTS (
                            SELECT 1
                            FROM party.business_entities e
                            JOIN party.entity_roles er
                                ON er.entity_id = e.entity_id
                            JOIN party.customer_profiles cp
                                ON cp.entity_id = e.entity_id
                            WHERE e.entity_id = so.customer_id
                              AND er.role_code = 'CUSTOMER'
                              AND e.status = 'ACTIVE'
                              AND cp.status = 'ACTIVE'
                        ) AS customer_active,

                        EXISTS (
                            SELECT 1
                            FROM inventory.warehouses w
                            WHERE w.warehouse_id = so.warehouse_id
                              AND w.is_active = TRUE
                        ) AS warehouse_active,

                        EXISTS (
                            SELECT 1
                            FROM identity.users u
                            WHERE u.user_id = @confirmed_by
                              AND u.status = 'ACTIVE'
                              AND u.is_active = TRUE
                        ) AS user_active

                    FROM sales.sales_orders so
                    WHERE so.sales_order_id = @sales_order_id
                    FOR UPDATE OF so;
                    """;

                AddParameter(command, "sales_order_id",
                    DbType.Int64, salesOrderId);
                AddParameter(command, "confirmed_by",
                    DbType.Int64, confirmedBy);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                    return false;

                customerId = reader.GetInt64(0);
                warehouseId = reader.GetInt64(1);
                createdBy = reader.GetInt64(2);
                status = reader.GetString(3);
                customerActive = reader.GetBoolean(4);
                warehouseActive = reader.GetBoolean(5);
                userActive = reader.GetBoolean(6);
            }

            if (status != "DRAFT" ||
                !customerActive ||
                !warehouseActive ||
                !userActive)
            {
                return false;
            }

            // A DRAFT order must not already have reservations.
            if (await HasReservationAsync(
                    connection, transaction, salesOrderId, cancellationToken))
            {
                return false;
            }

            // Lock order lines in a stable order to reduce deadlock risk.
            var orderLines = await GetOrderLinesAsync(
                connection, transaction, salesOrderId, cancellationToken);

            if (orderLines.Count == 0 ||
                orderLines.Any(x =>
                    x.ReservedQuantity != 0 ||
                    x.FulfilledQuantity != 0))
            {
                return false;
            }

            // Confirm within this transaction. Any later failure rolls this back.
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;

                command.CommandText = """
                    UPDATE sales.sales_orders
                    SET status = 'CONFIRMED',
                        confirmed_by = @confirmed_by,
                        confirmed_at = now(),
                        updated_at = now(),
                        version = version + 1
                    WHERE sales_order_id = @sales_order_id
                      AND status = 'DRAFT';
                    """;

                AddParameter(command, "sales_order_id",
                    DbType.Int64, salesOrderId);
                AddParameter(command, "confirmed_by",
                    DbType.Int64, confirmedBy);

                if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                    return false;
            }

            long? reservationId = null;

            foreach (var line in orderLines)
            {
                var orderUnitFactor = await GetUnitFactorAsync(
                    connection,
                    transaction,
                    line.ProductId,
                    line.UnitId,
                    cancellationToken);

                if (orderUnitFactor is null || orderUnitFactor <= 0)
                    return false;

                var remainingBaseQuantity =
                    line.RequestedQuantity * orderUnitFactor.Value;

                decimal totalReservedInOrderUnit = 0;

                var candidates = await GetEligibleStockAsync(
                    connection,
                    transaction,
                    line.ProductId,
                    warehouseId,
                    cancellationToken);

                // Candidates are already locked and sorted by FEFO:
                // earliest expiry first, then batch/location/balance IDs.
                foreach (var candidate in candidates)
                {
                    if (remainingBaseQuantity <= 0)
                        break;

                    var availableStockQuantity =
                        candidate.QuantityOnHand - candidate.QuantityReserved;

                    if (availableStockQuantity <= 0)
                        continue;

                    var availableBaseQuantity =
                        availableStockQuantity * candidate.UnitToBaseFactor;

                    var desiredBaseQuantity = Math.Min(
                        remainingBaseQuantity,
                        availableBaseQuantity);

                    // Round the physical stock reservation upward to six
                    // decimals. This avoids reserving less stock than requested.
                    var stockQuantity = decimal.Ceiling(
                        (desiredBaseQuantity /
                         candidate.UnitToBaseFactor) * QuantityScale)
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

                    // Store the order-line reservation in the order's unit.
                    // Round down so reserved order quantity never exceeds demand.
                    var orderQuantity = decimal.Floor(
                        (coveredBaseQuantity /
                         orderUnitFactor.Value) * QuantityScale)
                        / QuantityScale;

                    if (orderQuantity <= 0)
                        continue;

                    var orderBaseQuantity =
                        orderQuantity * orderUnitFactor.Value;

                    // Create one reservation header for the order, only
                    // when the first positive allocation is found.
                    if (reservationId is null)
                    {
                        reservationId = await CreateReservationAsync(
                            connection,
                            transaction,
                            reservationNumber,
                            customerId,
                            salesOrderId,
                            createdBy,
                            confirmedBy,
                            cancellationToken);
                    }

                    await IncreaseStockReservationAsync(
                        connection,
                        transaction,
                        candidate.StockBalanceId,
                        stockQuantity,
                        cancellationToken);

                    await InsertReservationMovementAsync(
                        connection,
                        transaction,
                        line.ProductId,
                        candidate.UnitId,
                        warehouseId,
                        candidate.LocationId,
                        candidate.BatchId,
                        stockQuantity,
                        reservationId.Value,
                        confirmedBy,
                        cancellationToken);

                    await InsertReservationLineAsync(
                        connection,
                        transaction,
                        reservationId.Value,
                        line,
                        candidate,
                        warehouseId,
                        stockQuantity,
                        cancellationToken);

                    remainingBaseQuantity -= orderBaseQuantity;
                    totalReservedInOrderUnit += orderQuantity;
                }

                if (totalReservedInOrderUnit > 0)
                {
                    await UpdateOrderLineReservationAsync(
                        connection,
                        transaction,
                        line.LineId,
                        totalReservedInOrderUnit,
                        cancellationToken);
                }
            }

            // Derive RESERVED, PARTIALLY_RESERVED, or BACKORDERED
            // from the actual reserved and fulfilled quantities.
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText =
                    "SELECT sales.refresh_order_status(@sales_order_id);";

                AddParameter(command, "sales_order_id",
                    DbType.Int64, salesOrderId);

                await command.ExecuteScalarAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    private static async Task<bool> HasReservationAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            SELECT EXISTS (
                SELECT 1
                FROM inventory.stock_reservations
                WHERE sales_order_id = @sales_order_id
            );
            """;

        AddParameter(command, "sales_order_id",
            DbType.Int64, salesOrderId);

        return (bool)(await command.ExecuteScalarAsync(cancellationToken)
            ?? false);
    }

    private static async Task<List<OrderLine>> GetOrderLinesAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderId,
        CancellationToken cancellationToken)
    {
        var lines = new List<OrderLine>();

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            SELECT
                sales_order_line_id,
                product_id,
                unit_id,
                requested_quantity,
                reserved_quantity,
                fulfilled_quantity
            FROM sales.sales_order_lines
            WHERE sales_order_id = @sales_order_id
            ORDER BY product_id, sales_order_line_id
            FOR UPDATE;
            """;

        AddParameter(command, "sales_order_id",
            DbType.Int64, salesOrderId);

        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            lines.Add(new OrderLine(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetInt64(2),
                reader.GetDecimal(3),
                reader.GetDecimal(4),
                reader.GetDecimal(5)));
        }

        return lines;
    }

    private static async Task<decimal?> GetUnitFactorAsync(
        DbConnection connection,
        DbTransaction transaction,
        long productId,
        long unitId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            SELECT
                CASE
                    WHEN p.base_unit_id = @unit_id THEN 1::numeric
                    ELSE pu.conversion_factor
                END AS unit_factor
            FROM catalog.products p
            LEFT JOIN catalog.product_units pu
                ON pu.product_id = p.product_id
               AND pu.unit_id = @unit_id
            WHERE p.product_id = @product_id
              AND p.is_active = TRUE
              AND p.base_unit_id IS NOT NULL
              AND (
                  p.base_unit_id = @unit_id
                  OR pu.conversion_factor > 0
              );
            """;

        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "unit_id", DbType.Int64, unitId);

        var result = await command.ExecuteScalarAsync(cancellationToken);

        return result is decimal factor ? factor : null;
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

            JOIN inventory.warehouses w
                ON w.warehouse_id = sb.warehouse_id
               AND w.is_active = TRUE

            JOIN inventory.storage_locations loc
                ON loc.location_id = sb.location_id
               AND loc.warehouse_id = sb.warehouse_id
               AND loc.is_active = TRUE

            LEFT JOIN inventory.inventory_batches b
                ON b.batch_id = sb.batch_id

            LEFT JOIN catalog.product_units pu
                ON pu.product_id = sb.product_id
               AND pu.unit_id = sb.unit_id

            WHERE sb.product_id = @product_id
              AND sb.warehouse_id = @warehouse_id
              AND sb.quantity_on_hand - sb.quantity_reserved > 0

              AND (
                  sb.unit_id = p.base_unit_id
                  OR pu.conversion_factor > 0
              )

              AND (
                  (
                      p.expiry_required = TRUE
                      AND sb.batch_id IS NOT NULL
                      AND b.expiry_date IS NOT NULL
                      AND b.expiry_date >= CURRENT_DATE
                  )
                  OR
                  (
                      p.expiry_required = FALSE
                      AND (
                          b.expiry_date IS NULL
                          OR b.expiry_date >= CURRENT_DATE
                      )
                  )
              )

            ORDER BY
                b.expiry_date ASC NULLS LAST,
                sb.batch_id ASC NULLS LAST,
                sb.location_id,
                sb.stock_balance_id

            FOR UPDATE OF sb;
            """;

        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);

        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            candidates.Add(new StockCandidate(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.GetDecimal(4),
                reader.GetDecimal(5),
                reader.GetDecimal(6)));
        }

        return candidates;
    }

    private static async Task<long> CreateReservationAsync(
        DbConnection connection,
        DbTransaction transaction,
        string reservationNumber,
        long customerId,
        long salesOrderId,
        long createdBy,
        long confirmedBy,
        CancellationToken cancellationToken)
    {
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

        AddParameter(command, "reservation_number",
            DbType.String, reservationNumber);
        AddParameter(command, "customer_id",
            DbType.Int64, customerId);
        AddParameter(command, "sales_order_id",
            DbType.Int64, salesOrderId);
        AddParameter(command, "created_by",
            DbType.Int64, createdBy);
        AddParameter(command, "confirmed_by",
            DbType.Int64, confirmedBy);

        var result = await command.ExecuteScalarAsync(cancellationToken);

        return result is long id
            ? id
            : throw new InvalidOperationException(
                "The stock reservation header was not created.");
    }

    private static async Task IncreaseStockReservationAsync(
        DbConnection connection,
        DbTransaction transaction,
        long stockBalanceId,
        decimal stockQuantity,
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

        AddParameter(command, "stock_balance_id",
            DbType.Int64, stockBalanceId);
        AddParameter(command, "quantity",
            DbType.Decimal, stockQuantity);

        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException(
                "Stock availability changed during reservation.");
        }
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
        long performedBy,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            INSERT INTO inventory.stock_movements (
                product_id,
                unit_id,
                warehouse_id,
                location_id,
                batch_id,
                movement_type,
                quantity_delta,
                reference_type,
                reference_id,
                performed_by
            )
            VALUES (
                @product_id,
                @unit_id,
                @warehouse_id,
                @location_id,
                @batch_id,
                'RESERVATION',
                @quantity,
                'RESERVATION',
                @reference_id,
                @performed_by
            );
            """;

        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "unit_id", DbType.Int64, unitId);
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
        AddParameter(command, "location_id", DbType.Int64, locationId);
        AddParameter(command, "batch_id", DbType.Int64,
            batchId.HasValue ? batchId.Value : DBNull.Value);
        AddParameter(command, "quantity", DbType.Decimal, quantity);
        AddParameter(command, "reference_id", DbType.String,
            reservationId.ToString());
        AddParameter(command, "performed_by", DbType.Int64, performedBy);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task InsertReservationLineAsync(
        DbConnection connection,
        DbTransaction transaction,
        long reservationId,
        OrderLine orderLine,
        StockCandidate candidate,
        long warehouseId,
        decimal stockQuantity,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            INSERT INTO inventory.stock_reservation_lines (
                reservation_id,
                product_id,
                unit_id,
                warehouse_id,
                location_id,
                batch_id,
                quantity,
                requested_quantity,
                reserved_quantity,
                sales_order_line_id
            )
            VALUES (
                @reservation_id,
                @product_id,
                @unit_id,
                @warehouse_id,
                @location_id,
                @batch_id,
                @quantity,
                @requested_quantity,
                @reserved_quantity,
                @sales_order_line_id
            );
            """;

        AddParameter(command, "reservation_id",
            DbType.Int64, reservationId);
        AddParameter(command, "product_id",
            DbType.Int64, orderLine.ProductId);
        AddParameter(command, "unit_id",
            DbType.Int64, candidate.UnitId);
        AddParameter(command, "warehouse_id",
            DbType.Int64, warehouseId);
        AddParameter(command, "location_id",
            DbType.Int64, candidate.LocationId);
        AddParameter(command, "batch_id",
            DbType.Int64, candidate.BatchId.HasValue
                ? candidate.BatchId.Value
                : DBNull.Value);
        AddParameter(command, "quantity",
            DbType.Decimal, stockQuantity);
        AddParameter(command, "requested_quantity",
            DbType.Decimal, stockQuantity);
        AddParameter(command, "reserved_quantity",
            DbType.Decimal, stockQuantity);
        AddParameter(command, "sales_order_line_id",
            DbType.Int64, orderLine.LineId);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task UpdateOrderLineReservationAsync(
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
              AND reserved_quantity + fulfilled_quantity + @quantity
                    <= requested_quantity;
            """;

        AddParameter(command, "sales_order_line_id",
            DbType.Int64, salesOrderLineId);
        AddParameter(command, "quantity",
            DbType.Decimal, orderQuantity);

        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException(
                "The sales order line could not be updated with its reservation.");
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
