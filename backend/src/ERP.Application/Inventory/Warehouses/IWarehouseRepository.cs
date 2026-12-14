namespace ERP.Application.Inventory.Warehouses;

public interface IWarehouseRepository
{
    Task<IReadOnlyList<WarehouseDto>> GetAllAsync(
        bool includeInactive,
        CancellationToken cancellationToken);
}
