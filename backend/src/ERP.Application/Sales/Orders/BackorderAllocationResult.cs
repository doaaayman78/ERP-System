namespace ERP.Application.Sales.Orders;

public sealed record BackorderAllocationResult(
    int OrdersUpdated,
    int LinesAllocated,
    int ReservationLinesCreated);
