namespace ERP.Application.Inventory.Batches;

public sealed record BatchStockDto
{
    public long? BatchId { get; init; }
    public string? BatchNumber { get; init; }

    public long ProductId { get; init; }
    public string ProductCode { get; init; } = string.Empty;
    public string ProductName { get; init; } = string.Empty;

    public long UnitId { get; init; }
    public string UnitCode { get; init; } = string.Empty;
    public string UnitName { get; init; } = string.Empty;

    public long WarehouseId { get; init; }
    public string WarehouseName { get; init; } = string.Empty;

    public long LocationId { get; init; }
    public string LocationName { get; init; } = string.Empty;

    public DateTime? ExpiryDate { get; init; }
    public int? DaysUntilExpiry { get; init; }
    public string ExpiryStatus { get; init; } = string.Empty;

    public decimal QuantityOnHand { get; init; }
    public decimal QuantityReserved { get; init; }
    public decimal QuantityAvailable { get; init; }
}
