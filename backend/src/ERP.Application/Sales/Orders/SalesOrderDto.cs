namespace ERP.Application.Sales.Orders;

public sealed record SalesOrderDto(
    long SalesOrderId,
    string OrderNumber,
    long CustomerId,
    string CustomerName,
    long WarehouseId,
    string WarehouseName,
    DateTime OrderDate,
    string SaleType,
    string Status,
    decimal Subtotal,
    decimal Discount,
    decimal Total,
    long CreatedBy,
    DateTime CreatedAt,
    IReadOnlyList<SalesOrderLineDto> Lines);
