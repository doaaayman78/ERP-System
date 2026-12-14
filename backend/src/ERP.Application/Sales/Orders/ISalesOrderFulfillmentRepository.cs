using System.Threading;
using System.Threading.Tasks;

namespace ERP.Application.Sales.Orders;

public interface ISalesOrderFulfillmentRepository
{
    Task<bool> FulfillAsync(
        long salesOrderId,
        FulfillSalesOrderRequest request,
        CancellationToken cancellationToken);
}
