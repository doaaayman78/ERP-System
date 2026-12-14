namespace ERP.Application.Sales.Orders;

public sealed record BackorderAllocationRequest(
    long WarehouseId,
    long AllocatedBy,
    long? ProductId = null);
