namespace ERP.Application.Inventory.Locations;

public interface IStorageLocationRepository
{
    Task<IReadOnlyList<StorageLocationDto>> GetByWarehouseIdAsync(
        long warehouseId,
        bool includeInactive,
        CancellationToken cancellationToken);
}
