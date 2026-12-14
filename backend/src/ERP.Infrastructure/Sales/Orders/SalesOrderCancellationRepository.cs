using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERP.Application.Sales.Orders;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Sales.Orders;

public sealed class SalesOrderCancellationRepository
    : ISalesOrderCancellationRepository
{
    // The schema currently stores quantities at six decimal places.
    // This tolerance only absorbs existing unit-conversion rounding noise.
    private const decimal QuantityTolerance = 0.00001m;

    private readonly ErpDbContext _db;

    private sealed record ReservationHeader(long ReservationId, string Status);

    private sealed record SalesOrderLine(
        long SalesOrderLineId,
        decimal ReservedQuantity);

    private sealed record ReservationAllocation(
        long ReservationId,
        long ReservationLineId,
        long SalesOrderLineId,
        long StockBalanceId,
        long ProductId,
        long UnitId,
        long WarehouseId,
        long LocationId,
        long? BatchId,
        decimal ReservedQuantity,
        decimal StockUnitToBaseFactor,
        decimal OrderUnitToBaseFactor);

    public SalesOrderCancellationRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<bool> CancelAsync(
        long salesOrderId,
        CancelSalesOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (salesOrderId <= 0 || request is null || request.CancelledBy <= 0)
            return false;

        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;

        if (shouldClose)
            await _db.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            await using var transaction =
                await connection.BeginTransactionAsync(cancellationToken);

            string orderStatus;
            bool cancelledByIsActive;

            // Serialize cancellation with confirmation and fulfillment by locking
            // the order header first. The same lock order is used by those flows.
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT
                        so.status,
                        EXISTS (
                            SELECT 1
                            FROM identity.users u
                            WHERE u.user_id = @cancelled_by
                              AND u.status = 'ACTIVE'
                              AND u.is_active = TRUE
                        ) AS cancelled_by_is_active
                    FROM sales.sales_orders so
                    WHERE so.sales_order_id = @sales_order_id
                    FOR UPDATE OF so;
                    """;

                AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);
                AddParameter(command, "cancelled_by", DbType.Int64, request.CancelledBy);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                    return false;

                orderStatus = reader.GetString(reader.GetOrdinal("status"));
                cancelledByIsActive = reader.GetBoolean(
                    reader.GetOrdinal("cancelled_by_is_active"));
            }

            if (!cancelledByIsActive || !IsCancelableOrderStatus(orderStatus))
                return false;

            var reservationHeaders = await LockReservationHeadersAsync(
                connection, transaction, salesOrderId, cancellationToken);

            // Lock order lines before reservation lines and stock balances.
            var orderLines = await LockSalesOrderLinesAsync(
                connection, transaction, salesOrderId, cancellationToken);

            var activeReservationHeaders = reservationHeaders
                .Where(x => IsActiveReservationStatus(x.Status))
                .ToList();

            // An inactive reservation must never still hold physical stock.
            foreach (var header in reservationHeaders.Where(
                         x => !IsActiveReservationStatus(x.Status)))
            {
                var hasOpenQuantity = await HasOpenReservationQuantityAsync(
                    connection,
                    transaction,
                    header.ReservationId,
                    cancellationToken);

                if (hasOpenQuantity)
                {
                    throw new InvalidOperationException(
                        $"Reservation {header.ReservationId} is {header.Status} " +
                        "but still has reserved quantity. Cancellation was rolled back.");
                }
            }

            var allocations = new List<ReservationAllocation>();

            foreach (var header in activeReservationHeaders)
            {
                await ValidateReservationAllocationsAsync(
                    connection,
                    transaction,
                    salesOrderId,
                    header.ReservationId,
                    cancellationToken);

                var headerAllocations = await LockReservationAllocationsAsync(
                    connection,
                    transaction,
                    salesOrderId,
                    header.ReservationId,
                    cancellationToken);

                allocations.AddRange(headerAllocations);
            }

            // Before changing anything, make sure every reserved sales-order
            // quantity is represented by its physical reservation allocations.
            var releasedInOrderUnits = new Dictionary<long, decimal>();

            foreach (var allocation in allocations)
            {
                if (allocation.ReservedQuantity <= 0 ||
                    allocation.StockUnitToBaseFactor <= 0 ||
                    allocation.OrderUnitToBaseFactor <= 0)
                {
                    throw new InvalidOperationException(
                        $"Reservation line {allocation.ReservationLineId} has invalid quantity or unit conversion.");
                }

                var orderQuantity =
                    allocation.ReservedQuantity * allocation.StockUnitToBaseFactor /
                    allocation.OrderUnitToBaseFactor;

                releasedInOrderUnits[allocation.SalesOrderLineId] =
                    releasedInOrderUnits.GetValueOrDefault(allocation.SalesOrderLineId) +
                    orderQuantity;
            }

            foreach (var line in orderLines)
            {
                var representedReservation =
                    releasedInOrderUnits.GetValueOrDefault(line.SalesOrderLineId);

                if (Math.Abs(line.ReservedQuantity - representedReservation) >
                    QuantityTolerance)
                {
                    throw new InvalidOperationException(
                        $"Reserved quantity for sales order line {line.SalesOrderLineId} " +
                        "does not match its reservation allocations. No quantities were released.");
                }
            }

            // Release each physical reservation exactly once. On-hand quantity
            // and MWA are deliberately unchanged: cancellation is not a sale.
            foreach (var allocation in allocations)
            {
                await DecreaseStockReservationAsync(
                    connection,
                    transaction,
                    allocation.StockBalanceId,
                    allocation.ReservedQuantity,
                    cancellationToken);

                await ReleaseReservationLineAsync(
                    connection,
                    transaction,
                    allocation.ReservationLineId,
                    allocation.ReservedQuantity,
                    cancellationToken);

                await InsertReleaseMovementAsync(
                    connection,
                    transaction,
                    allocation,
                    request.CancelledBy,
                    cancellationToken);
            }

            // The allocations above were checked against every order line.
            // Clear remaining reservations without changing already fulfilled qty.
            await ClearSalesOrderLineReservationsAsync(
                connection,
                transaction,
                salesOrderId,
                cancellationToken);

            foreach (var header in activeReservationHeaders)
            {
                await CancelReservationHeaderAsync(
                    connection,
                    transaction,
                    header.ReservationId,
                    cancellationToken);
            }

            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE sales.sales_orders
                    SET status = 'CANCELLED',
                        updated_at = now()
                    WHERE sales_order_id = @sales_order_id
                      AND status = @current_status;
                    """;

                AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);
                AddParameter(command, "current_status", DbType.String, orderStatus);

                if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                {
                    throw new InvalidOperationException(
                        "The sales order status changed during cancellation. No changes were committed.");
                }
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

    private static bool IsCancelableOrderStatus(string status) =>
        status is "DRAFT" or "CONFIRMED" or "RESERVED" or
            "PARTIALLY_RESERVED" or "BACKORDERED" or "PARTIALLY_FULFILLED";

    private static bool IsActiveReservationStatus(string status) =>
        status is "DRAFT" or "CONFIRMED" or "PARTIALLY_COLLECTED";

    private static async Task<List<ReservationHeader>> LockReservationHeadersAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderId,
        CancellationToken cancellationToken)
    {
        var headers = new List<ReservationHeader>();

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT reservation_id, status
            FROM inventory.stock_reservations
            WHERE sales_order_id = @sales_order_id
            ORDER BY reservation_id
            FOR UPDATE;
            """;

        AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            headers.Add(new ReservationHeader(
                reader.GetInt64(reader.GetOrdinal("reservation_id")),
                reader.GetString(reader.GetOrdinal("status"))));
        }

        return headers;
    }

    private static async Task<List<SalesOrderLine>> LockSalesOrderLinesAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderId,
        CancellationToken cancellationToken)
    {
        var lines = new List<SalesOrderLine>();

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT sales_order_line_id, reserved_quantity
            FROM sales.sales_order_lines
            WHERE sales_order_id = @sales_order_id
            ORDER BY sales_order_line_id
            FOR UPDATE;
            """;

        AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            lines.Add(new SalesOrderLine(
                reader.GetInt64(reader.GetOrdinal("sales_order_line_id")),
                reader.GetDecimal(reader.GetOrdinal("reserved_quantity"))));
        }

        return lines;
    }

    private static async Task<bool> HasOpenReservationQuantityAsync(
        DbConnection connection,
        DbTransaction transaction,
        long reservationId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT EXISTS (
                SELECT 1
                FROM inventory.stock_reservation_lines
                WHERE reservation_id = @reservation_id
                  AND reserved_quantity > 0
            );
            """;

        AddParameter(command, "reservation_id", DbType.Int64, reservationId);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is bool value && value;
    }

    private static async Task ValidateReservationAllocationsAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderId,
        long reservationId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT EXISTS (
                SELECT 1
                FROM inventory.stock_reservation_lines srl
                WHERE srl.reservation_id = @reservation_id
                  AND srl.reserved_quantity > 0
                  AND (
                      srl.sales_order_line_id IS NULL
                      OR NOT EXISTS (
                          SELECT 1
                          FROM sales.sales_order_lines sol
                          WHERE sol.sales_order_line_id = srl.sales_order_line_id
                            AND sol.sales_order_id = @sales_order_id
                      )
                      OR NOT EXISTS (
                          SELECT 1
                          FROM inventory.stock_balances sb
                          WHERE sb.product_id = srl.product_id
                            AND sb.unit_id = srl.unit_id
                            AND sb.warehouse_id = srl.warehouse_id
                            AND sb.location_id = srl.location_id
                            AND sb.batch_id IS NOT DISTINCT FROM srl.batch_id
                      )
                  )
            );
            """;

        AddParameter(command, "reservation_id", DbType.Int64, reservationId);
        AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        if (result is bool hasInvalidAllocation && hasInvalidAllocation)
        {
            throw new InvalidOperationException(
                $"Reservation {reservationId} contains an unlinked or missing stock allocation. Cancellation was rolled back.");
        }
    }

    private static async Task<List<ReservationAllocation>> LockReservationAllocationsAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderId,
        long reservationId,
        CancellationToken cancellationToken)
    {
        var allocations = new List<ReservationAllocation>();

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT
                srl.reservation_id,
                srl.reservation_line_id,
                srl.sales_order_line_id,
                sb.stock_balance_id,
                srl.product_id,
                srl.unit_id,
                srl.warehouse_id,
                srl.location_id,
                srl.batch_id,
                srl.reserved_quantity,
                CASE
                    WHEN srl.unit_id = p.base_unit_id THEN 1::numeric
                    ELSE stock_unit.conversion_factor
                END AS stock_unit_to_base_factor,
                CASE
                    WHEN sol.unit_id = p.base_unit_id THEN 1::numeric
                    ELSE order_unit.conversion_factor
                END AS order_unit_to_base_factor
            FROM inventory.stock_reservation_lines srl
            JOIN inventory.stock_balances sb
                ON sb.product_id = srl.product_id
               AND sb.unit_id = srl.unit_id
               AND sb.warehouse_id = srl.warehouse_id
               AND sb.location_id = srl.location_id
               AND sb.batch_id IS NOT DISTINCT FROM srl.batch_id
            JOIN sales.sales_order_lines sol
                ON sol.sales_order_line_id = srl.sales_order_line_id
               AND sol.sales_order_id = @sales_order_id
            JOIN catalog.products p
                ON p.product_id = srl.product_id
            LEFT JOIN catalog.product_units stock_unit
                ON stock_unit.product_id = srl.product_id
               AND stock_unit.unit_id = srl.unit_id
            LEFT JOIN catalog.product_units order_unit
                ON order_unit.product_id = sol.product_id
               AND order_unit.unit_id = sol.unit_id
            WHERE srl.reservation_id = @reservation_id
              AND srl.reserved_quantity > 0
            ORDER BY srl.sales_order_line_id, srl.reservation_line_id
            FOR UPDATE OF srl, sb;
            """;

        AddParameter(command, "reservation_id", DbType.Int64, reservationId);
        AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var stockFactorOrdinal = reader.GetOrdinal("stock_unit_to_base_factor");
            var orderFactorOrdinal = reader.GetOrdinal("order_unit_to_base_factor");

            if (reader.IsDBNull(stockFactorOrdinal) || reader.IsDBNull(orderFactorOrdinal))
            {
                throw new InvalidOperationException(
                    $"Reservation {reservationId} has a missing product-unit conversion. Cancellation was rolled back.");
            }

            var batchOrdinal = reader.GetOrdinal("batch_id");

            allocations.Add(new ReservationAllocation(
                reader.GetInt64(reader.GetOrdinal("reservation_id")),
                reader.GetInt64(reader.GetOrdinal("reservation_line_id")),
                reader.GetInt64(reader.GetOrdinal("sales_order_line_id")),
                reader.GetInt64(reader.GetOrdinal("stock_balance_id")),
                reader.GetInt64(reader.GetOrdinal("product_id")),
                reader.GetInt64(reader.GetOrdinal("unit_id")),
                reader.GetInt64(reader.GetOrdinal("warehouse_id")),
                reader.GetInt64(reader.GetOrdinal("location_id")),
                reader.IsDBNull(batchOrdinal) ? null : reader.GetInt64(batchOrdinal),
                reader.GetDecimal(reader.GetOrdinal("reserved_quantity")),
                reader.GetDecimal(stockFactorOrdinal),
                reader.GetDecimal(orderFactorOrdinal)));
        }

        return allocations;
    }

    private static async Task DecreaseStockReservationAsync(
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
            SET quantity_reserved = quantity_reserved - @quantity,
                version = version + 1,
                updated_at = now()
            WHERE stock_balance_id = @stock_balance_id
              AND quantity_reserved >= @quantity;
            """;

        AddParameter(command, "stock_balance_id", DbType.Int64, stockBalanceId);
        AddParameter(command, "quantity", DbType.Decimal, quantity);

        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException(
                $"Stock balance {stockBalanceId} no longer contains the reserved quantity. Cancellation was rolled back.");
        }
    }

    private static async Task ReleaseReservationLineAsync(
        DbConnection connection,
        DbTransaction transaction,
        long reservationLineId,
        decimal quantity,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE inventory.stock_reservation_lines
            SET reserved_quantity = reserved_quantity - @quantity
            WHERE reservation_line_id = @reservation_line_id
              AND reserved_quantity >= @quantity;
            """;

        AddParameter(command, "reservation_line_id", DbType.Int64, reservationLineId);
        AddParameter(command, "quantity", DbType.Decimal, quantity);

        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException(
                $"Reservation line {reservationLineId} changed during cancellation. Cancellation was rolled back.");
        }
    }

    private static async Task InsertReleaseMovementAsync(
        DbConnection connection,
        DbTransaction transaction,
        ReservationAllocation allocation,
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
                'RELEASE_RESERVATION',
                @quantity,
                'RESERVATION',
                @reference_id,
                @performed_by
            );
            """;

        AddParameter(command, "product_id", DbType.Int64, allocation.ProductId);
        AddParameter(command, "unit_id", DbType.Int64, allocation.UnitId);
        AddParameter(command, "warehouse_id", DbType.Int64, allocation.WarehouseId);
        AddParameter(command, "location_id", DbType.Int64, allocation.LocationId);
        AddParameter(command, "batch_id", DbType.Int64,
            allocation.BatchId.HasValue ? allocation.BatchId.Value : DBNull.Value);
        AddParameter(command, "quantity", DbType.Decimal, allocation.ReservedQuantity);
        AddParameter(command, "reference_id", DbType.String,
            allocation.ReservationId.ToString());
        AddParameter(command, "performed_by", DbType.Int64, performedBy);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ClearSalesOrderLineReservationsAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE sales.sales_order_lines
            SET reserved_quantity = 0
            WHERE sales_order_id = @sales_order_id;
            """;

        AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task CancelReservationHeaderAsync(
        DbConnection connection,
        DbTransaction transaction,
        long reservationId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE inventory.stock_reservations
            SET status = 'CANCELLED',
                updated_at = now(),
                version = version + 1
            WHERE reservation_id = @reservation_id
              AND status IN ('DRAFT', 'CONFIRMED', 'PARTIALLY_COLLECTED');
            """;

        AddParameter(command, "reservation_id", DbType.Int64, reservationId);

        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException(
                $"Reservation {reservationId} could not be cancelled. Cancellation was rolled back.");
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

