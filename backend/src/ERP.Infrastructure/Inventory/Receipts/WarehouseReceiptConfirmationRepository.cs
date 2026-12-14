using System.Data;
using System.Data.Common;
using ERP.Application.Inventory.Receipts;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Inventory.Receipts;

public sealed class WarehouseReceiptConfirmationRepository
    : IWarehouseReceiptConfirmationRepository
{
    private sealed record ReceiptLine(
        long ReceiptLineId,
        long ProductId,
        long UnitId,
        decimal Quantity,
        decimal BonusQuantity,
        long? PurchaseInvoiceLineId,
        decimal PurchasePrice,
        decimal Discount,
        DateOnly? ExpiryDate,
        string? SupplierLotNumber,
        DateOnly? ManufactureDate,
        long? ExistingBatchId,
        bool ExpiryRequired);

    private readonly ErpDbContext _db;

    public WarehouseReceiptConfirmationRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<WarehouseReceiptConfirmationResult?> ConfirmAsync(
        long receiptId,
        long confirmedBy,
        CancellationToken cancellationToken)
    {
        if (receiptId <= 0 || confirmedBy <= 0)
            return null;

        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;
        if (shouldClose)
            await _db.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            await using var transaction =
                await connection.BeginTransactionAsync(cancellationToken);

            long supplierId;
            long warehouseId;
            long locationId;
            string status;

            // Lock the receipt header so two confirmation requests cannot
            // create duplicate batches or stock movements.
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT supplier_id, warehouse_id, location_id, status
                    FROM inventory.warehouse_receipts
                    WHERE receipt_id = @receipt_id
                    FOR UPDATE;
                    """;
                AddParameter(command, "receipt_id", DbType.Int64, receiptId);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    return null;

                supplierId = reader.GetInt64(0);
                warehouseId = reader.GetInt64(1);
                locationId = reader.GetInt64(2);
                status = reader.GetString(3);
            }

            if (status != "DRAFT")
                return null;

            await ValidateReceiptActorsAsync(
                connection, transaction, supplierId, warehouseId,
                locationId, confirmedBy, cancellationToken);

            var lines = await GetReceiptLinesAsync(
                connection, transaction, receiptId, cancellationToken);
            if (lines.Count == 0)
                throw new InvalidOperationException(
                    "A warehouse receipt must contain at least one line before confirmation.");

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var productIds = new SortedSet<long>();

            foreach (var line in lines)
            {
                ValidateReceiptLine(line, today);

                var receivedQuantity = line.Quantity + line.BonusQuantity;
                var totalCost = decimal.Round(
                    (line.Quantity * line.PurchasePrice) - line.Discount,
                    4,
                    MidpointRounding.AwayFromZero);
                var effectiveUnitCost = receivedQuantity == 0
                    ? 0
                    : totalCost / receivedQuantity;

                var batchId = await CreateBatchAsync(
                    connection, transaction, line, supplierId,
                    cancellationToken);

                await AttachBatchToReceiptLineAsync(
                    connection, transaction, receiptId,
                    line.ReceiptLineId, batchId, cancellationToken);

                await InsertStockBalanceAsync(
                    connection, transaction, line, warehouseId,
                    locationId, batchId, receivedQuantity,
                    cancellationToken);

                var movementId = await InsertReceiptMovementAsync(
                    connection, transaction, line, warehouseId,
                    locationId, batchId, receivedQuantity,
                    receiptId, confirmedBy, cancellationToken);

                await InsertBatchReceiptSourceAsync(
                    connection, transaction, line, supplierId,
                    batchId, receivedQuantity, effectiveUnitCost,
                    cancellationToken);

                await ApplyMwaReceiptAsync(
                    connection, transaction, line.ProductId,
                    warehouseId, line.UnitId, receivedQuantity,
                    totalCost, receiptId, movementId, confirmedBy,
                    cancellationToken);

                productIds.Add(line.ProductId);
            }

            await MarkReceiptConfirmedAsync(
                connection, transaction, receiptId,
                confirmedBy, cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            return new WarehouseReceiptConfirmationResult(
                warehouseId, productIds.ToArray());
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    private static async Task ValidateReceiptActorsAsync(
        DbConnection connection,
        DbTransaction transaction,
        long supplierId,
        long warehouseId,
        long locationId,
        long confirmedBy,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT
                EXISTS (
                    SELECT 1
                    FROM party.business_entities e
                    JOIN party.entity_roles r ON r.entity_id = e.entity_id
                    WHERE e.entity_id = @supplier_id
                      AND e.status = 'ACTIVE'
                      AND r.role_code = 'SUPPLIER'
                ),
                EXISTS (
                    SELECT 1
                    FROM inventory.warehouses w
                    JOIN inventory.storage_locations l
                      ON l.warehouse_id = w.warehouse_id
                    WHERE w.warehouse_id = @warehouse_id
                      AND w.is_active = TRUE
                      AND l.location_id = @location_id
                      AND l.is_active = TRUE
                ),
                EXISTS (
                    SELECT 1
                    FROM identity.users u
                    WHERE u.user_id = @confirmed_by
                      AND u.status = 'ACTIVE'
                      AND u.is_active = TRUE
                );
            """;
        AddParameter(command, "supplier_id", DbType.Int64, supplierId);
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
        AddParameter(command, "location_id", DbType.Int64, locationId);
        AddParameter(command, "confirmed_by", DbType.Int64, confirmedBy);

        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) ||
            !reader.GetBoolean(0) ||
            !reader.GetBoolean(1) ||
            !reader.GetBoolean(2))
        {
            throw new InvalidOperationException(
                "The supplier, warehouse/location, or confirming user is invalid or inactive.");
        }
    }

    private static async Task<List<ReceiptLine>> GetReceiptLinesAsync(
        DbConnection connection,
        DbTransaction transaction,
        long receiptId,
        CancellationToken cancellationToken)
    {
        var lines = new List<ReceiptLine>();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT
                rl.receipt_line_id,
                rl.product_id,
                rl.unit_id,
                rl.quantity,
                rl.bonus_quantity,
                rl.purchase_invoice_line_id,
                rl.purchase_price,
                rl.discount,
                rl.expiry_date,
                rl.supplier_lot_number,
                rl.manufacture_date,
                rl.batch_id,
                p.expiry_required
            FROM inventory.warehouse_receipt_lines rl
            JOIN catalog.products p ON p.product_id = rl.product_id
            WHERE rl.receipt_id = @receipt_id
            ORDER BY rl.receipt_line_id
            FOR UPDATE OF rl;
            """;
        AddParameter(command, "receipt_id", DbType.Int64, receiptId);

        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            lines.Add(new ReceiptLine(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetInt64(2),
                reader.GetDecimal(3),
                reader.GetDecimal(4),
                reader.IsDBNull(5) ? null : reader.GetInt64(5),
                reader.GetDecimal(6),
                reader.GetDecimal(7),
                reader.IsDBNull(8) ? null : DateOnly.FromDateTime(reader.GetDateTime(8)),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : DateOnly.FromDateTime(reader.GetDateTime(10)),
                reader.IsDBNull(11) ? null : reader.GetInt64(11),
                reader.GetBoolean(12)));
        }

        return lines;
    }

    private static void ValidateReceiptLine(ReceiptLine line, DateOnly today)
    {
        if (line.ExistingBatchId.HasValue)
            throw new InvalidOperationException(
                $"Receipt line {line.ReceiptLineId} is already linked to a batch.");

        if (line.Quantity <= 0 || line.BonusQuantity < 0)
            throw new InvalidOperationException(
                $"Receipt line {line.ReceiptLineId} has an invalid quantity.");

        var totalCost = (line.Quantity * line.PurchasePrice) - line.Discount;
        if (line.PurchasePrice < 0 || line.Discount < 0 || totalCost < 0)
            throw new InvalidOperationException(
                $"Receipt line {line.ReceiptLineId} has an invalid purchase cost or discount.");

        if (line.ExpiryRequired && !line.ExpiryDate.HasValue)
            throw new InvalidOperationException(
                $"Product {line.ProductId} requires an expiry date.");

        if (line.ExpiryDate.HasValue && line.ExpiryDate.Value < today)
            throw new InvalidOperationException(
                $"Receipt line {line.ReceiptLineId} has an expiry date in the past.");

        if (line.ExpiryDate.HasValue && line.ManufactureDate.HasValue &&
            line.ManufactureDate.Value > line.ExpiryDate.Value)
        {
            throw new InvalidOperationException(
                $"Receipt line {line.ReceiptLineId} has a manufacture date after its expiry date.");
        }
    }

    private static async Task<long> CreateBatchAsync(
        DbConnection connection,
        DbTransaction transaction,
        ReceiptLine line,
        long supplierId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO inventory.inventory_batches (
                product_id,
                expiry_date,
                supplier_lot_number,
                manufacture_date,
                first_received_at,
                supplier_id,
                source_purchase_invoice_line_id
            )
            VALUES (
                @product_id,
                @expiry_date,
                @supplier_lot_number,
                @manufacture_date,
                now(),
                @supplier_id,
                @purchase_invoice_line_id
            )
            RETURNING batch_id;
            """;
        AddParameter(command, "product_id", DbType.Int64, line.ProductId);
        AddParameter(command, "expiry_date", DbType.Date,
            line.ExpiryDate.HasValue ? line.ExpiryDate.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value);
        AddParameter(command, "supplier_lot_number", DbType.String,
            string.IsNullOrWhiteSpace(line.SupplierLotNumber) ? DBNull.Value : line.SupplierLotNumber);
        AddParameter(command, "manufacture_date", DbType.Date,
            line.ManufactureDate.HasValue ? line.ManufactureDate.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value);
        AddParameter(command, "supplier_id", DbType.Int64, supplierId);
        AddParameter(command, "purchase_invoice_line_id", DbType.Int64,
            line.PurchaseInvoiceLineId.HasValue ? line.PurchaseInvoiceLineId.Value : DBNull.Value);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is long id
            ? id
            : throw new InvalidOperationException("The inventory batch was not created.");
    }

    private static async Task AttachBatchToReceiptLineAsync(
        DbConnection connection,
        DbTransaction transaction,
        long receiptId,
        long receiptLineId,
        long batchId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE inventory.warehouse_receipt_lines
            SET batch_id = @batch_id
            WHERE receipt_id = @receipt_id
              AND receipt_line_id = @receipt_line_id
              AND batch_id IS NULL;
            """;
        AddParameter(command, "batch_id", DbType.Int64, batchId);
        AddParameter(command, "receipt_id", DbType.Int64, receiptId);
        AddParameter(command, "receipt_line_id", DbType.Int64, receiptLineId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException(
                $"Could not attach the new batch to receipt line {receiptLineId}.");
    }

    private static async Task InsertStockBalanceAsync(
        DbConnection connection,
        DbTransaction transaction,
        ReceiptLine line,
        long warehouseId,
        long locationId,
        long batchId,
        decimal quantity,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO inventory.stock_balances (
                product_id, unit_id, warehouse_id, location_id, batch_id,
                quantity_on_hand, quantity_reserved
            )
            VALUES (
                @product_id, @unit_id, @warehouse_id, @location_id, @batch_id,
                @quantity, 0
            );
            """;
        AddParameter(command, "product_id", DbType.Int64, line.ProductId);
        AddParameter(command, "unit_id", DbType.Int64, line.UnitId);
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
        AddParameter(command, "location_id", DbType.Int64, locationId);
        AddParameter(command, "batch_id", DbType.Int64, batchId);
        AddParameter(command, "quantity", DbType.Decimal, quantity);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<long> InsertReceiptMovementAsync(
        DbConnection connection,
        DbTransaction transaction,
        ReceiptLine line,
        long warehouseId,
        long locationId,
        long batchId,
        decimal quantity,
        long receiptId,
        long confirmedBy,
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
                'PURCHASE_RECEIPT', @quantity, 'WAREHOUSE_RECEIPT', @reference_id, @performed_by
            )
            RETURNING movement_id;
            """;
        AddParameter(command, "product_id", DbType.Int64, line.ProductId);
        AddParameter(command, "unit_id", DbType.Int64, line.UnitId);
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
        AddParameter(command, "location_id", DbType.Int64, locationId);
        AddParameter(command, "batch_id", DbType.Int64, batchId);
        AddParameter(command, "quantity", DbType.Decimal, quantity);
        AddParameter(command, "reference_id", DbType.String, receiptId.ToString());
        AddParameter(command, "performed_by", DbType.Int64, confirmedBy);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is long id
            ? id
            : throw new InvalidOperationException("The purchase receipt movement was not created.");
    }

    private static async Task InsertBatchReceiptSourceAsync(
        DbConnection connection,
        DbTransaction transaction,
        ReceiptLine line,
        long supplierId,
        long batchId,
        decimal quantity,
        decimal effectiveUnitCost,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO inventory.batch_receipt_sources (
                batch_id, receipt_line_id, supplier_id, purchase_invoice_line_id,
                supplier_lot_number, quantity_received, unit_id, effective_unit_cost
            )
            VALUES (
                @batch_id, @receipt_line_id, @supplier_id, @purchase_invoice_line_id,
                @supplier_lot_number, @quantity_received, @unit_id, @effective_unit_cost
            );
            """;
        AddParameter(command, "batch_id", DbType.Int64, batchId);
        AddParameter(command, "receipt_line_id", DbType.Int64, line.ReceiptLineId);
        AddParameter(command, "supplier_id", DbType.Int64, supplierId);
        AddParameter(command, "purchase_invoice_line_id", DbType.Int64,
            line.PurchaseInvoiceLineId.HasValue ? line.PurchaseInvoiceLineId.Value : DBNull.Value);
        AddParameter(command, "supplier_lot_number", DbType.String,
            string.IsNullOrWhiteSpace(line.SupplierLotNumber) ? DBNull.Value : line.SupplierLotNumber);
        AddParameter(command, "quantity_received", DbType.Decimal, quantity);
        AddParameter(command, "unit_id", DbType.Int64, line.UnitId);
        AddParameter(command, "effective_unit_cost", DbType.Decimal, effectiveUnitCost);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ApplyMwaReceiptAsync(
        DbConnection connection,
        DbTransaction transaction,
        long productId,
        long warehouseId,
        long unitId,
        decimal quantity,
        decimal totalCost,
        long receiptId,
        long movementId,
        long confirmedBy,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT inventory.apply_mwa_receipt(
                @product_id, @warehouse_id, @unit_id, @quantity, @total_cost,
                'WAREHOUSE_RECEIPT', @reference_id, @movement_id, @confirmed_by
            );
            """;
        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "warehouse_id", DbType.Int64, warehouseId);
        AddParameter(command, "unit_id", DbType.Int64, unitId);
        AddParameter(command, "quantity", DbType.Decimal, quantity);
        AddParameter(command, "total_cost", DbType.Decimal, totalCost);
        AddParameter(command, "reference_id", DbType.String, receiptId.ToString());
        AddParameter(command, "movement_id", DbType.Int64, movementId);
        AddParameter(command, "confirmed_by", DbType.Int64, confirmedBy);
        await command.ExecuteScalarAsync(cancellationToken);
    }

    private static async Task MarkReceiptConfirmedAsync(
        DbConnection connection,
        DbTransaction transaction,
        long receiptId,
        long confirmedBy,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE inventory.warehouse_receipts
            SET status = 'CONFIRMED',
                confirmed_by = @confirmed_by,
                confirmed_at = now(),
                updated_at = now()
            WHERE receipt_id = @receipt_id
              AND status = 'DRAFT';
            """;
        AddParameter(command, "confirmed_by", DbType.Int64, confirmedBy);
        AddParameter(command, "receipt_id", DbType.Int64, receiptId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException(
                "The receipt status changed during confirmation. No receipt changes were committed.");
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
