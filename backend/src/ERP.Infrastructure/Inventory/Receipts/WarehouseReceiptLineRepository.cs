using System.Data;
using System.Data.Common;
using ERP.Application.Inventory.Receipts;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Inventory.Receipts;

public sealed class WarehouseReceiptLineRepository
    : IWarehouseReceiptLineRepository
{
    private readonly ErpDbContext _db;

    public WarehouseReceiptLineRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<WarehouseReceiptLineDto>> GetByReceiptIdAsync(
        long receiptId,
        CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;

        if (shouldClose)
            await _db.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            await using var command = connection.CreateCommand();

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
                INNER JOIN catalog.products p
                    ON p.product_id = rl.product_id
                INNER JOIN catalog.units u
                    ON u.unit_id = rl.unit_id
                WHERE rl.receipt_id = @receipt_id
                ORDER BY rl.receipt_line_id;
                """;

            AddParameter(command, "receipt_id", DbType.Int64, receiptId);

            var lines = new List<WarehouseReceiptLineDto>();

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
                lines.Add(MapLine(reader));

            return lines;
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    public async Task<WarehouseReceiptLineDto?> AddDraftLineAsync(
        long receiptId,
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

            // 1. Lock and validate the receipt header.
            long? headerInvoiceId;
            long headerSupplierId;
            long headerWarehouseId;
            string headerStatus;

            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;

                command.CommandText = """
                    SELECT
                        purchase_invoice_id,
                        supplier_id,
                        warehouse_id,
                        status
                    FROM inventory.warehouse_receipts
                    WHERE receipt_id = @receipt_id
                    FOR UPDATE;
                    """;

                AddParameter(command, "receipt_id", DbType.Int64, receiptId);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                    return null;

                headerInvoiceId = reader.IsDBNull(0)
                    ? null
                    : reader.GetInt64(0);

                headerSupplierId = reader.GetInt64(1);
                headerWarehouseId = reader.GetInt64(2);
                headerStatus = reader.GetString(3);
            }

            if (headerStatus != "DRAFT")
                return null;

            // 2. Validate that the product is active and the unit belongs to it.
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;

                command.CommandText = """
                    SELECT EXISTS (
                        SELECT 1
                        FROM catalog.products p
                        WHERE p.product_id = @product_id
                          AND p.is_active = TRUE
                          AND (
                              p.base_unit_id = @unit_id
                              OR EXISTS (
                                  SELECT 1
                                  FROM catalog.product_units pu
                                  WHERE pu.product_id = p.product_id
                                    AND pu.unit_id = @unit_id
                              )
                          )
                    );
                    """;

                AddParameter(command, "product_id", DbType.Int64, request.ProductId);
                AddParameter(command, "unit_id", DbType.Int64, request.UnitId);

                var valid = Convert.ToBoolean(
                    await command.ExecuteScalarAsync(cancellationToken));

                if (!valid)
                    return null;
            }

            decimal purchasePrice;
            decimal discount;

            // 3. If linked to a purchase invoice, use the invoice line as
            //    the source of truth for product, unit, quantity and price.
            if (headerInvoiceId.HasValue)
            {
                if (!request.PurchaseInvoiceLineId.HasValue)
                    return null;

                PurchaseLine? purchaseLine;

                await using (var command = connection.CreateCommand())
                {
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

                    AddParameter(
                        command,
                        "line_id",
                        DbType.Int64,
                        request.PurchaseInvoiceLineId.Value);

                    await using var reader =
                        await command.ExecuteReaderAsync(cancellationToken);

                    if (!await reader.ReadAsync(cancellationToken))
                        return null;

                    purchaseLine = new PurchaseLine(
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

                if (purchaseLine.PurchaseInvoiceId != headerInvoiceId.Value ||
                    purchaseLine.SupplierId != headerSupplierId ||
                    purchaseLine.WarehouseId != headerWarehouseId ||
                    purchaseLine.ProductId != request.ProductId ||
                    purchaseLine.UnitId != request.UnitId ||
                    purchaseLine.InvoiceStatus == "CANCELLED")
                {
                    return null;
                }

                // Count quantities already assigned to non-cancelled receipts.
                // Draft receipts count too, preventing concurrent over-allocation.
                decimal alreadyReceived;

                await using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;

                    command.CommandText = """
                        SELECT COALESCE(
                            SUM(rl.quantity + rl.bonus_quantity), 0
                        )
                        FROM inventory.warehouse_receipt_lines rl
                        INNER JOIN inventory.warehouse_receipts wr
                            ON wr.receipt_id = rl.receipt_id
                        WHERE rl.purchase_invoice_line_id = @line_id
                          AND wr.status IN ('DRAFT', 'CONFIRMED');
                        """;

                    AddParameter(
                        command,
                        "line_id",
                        DbType.Int64,
                        request.PurchaseInvoiceLineId.Value);

                    alreadyReceived = Convert.ToDecimal(
                        await command.ExecuteScalarAsync(cancellationToken));
                }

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
                // 4. No purchase invoice: manual cost is required.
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

            // 5. Insert the line. Batch creation and stock updates are deferred
            //    until receipt confirmation.
            await using var insertCommand = connection.CreateCommand();
            insertCommand.Transaction = transaction;

            insertCommand.CommandText = """
                INSERT INTO inventory.warehouse_receipt_lines (
                    receipt_id,
                    product_id,
                    unit_id,
                    quantity,
                    bonus_quantity,
                    purchase_invoice_line_id,
                    expiry_date,
                    purchase_price,
                    discount,
                    supplier_lot_number,
                    manufacture_date
                )
                VALUES (
                    @receipt_id,
                    @product_id,
                    @unit_id,
                    @quantity,
                    @bonus_quantity,
                    @purchase_invoice_line_id,
                    @expiry_date,
                    @purchase_price,
                    @discount,
                    @supplier_lot_number,
                    @manufacture_date
                )
                RETURNING
                    receipt_line_id,
                    receipt_id,
                    product_id,
                    unit_id,
                    quantity,
                    bonus_quantity,
                    purchase_invoice_line_id,
                    purchase_price,
                    discount,
                    batch_id,
                    expiry_date,
                    supplier_lot_number,
                    manufacture_date;
                """;

            AddParameter(insertCommand, "receipt_id", DbType.Int64, receiptId);
            AddParameter(insertCommand, "product_id", DbType.Int64, request.ProductId);
            AddParameter(insertCommand, "unit_id", DbType.Int64, request.UnitId);
            AddParameter(insertCommand, "quantity", DbType.Decimal, request.Quantity);
            AddParameter(insertCommand, "bonus_quantity", DbType.Decimal, request.BonusQuantity);

            AddParameter(
                insertCommand,
                "purchase_invoice_line_id",
                DbType.Int64,
                request.PurchaseInvoiceLineId.HasValue
                    ? request.PurchaseInvoiceLineId.Value
                    : DBNull.Value);

            AddParameter(
                insertCommand,
                "expiry_date",
                DbType.Date,
                request.ExpiryDate.HasValue
                    ? request.ExpiryDate.Value.ToDateTime(TimeOnly.MinValue)
                    : DBNull.Value);

            AddParameter(
                insertCommand, "purchase_price", DbType.Decimal, purchasePrice);

            AddParameter(
                insertCommand, "discount", DbType.Decimal, discount);

            AddParameter(
                insertCommand,
                "supplier_lot_number",
                DbType.String,
                string.IsNullOrWhiteSpace(request.SupplierLotNumber)
                    ? DBNull.Value
                    : request.SupplierLotNumber.Trim());

            AddParameter(
                insertCommand,
                "manufacture_date",
                DbType.Date,
                request.ManufactureDate.HasValue
                    ? request.ManufactureDate.Value.ToDateTime(TimeOnly.MinValue)
                    : DBNull.Value);

            WarehouseReceiptLineDto result;

            await using (var reader =
                await insertCommand.ExecuteReaderAsync(cancellationToken))
            {
                if (!await reader.ReadAsync(cancellationToken))
                    return null;

                result = new WarehouseReceiptLineDto
                {
                    ReceiptLineId = reader.GetInt64(0),
                    ReceiptId = reader.GetInt64(1),
                    ProductId = reader.GetInt64(2),
                    UnitId = reader.GetInt64(3),
                    Quantity = reader.GetDecimal(4),
                    BonusQuantity = reader.GetDecimal(5),

                    PurchaseInvoiceLineId = reader.IsDBNull(6)
                        ? null
                        : reader.GetInt64(6),

                    PurchasePrice = reader.GetDecimal(7),
                    Discount = reader.GetDecimal(8),

                    BatchId = reader.IsDBNull(9)
                        ? null
                        : reader.GetInt64(9),

                    ExpiryDate = reader.IsDBNull(10)
                        ? null
                        : DateOnly.FromDateTime(reader.GetDateTime(10)),

                    SupplierLotNumber = reader.IsDBNull(11)
                        ? null
                        : reader.GetString(11),

                    ManufactureDate = reader.IsDBNull(12)
                        ? null
                        : DateOnly.FromDateTime(reader.GetDateTime(12))
                };
            }

            await transaction.CommitAsync(cancellationToken);

            return result;
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    private static WarehouseReceiptLineDto MapLine(DbDataReader reader)
    {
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
