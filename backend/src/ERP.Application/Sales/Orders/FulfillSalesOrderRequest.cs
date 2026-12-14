using System.Collections.Generic;

namespace ERP.Application.Sales.Orders;

public sealed record FulfillSalesOrderRequest(
    long FulfilledBy,
    IReadOnlyList<FulfillSalesOrderLineRequest> Lines);

public sealed record FulfillSalesOrderLineRequest(
    long SalesOrderLineId,
    decimal Quantity);
