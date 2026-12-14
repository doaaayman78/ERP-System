using System.Data;
using System.Data.Common;
using ERP.Application.Inventory.Receipts;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Inventory.Receipts;

public sealed class WarehouseReceiptRepository : IWarehouseReceiptRepository
{
    private readonly ErpDbContext _db;

    public WarehouseReceiptRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<WarehouseReceiptDto>> GetAllAsync(
        long? warehouseId,
        string? status,
        int limit,
        int offset,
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
                    receipt_id,
                    receipt_number,
                    purchase_invoice_id,
                    supplier_id,
                    warehouse_id,
                    location_id,
                    received_by,
                    confirmed_by,
                    received_at,
                    status,
                    created_at,
                    updated_at
                FROM inventory.warehouse_receipts
                WHERE (@warehouse_id IS NULL OR warehouse_id = @warehouse_id)
                  AND (@status IS NULL OR status = @status)
                ORDER BY created_at DESC, receipt_id DESC
                LIMIT @limit OFFSET @offset;
                """;

            AddParameter(command, "warehouse_id", DbType.Int64,
                warehouseId.HasValue ? warehouseId.Value : DBNull.Value);

            AddParameter(command, "status", DbType.String,
                status is null ? DBNull.Value : status);

            AddParameter(command, "limit", DbType.Int32, limit);
            AddParameter(command, "offset", DbType.Int32, offset);

            var receipts = new List<WarehouseReceiptDto>();

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
                receipts.Add(MapReceipt(reader));

            return receipts;
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    public async Task<WarehouseReceiptDto?> GetByIdAsync(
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
                    receipt_id,
                    receipt_number,
                    purchase_invoice_id,
                    supplier_id,
                    warehouse_id,
                    location_id,
                    received_by,
                    confirmed_by,
                    received_at,
                    status,
                    created_at,
                    updated_at
                FROM inventory.warehouse_receipts
                WHERE receipt_id = @receipt_id;
                """;

            AddParameter(command, "receipt_id", DbType.Int64, receiptId);

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            if (!await reader.ReadAsync(cancellationToken))
                return null;

            return MapReceipt(reader);
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    public async Task<WarehouseReceiptDto?> CreateDraftAsync(
        CreateWarehouseReceiptRequest request,
        string receiptNumber,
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
                INSERT INTO inventory.warehouse_receipts (
                    receipt_number,
                    purchase_invoice_id,
                    supplier_id,
                    warehouse_id,
                    location_id,
                    received_by
                )
                SELECT
                    @receipt_number,
                    @purchase_invoice_id,
                    @supplier_id,
                    @warehouse_id,
                    @location_id,
                    @received_by
                WHERE
                    EXISTS (
                        SELECT 1
                        FROM party.business_entities e
                        JOIN party.entity_roles r
                          ON r.entity_id = e.entity_id
                        WHERE e.entity_id = @supplier_id
                          AND e.status = 'ACTIVE'
                          AND r.role_code = 'SUPPLIER'
                    )
                    AND EXISTS (
                        SELECT 1
                        FROM inventory.warehouses w
                        JOIN inventory.storage_locations l
                          ON l.warehouse_id = w.warehouse_id
                        WHERE w.warehouse_id = @warehouse_id
                          AND w.is_active = TRUE
                          AND l.location_id = @location_id
                          AND l.is_active = TRUE
                    )
                    AND (
                        @purchase_invoice_id IS NULL
                        OR EXISTS (
                            SELECT 1
                            FROM procurement.purchase_invoices pi
                            WHERE pi.purchase_invoice_id = @purchase_invoice_id
                              AND pi.supplier_id = @supplier_id
                              AND pi.warehouse_id = @warehouse_id
                              AND pi.status <> 'CANCELLED'
                        )
                    )
                RETURNING
                    receipt_id,
                    receipt_number,
                    purchase_invoice_id,
                    supplier_id,
                    warehouse_id,
                    location_id,
                    received_by,
                    confirmed_by,
                    received_at,
                    status,
                    created_at,
                    updated_at;
                """;

            AddParameter(command, "receipt_number", DbType.String, receiptNumber);

            AddParameter(command, "purchase_invoice_id", DbType.Int64,
                request.PurchaseInvoiceId.HasValue
                    ? request.PurchaseInvoiceId.Value
                    : DBNull.Value);

            AddParameter(command, "supplier_id", DbType.Int64, request.SupplierId);
            AddParameter(command, "warehouse_id", DbType.Int64, request.WarehouseId);
            AddParameter(command, "location_id", DbType.Int64, request.LocationId);
            AddParameter(command, "received_by", DbType.Int64, request.ReceivedBy);

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            if (!await reader.ReadAsync(cancellationToken))
                return null;

            return MapReceipt(reader);
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    private static WarehouseReceiptDto MapReceipt(DbDataReader reader)
    {
        return new WarehouseReceiptDto
        {
            ReceiptId = reader.GetInt64(reader.GetOrdinal("receipt_id")),
            ReceiptNumber = reader.GetString(reader.GetOrdinal("receipt_number")),

            PurchaseInvoiceId = reader.IsDBNull(
                reader.GetOrdinal("purchase_invoice_id"))
                    ? null
                    : reader.GetInt64(reader.GetOrdinal("purchase_invoice_id")),

            SupplierId = reader.GetInt64(reader.GetOrdinal("supplier_id")),
            WarehouseId = reader.GetInt64(reader.GetOrdinal("warehouse_id")),
            LocationId = reader.GetInt64(reader.GetOrdinal("location_id")),
            ReceivedBy = reader.GetInt64(reader.GetOrdinal("received_by")),

            ConfirmedBy = reader.IsDBNull(reader.GetOrdinal("confirmed_by"))
                ? null
                : reader.GetInt64(reader.GetOrdinal("confirmed_by")),

            ReceivedAt = reader.GetDateTime(reader.GetOrdinal("received_at")),
            Status = reader.GetString(reader.GetOrdinal("status")),
            CreatedAt = reader.GetDateTime(reader.GetOrdinal("created_at")),
            UpdatedAt = reader.GetDateTime(reader.GetOrdinal("updated_at"))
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
}
