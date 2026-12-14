using System.Data;
using System.Data.Common;
using ERP.Application.Sales.Orders;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Sales.Orders;

public sealed class SalesOrderRepository : ISalesOrderRepository
{
    private readonly ErpDbContext _db;

    public SalesOrderRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<SalesOrderDto?> CreateDraftAsync(
        CreateSalesOrderRequest request,
        string orderNumber,
        CancellationToken cancellationToken)
    {
        if (request.SaleType is not ("RETAIL" or "WHOLESALE"))
            return null;

        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;

        if (shouldClose)
            await _db.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            long orderId;

            await using (var transaction =
                await connection.BeginTransactionAsync(cancellationToken))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;

                command.CommandText = """
                    INSERT INTO sales.sales_orders (
                        order_number,
                        customer_id,
                        warehouse_id,
                        sale_type,
                        status,
                        created_by
                    )
                    SELECT
                        @order_number,
                        @customer_id,
                        @warehouse_id,
                        @sale_type,
                        'DRAFT',
                        @created_by
                    WHERE
                        EXISTS (
                            SELECT 1
                            FROM party.business_entities e
                            JOIN party.entity_roles er
                                ON er.entity_id = e.entity_id
                            JOIN party.customer_profiles cp
                                ON cp.entity_id = e.entity_id
                            WHERE e.entity_id = @customer_id
                              AND er.role_code = 'CUSTOMER'
                              AND e.status = 'ACTIVE'
                              AND cp.status = 'ACTIVE'
                        )
                        AND EXISTS (
                            SELECT 1
                            FROM inventory.warehouses w
                            WHERE w.warehouse_id = @warehouse_id
                              AND w.is_active = TRUE
                        )
                        AND EXISTS (
                            SELECT 1
                            FROM identity.users u
                            WHERE u.user_id = @created_by
                              AND u.status = 'ACTIVE'
                              AND u.is_active = TRUE
                        )
                    RETURNING sales_order_id;
                    """;

                AddParameter(command, "order_number", DbType.String, orderNumber);
                AddParameter(command, "customer_id", DbType.Int64, request.CustomerId);
                AddParameter(command, "warehouse_id", DbType.Int64, request.WarehouseId);
                AddParameter(command, "sale_type", DbType.String, request.SaleType);
                AddParameter(command, "created_by", DbType.Int64, request.CreatedBy);

                var result = await command.ExecuteScalarAsync(cancellationToken);

                if (result is not long id)
                    return null;

                orderId = id;

                await transaction.CommitAsync(cancellationToken);
            }

            return await GetByIdAsync(orderId, cancellationToken);
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    public async Task<SalesOrderDto?> GetByIdAsync(
        long salesOrderId,
        CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;

        if (shouldClose)
            await _db.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            long orderId;
            long customerId;
            long warehouseId;
            long createdBy;
            string orderNumber;
            string customerName;
            string warehouseName;
            string saleType;
            string status;
            DateTime orderDate;
            DateTime createdAt;
            decimal subtotal;
            decimal discount;
            decimal total;

            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT
                        so.sales_order_id,
                        so.order_number,
                        so.customer_id,
                        COALESCE(e.display_name, e.name) AS customer_name,
                        so.warehouse_id,
                        w.name AS warehouse_name,
                        so.order_date,
                        so.sale_type,
                        so.status,
                        so.subtotal,
                        so.discount,
                        so.total,
                        so.created_by,
                        so.created_at
                    FROM sales.sales_orders so
                    JOIN party.business_entities e
                        ON e.entity_id = so.customer_id
                    JOIN inventory.warehouses w
                        ON w.warehouse_id = so.warehouse_id
                    WHERE so.sales_order_id = @sales_order_id;
                    """;

                AddParameter(command, "sales_order_id",
                    DbType.Int64, salesOrderId);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                    return null;

                orderId = reader.GetInt64(reader.GetOrdinal("sales_order_id"));
                orderNumber = reader.GetString(reader.GetOrdinal("order_number"));
                customerId = reader.GetInt64(reader.GetOrdinal("customer_id"));
                customerName = reader.GetString(reader.GetOrdinal("customer_name"));
                warehouseId = reader.GetInt64(reader.GetOrdinal("warehouse_id"));
                warehouseName = reader.GetString(reader.GetOrdinal("warehouse_name"));
                orderDate = reader.GetDateTime(reader.GetOrdinal("order_date"));
                saleType = reader.GetString(reader.GetOrdinal("sale_type"));
                status = reader.GetString(reader.GetOrdinal("status"));
                subtotal = reader.GetDecimal(reader.GetOrdinal("subtotal"));
                discount = reader.GetDecimal(reader.GetOrdinal("discount"));
                total = reader.GetDecimal(reader.GetOrdinal("total"));
                createdBy = reader.GetInt64(reader.GetOrdinal("created_by"));
                createdAt = reader.GetDateTime(reader.GetOrdinal("created_at"));
            }

            var lines = new List<SalesOrderLineDto>();

            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT
                        sl.sales_order_line_id,
                        sl.product_id,
                        p.product_code,
                        p.name AS product_name,
                        sl.unit_id,
                        u.code AS unit_code,
                        sl.requested_quantity,
                        sl.reserved_quantity,
                        sl.fulfilled_quantity,
                        sl.backordered_quantity,
                        sl.unit_price,
                        sl.discount,
                        GREATEST(
                            sl.requested_quantity * sl.unit_price - sl.discount,
                            0
                        ) AS line_total
                    FROM sales.sales_order_lines sl
                    JOIN catalog.products p
                        ON p.product_id = sl.product_id
                    JOIN catalog.units u
                        ON u.unit_id = sl.unit_id
                    WHERE sl.sales_order_id = @sales_order_id
                    ORDER BY sl.sales_order_line_id;
                    """;

                AddParameter(command, "sales_order_id",
                    DbType.Int64, salesOrderId);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    lines.Add(new SalesOrderLineDto(
                        reader.GetInt64(reader.GetOrdinal("sales_order_line_id")),
                        reader.GetInt64(reader.GetOrdinal("product_id")),
                        reader.GetString(reader.GetOrdinal("product_code")),
                        reader.GetString(reader.GetOrdinal("product_name")),
                        reader.GetInt64(reader.GetOrdinal("unit_id")),
                        reader.GetString(reader.GetOrdinal("unit_code")),
                        reader.GetDecimal(reader.GetOrdinal("requested_quantity")),
                        reader.GetDecimal(reader.GetOrdinal("reserved_quantity")),
                        reader.GetDecimal(reader.GetOrdinal("fulfilled_quantity")),
                        reader.GetDecimal(reader.GetOrdinal("backordered_quantity")),
                        reader.GetDecimal(reader.GetOrdinal("unit_price")),
                        reader.GetDecimal(reader.GetOrdinal("discount")),
                        reader.GetDecimal(reader.GetOrdinal("line_total"))
                    ));
                }
            }

            return new SalesOrderDto(
                orderId,
                orderNumber,
                customerId,
                customerName,
                warehouseId,
                warehouseName,
                orderDate,
                saleType,
                status,
                subtotal,
                discount,
                total,
                createdBy,
                createdAt,
                lines);
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
        }
    }

    public async Task<SalesOrderLineDto?> AddDraftLineAsync(
        long salesOrderId,
        AddSalesOrderLineRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Quantity <= 0)
            return null;

        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;

        if (shouldClose)
            await _db.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            long customerId;
            string saleType;
            long lineId;

            await using (var transaction =
                await connection.BeginTransactionAsync(cancellationToken))
            {
                // Lock the draft order to prevent concurrent line modifications.
                await using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;

                    command.CommandText = """
                        SELECT customer_id, sale_type
                        FROM sales.sales_orders
                        WHERE sales_order_id = @sales_order_id
                          AND status = 'DRAFT'
                        FOR UPDATE;
                        """;

                    AddParameter(command, "sales_order_id",
                        DbType.Int64, salesOrderId);

                    await using var reader =
                        await command.ExecuteReaderAsync(cancellationToken);

                    if (!await reader.ReadAsync(cancellationToken))
                        return null;

                    customerId = reader.GetInt64(0);
                    saleType = reader.GetString(1);
                }

                // Customer-specific price takes priority over the default list.
                // The requested unit is resolved through product_units.
                await using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;

                    command.CommandText = """
                        SELECT price
                        FROM (
                            SELECT
                                1 AS source_priority,
                                o.price,
                                o.effective_from
                            FROM pricing.customer_product_price_overrides o
                            JOIN catalog.product_units pu
                                ON pu.product_unit_id = o.product_unit_id
                            JOIN catalog.products p
                                ON p.product_id = pu.product_id
                            WHERE o.customer_id = @customer_id
                              AND o.product_id = @product_id
                              AND pu.unit_id = @unit_id
                              AND o.price_kind = @sale_type
                              AND o.effective_from <= now()
                              AND (
                                  o.effective_to IS NULL
                                  OR o.effective_to > now()
                              )
                              AND p.is_active = TRUE

                            UNION ALL

                            SELECT
                                2 AS source_priority,
                                pp.price,
                                pp.effective_from
                            FROM pricing.product_prices pp
                            JOIN pricing.price_lists pl
                                ON pl.price_list_id = pp.price_list_id
                            JOIN catalog.product_units pu
                                ON pu.product_unit_id = pp.product_unit_id
                            JOIN catalog.products p
                                ON p.product_id = pp.product_id
                            WHERE pp.product_id = @product_id
                              AND pu.unit_id = @unit_id
                              AND pl.code = @sale_type
                              AND pl.price_kind = 'SELLING'
                              AND pl.currency_code = 'EGP'
                              AND pl.is_active = TRUE
                              AND pp.effective_from <= now()
                              AND (
                                  pp.effective_to IS NULL
                                  OR pp.effective_to > now()
                              )
                              AND p.is_active = TRUE
                        ) AS candidates
                        ORDER BY source_priority, effective_from DESC
                        LIMIT 1;
                        """;

                    AddParameter(command, "customer_id",
                        DbType.Int64, customerId);
                    AddParameter(command, "product_id",
                        DbType.Int64, request.ProductId);
                    AddParameter(command, "unit_id",
                        DbType.Int64, request.UnitId);
                    AddParameter(command, "sale_type",
                        DbType.String, saleType);

                    var result =
                        await command.ExecuteScalarAsync(cancellationToken);

                    if (result is not decimal unitPrice)
                        return null;

                    await using var insertCommand = connection.CreateCommand();
                    insertCommand.Transaction = transaction;

                    insertCommand.CommandText = """
                        INSERT INTO sales.sales_order_lines (
                            sales_order_id,
                            product_id,
                            unit_id,
                            requested_quantity,
                            unit_price
                        )
                        VALUES (
                            @sales_order_id,
                            @product_id,
                            @unit_id,
                            @quantity,
                            @unit_price
                        )
                        RETURNING sales_order_line_id;
                        """;

                    AddParameter(insertCommand, "sales_order_id",
                        DbType.Int64, salesOrderId);
                    AddParameter(insertCommand, "product_id",
                        DbType.Int64, request.ProductId);
                    AddParameter(insertCommand, "unit_id",
                        DbType.Int64, request.UnitId);
                    AddParameter(insertCommand, "quantity",
                        DbType.Decimal, request.Quantity);
                    AddParameter(insertCommand, "unit_price",
                        DbType.Decimal, unitPrice);

                    var insertedId =
                        await insertCommand.ExecuteScalarAsync(cancellationToken);

                    if (insertedId is not long id)
                        throw new InvalidOperationException(
                            "The sales order line was not created.");

                    lineId = id;
                }

                // Recalculate header totals from saved line prices.
                await using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;

                    command.CommandText = """
                        UPDATE sales.sales_orders so
                        SET
                            subtotal = totals.subtotal,
                            total = GREATEST(totals.subtotal - so.discount, 0),
                            updated_at = now(),
                            version = version + 1
                        FROM (
                            SELECT
                                COALESCE(
                                    SUM(requested_quantity * unit_price),
                                    0
                                )::numeric(19,4) AS subtotal
                            FROM sales.sales_order_lines
                            WHERE sales_order_id = @sales_order_id
                        ) AS totals
                        WHERE so.sales_order_id = @sales_order_id
                          AND so.status = 'DRAFT';
                        """;

                    AddParameter(command, "sales_order_id",
                        DbType.Int64, salesOrderId);

                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
            }

            var order = await GetByIdAsync(
                salesOrderId, cancellationToken);

            return order?.Lines.FirstOrDefault(
                line => line.SalesOrderLineId == lineId);
        }
        finally
        {
            if (shouldClose)
                await _db.Database.CloseConnectionAsync();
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
