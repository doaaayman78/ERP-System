using System.Data;
using System.Data.Common;
using ERP.Application.Inventory.Receipts;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Inventory.Receipts;

public sealed class WarehouseReceiptLineMaintenanceRepository
    : IWarehouseReceiptLineMaintenanceRepository
{
    private readonly ErpDbContext _db;

    public WarehouseReceiptLineMaintenanceRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<WarehouseReceiptLineDto?> UpdateDraftLineAsync(
        long receiptId,
        long lineId,
        AddWarehouseReceiptLineRequest request,
        CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;

        if (shouldClose)
            await _db.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            await using var transaction =
                await connection.BeginTransactionAsync(cancellationToken);

            // Always lock the receipt header first. This serializes changes
            // to its lines against other line operations and confirmation.
            var header = await GetLockedHeaderAsync(
                connection, transaction, receiptId, cancellationToken);

            if (header is null || header.Status != "DRAFT")
                return null;

            var existingLine = await GetLockedLineAsync(
                connection, transaction, receiptId, lineId, cancellationToken);

            if (!existingLine)
                return null;

            // Validate active product, selected unit and expiry policy.
            var productIsValid = await ValidateProductAsync(
                connection,
                transaction,
                request.ProductId,
                request.UnitId,
                request.ExpiryDate,
                request.ManufactureDate,
                cancellationToken);

            if (!productIsValid)
                return null;

            decimal purchasePrice;
            decimal discount;

            if (header.PurchaseInvoiceId.HasValue)
            {
                if (!request.PurchaseInvoiceLineId.HasValue)
                    return null;

                var purchaseLine = await GetLockedPurchaseLineAsync(
                    connection,
                    transaction,
                    request.PurchaseInvoiceLineId.Value,
                    cancellationToken);

                if (purchaseLine is null ||
                    purchaseLine.PurchaseInvoiceId != header.PurchaseInvoiceId.Value ||
                    purchaseLine.SupplierId != header.SupplierId ||
                    purchaseLine.WarehouseId != header.WarehouseId ||
                    purchaseLine.ProductId != request.ProductId ||
                    purchaseLine.UnitId != request.UnitId ||
                    purchaseLine.InvoiceStatus == "CANCELLED")
                {
                    return null;
                }

                var alreadyReceived = await GetAlreadyReceivedAsync(
                    connection,
                    transaction,
                    request.PurchaseInvoiceLineId.Value,
                    lineId,
                    cancellationToken);

                var invoiceQuantity =
                    purchaseLine.Quantity + purchaseLine.BonusQuantity;

                if (alreadyReceived + request.Quantity + request.BonusQuantity
                    > invoiceQuantity)
                {
                    return null;
                }

                purchasePrice = purchaseLine.UnitPrice;
                discount = purchaseLine.Discount;
            }
            else
            {
                if (request.PurchaseInvoiceLineId.HasValue ||
                    !request.PurchasePrice.HasValue)
                {
                    return null;
                }

                purchasePrice = request.PurchasePrice.Value;
                discount = request.Discount;

                if (discount > request.Quantity * purchasePrice)
                    return null;
            }

            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;

                command.CommandText = """
                    UPDATE inventory.warehouse_receipt_lines
                    SET
                        product_id = @product_id,
                        unit_id = @unit_id,
                        quantity = @quantity,
                        bonus_quantity = @bonus_quantity,
                        purchase_invoice_line_id = @purchase_invoice_line_id,
                        purchase_price = @purchase_price,
                        discount = @discount,
                        batch_id = NULL,
                        expiry_date = @expiry_date,
                        supplier_lot_number = @supplier_lot_number,
                        manufacture_date = @manufacture_date
                    WHERE receipt_id = @receipt_id
                      AND receipt_line_id = @line_id;
                    """;

                AddParameter(command, "product_id", DbType.Int64, request.ProductId);
                AddParameter(command, "unit_id", DbType.Int64, request.UnitId);
                AddParameter(command, "quantity", DbType.Decimal, request.Quantity);
                AddParameter(command, "bonus_quantity", DbType.Decimal, request.BonusQuantity);

                AddParameter(
                    command,
                    "purchase_invoice_line_id",
                    DbType.Int64,
                    request.PurchaseInvoiceLineId.HasValue
                        ? request.PurchaseInvoiceLineId.Value
                        : DBNull.Value);

                AddParameter(command, "purchase_price", DbType.Decimal, purchasePrice);
                AddParameter(command, "discount", DbType.Decimal, discount);

                AddParameter(
                    command,
                    "expiry_date",
                    DbType.Date,
                    request.ExpiryDate.HasValue
                        ? request.ExpiryDate.Value.ToDateTime(TimeOnly.MinValue)
                        : DBNull.Value);

                AddParameter(
                    command,
                    "supplier_lot_number",
                    DbType.String,
                    string.IsNullOrWhiteSpace(request.SupplierLotNumber)
                        ? DBNull.Value
                        : request.SupplierLotNumber.Trim());

                AddParameter(
                    command,
                    "manufacture_date",
                    DbType.Date,
                    request.ManufactureDate.HasValue
                        ? request.ManufactureDate.Value.ToDateTime(TimeOnly.MinValue)
                        : DBNull.Value);

                AddParameter(command, "receipt_id", DbType.Int64, receiptId);
                AddParameter(command, "line_id", DbType.Int64, lineId);

                var affected = await command.ExecuteNonQueryAsync(cancellationToken);

                if (affected != 1)
                    return null;
            }

            var updatedLine = await GetLineDetailsAsync(
                connection, transaction, receiptId, lineId, cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            return updatedLine;
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    public async Task<bool> DeleteDraftLineAsync(
        long receiptId,
        long lineId,
        CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;

        if (shouldClose)
            await _db.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            await using var transaction =
                await connection.BeginTransactionAsync(cancellationToken);

            var header = await GetLockedHeaderAsync(
                connection, transaction, receiptId, cancellationToken);

            if (header is null || header.Status != "DRAFT")
                return false;

            await using var command = connection.CreateCommand();
            command.Transaction = transaction;

            command.CommandText = """
                DELETE FROM inventory.warehouse_receipt_lines
                WHERE receipt_id = @receipt_id
                  AND receipt_line_id = @line_id
                RETURNING receipt_line_id;
                """;

            AddParameter(command, "receipt_id", DbType.Int64, receiptId);
            AddParameter(command, "line_id", DbType.Int64, lineId);

            var deletedId = await command.ExecuteScalarAsync(cancellationToken);

            if (deletedId is null || deletedId == DBNull.Value)
                return false;

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    private static async Task<ReceiptHeader?> GetLockedHeaderAsync(
        DbConnection connection,
        DbTransaction transaction,
        long receiptId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            SELECT purchase_invoice_id, supplier_id, warehouse_id, status
            FROM inventory.warehouse_receipts
            WHERE receipt_id = @receipt_id
            FOR UPDATE;
            """;

        AddParameter(command, "receipt_id", DbType.Int64, receiptId);

        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken))
            return null;

        return new ReceiptHeader(
            reader.IsDBNull(0) ? null : reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetString(3));
    }

    private static async Task<bool> GetLockedLineAsync(
        DbConnection connection,
        DbTransaction transaction,
        long receiptId,
        long lineId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            SELECT receipt_line_id
            FROM inventory.warehouse_receipt_lines
            WHERE receipt_id = @receipt_id
              AND receipt_line_id = @line_id
            FOR UPDATE;
            """;

        AddParameter(command, "receipt_id", DbType.Int64, receiptId);
        AddParameter(command, "line_id", DbType.Int64, lineId);

        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    private static async Task<bool> ValidateProductAsync(
        DbConnection connection,
        DbTransaction transaction,
        long productId,
        long unitId,
        DateOnly? expiryDate,
        DateOnly? manufactureDate,
        CancellationToken cancellationToken)
    {
        if (manufactureDate.HasValue &&
            expiryDate.HasValue &&
            manufactureDate.Value > expiryDate.Value)
        {
            return false;
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            SELECT
                p.expiry_required,
                (
                    p.base_unit_id = @unit_id
                    OR EXISTS (
                        SELECT 1
                        FROM catalog.product_units pu
                        WHERE pu.product_id = p.product_id
                          AND pu.unit_id = @unit_id
                    )
                ) AS valid_unit
            FROM catalog.products p
            WHERE p.product_id = @product_id
              AND p.is_active = TRUE;
            """;

        AddParameter(command, "product_id", DbType.Int64, productId);
        AddParameter(command, "unit_id", DbType.Int64, unitId);

        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken))
            return false;

        var expiryRequired = reader.GetBoolean(0);
        var validUnit = reader.GetBoolean(1);

        return validUnit && (!expiryRequired || expiryDate.HasValue);
    }

    private static async Task<PurchaseLine?> GetLockedPurchaseLineAsync(
        DbConnection connection,
        DbTransaction transaction,
        long purchaseInvoiceLineId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            SELECT
                pil.purchase_invoice_id,
                pi.supplier_id,
                pi.warehouse_id,
                pi.status,
                pil.product_id,
                pil.unit_id,
                pil.quantity,
                pil.bonus_quantity,
                pil.unit_price,
                pil.discount
            FROM procurement.purchase_invoice_lines pil
            INNER JOIN procurement.purchase_invoices pi
                ON pi.purchase_invoice_id = pil.purchase_invoice_id
            WHERE pil.purchase_invoice_line_id = @line_id
            FOR UPDATE OF pil;
            """;

        AddParameter(command, "line_id", DbType.Int64, purchaseInvoiceLineId);

        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken))
            return null;

        return new PurchaseLine(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetString(3),
            reader.GetInt64(4),
            reader.GetInt64(5),
            reader.GetDecimal(6),
            reader.GetDecimal(7),
            reader.GetDecimal(8),
            reader.GetDecimal(9));
    }

    private static async Task<decimal> GetAlreadyReceivedAsync(
        DbConnection connection,
        DbTransaction transaction,
        long purchaseInvoiceLineId,
        long exceptReceiptLineId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            SELECT COALESCE(SUM(rl.quantity + rl.bonus_quantity), 0)
            FROM inventory.warehouse_receipt_lines rl
            INNER JOIN inventory.warehouse_receipts wr
                ON wr.receipt_id = rl.receipt_id
            WHERE rl.purchase_invoice_line_id = @invoice_line_id
              AND rl.receipt_line_id <> @except_line_id
              AND wr.status IN ('DRAFT', 'CONFIRMED');
            """;

        AddParameter(command, "invoice_line_id", DbType.Int64, purchaseInvoiceLineId);
        AddParameter(command, "except_line_id", DbType.Int64, exceptReceiptLineId);

        return Convert.ToDecimal(
            await command.ExecuteScalarAsync(cancellationToken));
    }

    private static async Task<WarehouseReceiptLineDto?> GetLineDetailsAsync(
        DbConnection connection,
        DbTransaction transaction,
        long receiptId,
        long lineId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            SELECT
                rl.receipt_line_id,
                rl.receipt_id,
                rl.product_id,
                p.product_code,
                p.name AS product_name,
                rl.unit_id,
                u.name AS unit_name,
                rl.quantity,
                rl.bonus_quantity,
                rl.purchase_invoice_line_id,
                rl.purchase_price,
                rl.discount,
                rl.batch_id,
                rl.expiry_date,
                rl.supplier_lot_number,
                rl.manufacture_date
            FROM inventory.warehouse_receipt_lines rl
            INNER JOIN catalog.products p ON p.product_id = rl.product_id
            INNER JOIN catalog.units u ON u.unit_id = rl.unit_id
            WHERE rl.receipt_id = @receipt_id
              AND rl.receipt_line_id = @line_id;
            """;

        AddParameter(command, "receipt_id", DbType.Int64, receiptId);
        AddParameter(command, "line_id", DbType.Int64, lineId);

        await using var reader =
            await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken))
            return null;

        var expiryOrdinal = reader.GetOrdinal("expiry_date");
        var manufactureOrdinal = reader.GetOrdinal("manufacture_date");

        return new WarehouseReceiptLineDto
        {
            ReceiptLineId = reader.GetInt64(reader.GetOrdinal("receipt_line_id")),
            ReceiptId = reader.GetInt64(reader.GetOrdinal("receipt_id")),
            ProductId = reader.GetInt64(reader.GetOrdinal("product_id")),
            ProductCode = reader.GetString(reader.GetOrdinal("product_code")),
            ProductName = reader.GetString(reader.GetOrdinal("product_name")),
            UnitId = reader.GetInt64(reader.GetOrdinal("unit_id")),
            UnitName = reader.GetString(reader.GetOrdinal("unit_name")),
            Quantity = reader.GetDecimal(reader.GetOrdinal("quantity")),
            BonusQuantity = reader.GetDecimal(reader.GetOrdinal("bonus_quantity")),

            PurchaseInvoiceLineId = reader.IsDBNull(
                reader.GetOrdinal("purchase_invoice_line_id"))
                ? null
                : reader.GetInt64(reader.GetOrdinal("purchase_invoice_line_id")),

            PurchasePrice = reader.GetDecimal(reader.GetOrdinal("purchase_price")),
            Discount = reader.GetDecimal(reader.GetOrdinal("discount")),

            BatchId = reader.IsDBNull(reader.GetOrdinal("batch_id"))
                ? null
                : reader.GetInt64(reader.GetOrdinal("batch_id")),

            ExpiryDate = reader.IsDBNull(expiryOrdinal)
                ? null
                : DateOnly.FromDateTime(reader.GetDateTime(expiryOrdinal)),

            SupplierLotNumber = reader.IsDBNull(
                reader.GetOrdinal("supplier_lot_number"))
                ? null
                : reader.GetString(reader.GetOrdinal("supplier_lot_number")),

            ManufactureDate = reader.IsDBNull(manufactureOrdinal)
                ? null
                : DateOnly.FromDateTime(reader.GetDateTime(manufactureOrdinal))
        };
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

    private sealed record ReceiptHeader(
        long? PurchaseInvoiceId,
        long SupplierId,
        long WarehouseId,
        string Status);

    private sealed record PurchaseLine(
        long PurchaseInvoiceId,
        long SupplierId,
        long WarehouseId,
        string InvoiceStatus,
        long ProductId,
        long UnitId,
        decimal Quantity,
        decimal BonusQuantity,
        decimal UnitPrice,
        decimal Discount);
}
