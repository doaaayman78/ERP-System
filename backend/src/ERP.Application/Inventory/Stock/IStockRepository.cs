namespace ERP.Application.Inventory.Stock;

public interface IStockRepository
{
    Task<IReadOnlyList<StockBalanceDto>> GetBalancesAsync(
        long? warehouseId,
        long? productId,
        int limit,
        int offset,
        CancellationToken cancellationToken);
}
