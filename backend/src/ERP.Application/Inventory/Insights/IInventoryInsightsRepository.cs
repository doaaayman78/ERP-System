namespace ERP.Application.Inventory.Insights;

public interface IInventoryInsightsRepository
{
    Task<IReadOnlyList<StockMovementDto>> GetMovementsAsync(long? warehouseId, long? productId, string? movementType, DateTimeOffset? from, DateTimeOffset? to, int limit, int offset, CancellationToken cancellationToken);
    Task<IReadOnlyList<InventoryMwaDto>> GetMwaAsync(long? warehouseId, long? productId, int limit, int offset, CancellationToken cancellationToken);
    Task<IReadOnlyList<InventoryMwaLedgerEntryDto>> GetMwaLedgerAsync(long? warehouseId, long? productId, int limit, int offset, CancellationToken cancellationToken);
    Task<IReadOnlyList<WarehouseInventoryValueDto>> GetTotalInventoryValueAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<InventoryExpiryAlertDto>> GetExpiryAlertsAsync(long? warehouseId, long? productId, int withinDays, int limit, int offset, CancellationToken cancellationToken);
}
