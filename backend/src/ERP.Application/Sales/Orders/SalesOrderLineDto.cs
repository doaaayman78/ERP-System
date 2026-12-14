namespace ERP.Application.Sales.Orders;

public sealed record SalesOrderLineDto(
    long SalesOrderLineId,
    long ProductId,
    string ProductCode,
    string ProductName,
    long UnitId,
    string UnitCode,
    decimal RequestedQuantity,
    decimal ReservedQuantity,
    decimal FulfilledQuantity,
    decimal BackorderedQuantity,
    decimal UnitPrice,
    decimal Discount,
    decimal LineTotal);
