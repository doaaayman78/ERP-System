namespace ERP.Application.Sales.Orders;

public interface ISalesOrderRepository
{
    Task<SalesOrderDto?> CreateDraftAsync(
        CreateSalesOrderRequest request,
        string orderNumber,
        CancellationToken cancellationToken);

    Task<SalesOrderDto?> GetByIdAsync(
        long salesOrderId,
        CancellationToken cancellationToken);

    Task<SalesOrderLineDto?> AddDraftLineAsync(
        long salesOrderId,
        AddSalesOrderLineRequest request,
        CancellationToken cancellationToken);
}
