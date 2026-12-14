namespace ERP.Application.Inventory.Warehouses;

public sealed record WarehouseDto
{
    public long WarehouseId { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Address { get; init; }
    public long? ManagerUserId { get; init; }
    public bool IsActive { get; init; }
    public DateTime CreatedAt { get; init; }
}
