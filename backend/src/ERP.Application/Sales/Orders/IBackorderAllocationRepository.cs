using System.Threading;
using System.Threading.Tasks;

namespace ERP.Application.Sales.Orders;

public interface IBackorderAllocationRepository
{
    Task<BackorderAllocationResult> AllocateForWarehouseAsync(
        long warehouseId,
        long allocatedBy,
        long? productId,
        CancellationToken cancellationToken);
}
