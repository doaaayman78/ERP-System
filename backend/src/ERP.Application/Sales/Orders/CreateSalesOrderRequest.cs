namespace ERP.Application.Sales.Orders;

public sealed record CreateSalesOrderRequest(
    long CustomerId,
    long WarehouseId,
    string SaleType,
    long CreatedBy);
