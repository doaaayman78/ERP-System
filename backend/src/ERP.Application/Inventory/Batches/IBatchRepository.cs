namespace ERP.Application.Inventory.Batches;

public interface IBatchRepository
{
    Task<IReadOnlyList<BatchStockDto>> GetBatchStockAsync(
        long? warehouseId,
        long? productId,
        string expiryStatus,
        int expiryWithinDays,
        int limit,
        int offset,
        CancellationToken cancellationToken);
}
