using System.Threading;
using System.Threading.Tasks;

namespace ERP.Application.Sales.Orders;

public interface ISalesOrderCancellationRepository
{
    Task<bool> CancelAsync(
        long salesOrderId,
        CancelSalesOrderRequest request,
        CancellationToken cancellationToken);
}

