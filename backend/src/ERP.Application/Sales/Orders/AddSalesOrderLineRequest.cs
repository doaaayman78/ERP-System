namespace ERP.Application.Sales.Orders;

public sealed record AddSalesOrderLineRequest(
    long ProductId,
    long UnitId,
    decimal Quantity);
