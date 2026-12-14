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

public sealed class SalesOrderFulfillmentRepository
    : ISalesOrderFulfillmentRepository
{
    // The current quantity columns use NUMERIC(19,6). Keep physical stock
    // allocations aligned with the precision used by reservation confirmation.
    private const decimal QuantityScale = 1_000_000m;
    private const decimal QuantityTolerance = 0.000001m;

    private readonly ErpDbContext _db;

    private sealed record OrderLine(
        long ProductId,
        long UnitId,
        long BaseUnitId,
        decimal UnitToBaseFactor,
        decimal RequestedQuantity,
        decimal ReservedQuantity,
        decimal FulfilledQuantity);

    private sealed record ReservationCandidate(
        long ReservationLineId,
        long StockBalanceId,
        long ProductId,
        long UnitId,
        long LocationId,
        long? BatchId,
        decimal ReservedQuantity,
        decimal UnitToBaseFactor);

    public SalesOrderFulfillmentRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<bool> FulfillAsync(
        long salesOrderId,
        FulfillSalesOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (salesOrderId <= 0 ||
            request is null ||
            request.FulfilledBy <= 0 ||
            request.Lines is null ||
            request.Lines.Count == 0 ||
            request.Lines.Any(x =>
                x.SalesOrderLineId <= 0 || x.Quantity <= 0) ||
            request.Lines.Select(x => x.SalesOrderLineId).Distinct().Count()
                != request.Lines.Count)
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

            long warehouseId;
            string orderStatus;
            bool fulfilledByIsActive;

            // Lock the order first. All fulfillment attempts for this order
            // serialize on this row and cannot issue the same reservation twice.
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT
                        so.warehouse_id,
                        so.status,
                        EXISTS (
                            SELECT 1
                            FROM identity.users u
                            WHERE u.user_id = @fulfilled_by
                              AND u.status = 'ACTIVE'
                              AND u.is_active = TRUE
                        ) AS fulfilled_by_is_active
                    FROM sales.sales_orders so
                    WHERE so.sales_order_id = @sales_order_id
                    FOR UPDATE OF so;
                    """;

                AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);
                AddParameter(command, "fulfilled_by", DbType.Int64, request.FulfilledBy);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                    return false;

                warehouseId = reader.GetInt64(reader.GetOrdinal("warehouse_id"));
                orderStatus = reader.GetString(reader.GetOrdinal("status"));
                fulfilledByIsActive = reader.GetBoolean(
                    reader.GetOrdinal("fulfilled_by_is_active"));
            }

            if (!fulfilledByIsActive ||
                orderStatus is not ("RESERVED" or "PARTIALLY_RESERVED" or "PARTIALLY_FULFILLED"))
            {
                return false;
            }

            long reservationId;
            string reservationStatus;

            // A sales order has one reservation header created during confirmation.
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT reservation_id, status
                    FROM inventory.stock_reservations
                    WHERE sales_order_id = @sales_order_id
                    ORDER BY reservation_id DESC
                    LIMIT 1
                    FOR UPDATE;
                    """;

                AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                    return false;

                reservationId = reader.GetInt64(reader.GetOrdinal("reservation_id"));
                reservationStatus = reader.GetString(reader.GetOrdinal("status"));
            }

            if (reservationStatus is not ("CONFIRMED" or "PARTIALLY_COLLECTED"))
                return false;

            // Lock/process line IDs in a stable order to reduce deadlock risk.
            foreach (var requestedLine in request.Lines
                         .OrderBy(x => x.SalesOrderLineId))
            {
                var orderLine = await GetOrderLineAsync(
                    connection,
                    transaction,
                    salesOrderId,
                    requestedLine.SalesOrderLineId,
                    cancellationToken);

                if (orderLine is null ||
                    orderLine.UnitToBaseFactor <= 0 ||
                    requestedLine.Quantity > orderLine.ReservedQuantity ||
                    orderLine.FulfilledQuantity + requestedLine.Quantity
                        > orderLine.RequestedQuantity)
                {
                    return false;
                }

                var candidates = await GetReservationCandidatesAsync(
                    connection,
                    transaction,
                    reservationId,
                    requestedLine.SalesOrderLineId,
                    orderLine.ProductId,
                    warehouseId,
                    cancellationToken);

                var remainingOrderQuantity = requestedLine.Quantity;

                foreach (var candidate in candidates)
                {
                    if (remainingOrderQuantity <= 0)
                        break;

                    if (candidate.UnitToBaseFactor <= 0 ||
                        candidate.ReservedQuantity <= 0)
                    {
                        continue;
                    }

                    var remainingBaseQuantity =
                        remainingOrderQuantity * orderLine.UnitToBaseFactor;
                    var candidateBaseQuantity =
                        candidate.ReservedQuantity * candidate.UnitToBaseFactor;
                    var desiredBaseQuantity = Math.Min(
                        remainingBaseQuantity,
                        candidateBaseQuantity);

                    // Reservation confirmation uses the same six-decimal physical
                    // quantity scale and rounds upward to avoid under-reserving.
                    var stockQuantity = decimal.Ceiling(
                        (desiredBaseQuantity / candidate.UnitToBaseFactor)
                        * QuantityScale) / QuantityScale;

                    if (stockQuantity > candidate.ReservedQuantity)
                        stockQuantity = candidate.ReservedQuantity;

                    if (stockQuantity <= 0)
                        continue;

                    await DecreaseStockBalanceAsync(
                        connection,
                        transaction,
                        candidate.StockBalanceId,
                        stockQuantity,
                        cancellationToken);

                    await CollectReservationLineAsync(
                        connection,
                        transaction,
                        candidate.ReservationLineId,
                        stockQuantity,
                        cancellationToken);

                    var movementId = await InsertSaleMovementAsync(
                        connection,
                        transaction,
                        candidate,
                        warehouseId,
                        stockQuantity,
                        salesOrderId,
                        request.FulfilledBy,
                        cancellationToken);

                    // The SQL function converts this physical stock unit to the
                    // product base unit, updates MWA and appends its ISSUE ledger row.
                    await ApplyMwaIssueAsync(
                        connection,
                        transaction,
                        candidate.ProductId,
                        warehouseId,
                        candidate.UnitId,
                        stockQuantity,
                        salesOrderId,
                        movementId,
                        request.FulfilledBy,
                        cancellationToken);

                    var baseQuantityIssued =
                        stockQuantity * candidate.UnitToBaseFactor;
                    var orderQuantityCovered =
                        baseQuantityIssued / orderLine.UnitToBaseFactor;

                    remainingOrderQuantity = Math.Max(
                        0m,
                        remainingOrderQuantity - orderQuantityCovered);
                }

                if (remainingOrderQuantity > QuantityTolerance)
                {
                    throw new InvalidOperationException(
                        $"The reserved stock for sales order line {requestedLine.SalesOrderLineId} " +
                        "is insufficient or inconsistent. No stock was issued.");
                }

                await UpdateSalesOrderLineFulfillmentAsync(
                    connection,
                    transaction,
                    requestedLine.SalesOrderLineId,
                    requestedLine.Quantity,
                    cancellationToken);
            }

            await UpdateReservationHeaderStatusAsync(
                connection,
                transaction,
                reservationId,
                cancellationToken);

            await RefreshSalesOrderStatusAsync(
                connection,
                transaction,
                salesOrderId,
                cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    private static async Task<OrderLine?> GetOrderLineAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderId,
        long salesOrderLineId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT
                sol.product_id,
                sol.unit_id,
                p.base_unit_id,
                CASE
                    WHEN sol.unit_id = p.base_unit_id THEN 1::numeric
                    ELSE pu.conversion_factor
                END AS unit_to_base_factor,
                sol.requested_quantity,
                sol.reserved_quantity,
                sol.fulfilled_quantity
            FROM sales.sales_order_lines sol
            JOIN catalog.products p
                ON p.product_id = sol.product_id
            LEFT JOIN catalog.product_units pu
                ON pu.product_id = sol.product_id
               AND pu.unit_id = sol.unit_id
            WHERE sol.sales_order_id = @sales_order_id
              AND sol.sales_order_line_id = @sales_order_line_id
            FOR UPDATE OF sol;
            """;

        AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);
        AddParameter(command, "sales_order_line_id", DbType.Int64, salesOrderLineId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;

        var factorOrdinal = reader.GetOrdinal("unit_to_base_factor");
        if (reader.IsDBNull(factorOrdinal))
            return null;

        return new OrderLine(
            reader.GetInt64(reader.GetOrdinal("product_id")),
            reader.GetInt64(reader.GetOrdinal("unit_id")),
            reader.GetInt64(reader.GetOrdinal("base_unit_id")),
            reader.GetDecimal(factorOrdinal),
            reader.GetDecimal(reader.GetOrdinal("requested_quantity")),
            reader.GetDecimal(reader.GetOrdinal("reserved_quantity")),
            reader.GetDecimal(reader.GetOrdinal("fulfilled_quantity")));
    }

    private static async Task<List<ReservationCandidate>> GetReservationCandidatesAsync(
        DbConnection connection,
        DbTransaction transaction,
        long reservationId,
        long salesOrderLineId,
        long productId,
        long warehouseId,
        CancellationToken cancellationToken)
    {
        var candidates = new List<ReservationCandidate>();

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT
                srl.reservation_line_id,
                sb.stock_balance_id,
                srl.product_id,
                srl.unit_id,
                srl.location_id,
                srl.batch_id,
                srl.reserved_quantity,
                CASE
                    WHEN srl.unit_id = p.base_unit_id THEN 1::numeric
                    ELSE pu.conversion_factor
                END AS unit_to_base_factor
            FROM inventory.stock_reservation_lines srl
            JOIN inventory.stock_balances sb
                ON sb.product_id = srl.product_id
               AND sb.unit_id = srl.unit_id
               AND sb.warehouse_id = srl.warehouse_id
               AND sb.location_id = srl.location_id
               AND sb.batch_id IS NOT DISTINCT FROM srl.batch_id
            JOIN catalog.products p
                ON p.product_id = srl.product_id
            LEFT JOIN catalog.product_units pu
                ON pu.product_id = srl.product_id
               AND pu.unit_id = srl.unit_id
            LEFT JOIN inventory.inventory_batches b
                ON b.batch_id = srl.batch_id
            WHERE srl.reservation_id = @reservation_id
              AND srl.sales_order_line_id = @sales_order_line_id
              AND srl.product_id = @product_id
              AND srl.warehouse_id = @warehouse_id
              AND srl.reserved_quantity > 0
              AND (
                    (p.expiry_required = FALSE
                     AND (b.expiry_date IS NULL OR b.expiry_date >= CURRENT_DATE))
                    OR
                    (p.expiry_required = TRUE
                     AND srl.batch_id IS NOT NULL
                     AND b.expiry_date IS NOT NULL
                     AND b.expiry_date >= CURRENT_DATE)
              )
            ORDER BY
                b.expiry_date ASC NULLS LAST,
                srl.batch_id ASC NULLS LAST,
                srl.location_id,
                srl.reservation_line_id
            FOR UPDATE OF srl, sb;
            """;

        AddParameter(command, "reservation_id", DbType.Int64, reservationId);
        AddParameter(command, "sales_order_line_id", DbType.Int64, salesOrderLineId);
        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var factorOrdinal = reader.GetOrdinal("unit_to_base_factor");
            if (reader.IsDBNull(factorOrdinal))
                throw new InvalidOperationException(
                    $"No unit conversion is configured for reservation line " +
                    $"{reader.GetInt64(reader.GetOrdinal("reservation_line_id"))}.");

            candidates.Add(new ReservationCandidate(
                reader.GetInt64(reader.GetOrdinal("reservation_line_id")),
                reader.GetInt64(reader.GetOrdinal("stock_balance_id")),
                reader.GetInt64(reader.GetOrdinal("product_id")),
                reader.GetInt64(reader.GetOrdinal("unit_id")),
                reader.GetInt64(reader.GetOrdinal("location_id")),
                reader.IsDBNull(reader.GetOrdinal("batch_id"))
                    ? null
                    : reader.GetInt64(reader.GetOrdinal("batch_id")),
                reader.GetDecimal(reader.GetOrdinal("reserved_quantity")),
                reader.GetDecimal(factorOrdinal)));
        }

        return candidates;
    }

    private static async Task DecreaseStockBalanceAsync(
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
            SET quantity_on_hand = quantity_on_hand - @quantity,
                quantity_reserved = quantity_reserved - @quantity,
                version = version + 1,
                updated_at = now()
            WHERE stock_balance_id = @stock_balance_id
              AND quantity_on_hand >= @quantity
              AND quantity_reserved >= @quantity;
            """;

        AddParameter(command, "stock_balance_id", DbType.Int64, stockBalanceId);
        AddParameter(command, "quantity", DbType.Decimal, quantity);

        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException(
                "The physical stock balance no longer contains the reserved quantity. " +
                "No stock was issued.");
        }
    }

    private static async Task CollectReservationLineAsync(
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
            SET collected_quantity = collected_quantity + @quantity
            WHERE reservation_line_id = @reservation_line_id
              AND reserved_quantity >= @quantity
              AND collected_quantity + @quantity <= requested_quantity;
            """;

        AddParameter(command, "reservation_line_id", DbType.Int64, reservationLineId);
        AddParameter(command, "quantity", DbType.Decimal, quantity);

        // The BEFORE trigger reduces reserved_quantity by the collected delta.
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException(
                "The reservation line could not be collected. No stock was issued.");
        }
    }

    private static async Task<long> InsertSaleMovementAsync(
        DbConnection connection,
        DbTransaction transaction,
        ReservationCandidate candidate,
        long warehouseId,
        decimal quantity,
        long salesOrderId,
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
                'SALE',
                -@quantity,
                'SALES_ORDER',
                @reference_id,
                @performed_by
            )
            RETURNING movement_id;
            """;

        AddParameter(command, "product_id", DbType.Int64, candidate.ProductId);
        AddParameter(command, "unit_id", DbType.Int64, candidate.UnitId);
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
        AddParameter(command, "location_id", DbType.Int64, candidate.LocationId);
        AddParameter(command, "batch_id", DbType.Int64,
            candidate.BatchId.HasValue ? candidate.BatchId.Value : DBNull.Value);
        AddParameter(command, "quantity", DbType.Decimal, quantity);
        AddParameter(command, "reference_id", DbType.String, salesOrderId.ToString());
        AddParameter(command, "performed_by", DbType.Int64, performedBy);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is long movementId
            ? movementId
            : throw new InvalidOperationException(
                "The SALE stock movement was not created.");
    }

    private static async Task ApplyMwaIssueAsync(
        DbConnection connection,
        DbTransaction transaction,
        long productId,
        long warehouseId,
        long unitId,
        decimal quantity,
        long salesOrderId,
        long movementId,
        long performedBy,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT inventory.apply_mwa_issue(
                @product_id,
                @warehouse_id,
                @unit_id,
                @quantity,
                'SALES_ORDER',
                @reference_id,
                @movement_id,
                @performed_by
            );
            """;

        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
        AddParameter(command, "unit_id", DbType.Int64, unitId);
        AddParameter(command, "quantity", DbType.Decimal, quantity);
        AddParameter(command, "reference_id", DbType.String, salesOrderId.ToString());
        AddParameter(command, "movement_id", DbType.Int64, movementId);
        AddParameter(command, "performed_by", DbType.Int64, performedBy);

        await command.ExecuteScalarAsync(cancellationToken);
    }

    private static async Task UpdateSalesOrderLineFulfillmentAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderLineId,
        decimal quantity,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE sales.sales_order_lines
            SET reserved_quantity = reserved_quantity - @quantity,
                fulfilled_quantity = fulfilled_quantity + @quantity
            WHERE sales_order_line_id = @sales_order_line_id
              AND reserved_quantity >= @quantity
              AND fulfilled_quantity + @quantity <= requested_quantity;
            """;

        AddParameter(command, "sales_order_line_id", DbType.Int64, salesOrderLineId);
        AddParameter(command, "quantity", DbType.Decimal, quantity);

        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException(
                "The sales order line could not be updated after stock issue. " +
                "No stock was issued.");
        }
    }

    private static async Task UpdateReservationHeaderStatusAsync(
        DbConnection connection,
        DbTransaction transaction,
        long reservationId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            WITH totals AS (
                SELECT
                    COALESCE(SUM(reserved_quantity), 0) AS reserved_total,
                    COALESCE(SUM(collected_quantity), 0) AS collected_total
                FROM inventory.stock_reservation_lines
                WHERE reservation_id = @reservation_id
            )
            UPDATE inventory.stock_reservations r
            SET status = CASE
                    WHEN totals.reserved_total > 0 THEN 'PARTIALLY_COLLECTED'
                    ELSE 'COLLECTED'
                END,
                collected_at = CASE
                    WHEN totals.collected_total > 0
                        THEN COALESCE(r.collected_at, now())
                    ELSE r.collected_at
                END,
                updated_at = now(),
                version = version + 1
            FROM totals
            WHERE r.reservation_id = @reservation_id;
            """;

        AddParameter(command, "reservation_id", DbType.Int64, reservationId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task RefreshSalesOrderStatusAsync(
        DbConnection connection,
        DbTransaction transaction,
        long salesOrderId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT sales.refresh_order_status(@sales_order_id);";

        AddParameter(command, "sales_order_id", DbType.Int64, salesOrderId);
        await command.ExecuteScalarAsync(cancellationToken);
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
