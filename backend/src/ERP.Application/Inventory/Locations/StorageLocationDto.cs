namespace ERP.Application.Inventory.Locations;

public sealed record StorageLocationDto
{
    public long LocationId { get; init; }
    public long WarehouseId { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsActive { get; init; }
}
