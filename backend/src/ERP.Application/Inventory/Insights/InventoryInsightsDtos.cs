namespace ERP.Application.Inventory.Insights;

public sealed record StockMovementDto
{
    public long MovementId { get; init; }
    public long ProductId { get; init; }
    public string ProductCode { get; init; } = "";
    public string ProductName { get; init; } = "";
    public long UnitId { get; init; }
    public string UnitCode { get; init; } = "";
    public string UnitName { get; init; } = "";
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = "";
    public string WarehouseName { get; init; } = "";
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = "";
    public string LocationName { get; init; } = "";
    public long? BatchId { get; init; }
    public string? BatchNumber { get; init; }
    public DateTime? ExpiryDate { get; init; }
    public string MovementType { get; init; } = "";
    public decimal QuantityDelta { get; init; }
    public string? ReferenceType { get; init; }
    public string? ReferenceId { get; init; }
    public DateTime OccurredAt { get; init; }
    public long? PerformedBy { get; init; }
    public string Metadata { get; init; } = "{}";
}

public sealed record InventoryMwaDto
{
    public long ProductId { get; init; }
    public string ProductCode { get; init; } = "";
    public string ProductName { get; init; } = "";
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = "";
    public string WarehouseName { get; init; } = "";
    public long BaseUnitId { get; init; }
    public string BaseUnitCode { get; init; } = "";
    public string BaseUnitName { get; init; } = "";
    public decimal QuantityOnHand { get; init; }
    public decimal AverageUnitCost { get; init; }
    public decimal InventoryValue { get; init; }
    public DateTime UpdatedAt { get; init; }
}

public sealed record InventoryMwaLedgerEntryDto
{
    public long MwaCostEntryId { get; init; }
    public long ProductId { get; init; }
    public string ProductCode { get; init; } = "";
    public string ProductName { get; init; } = "";
    public long WarehouseId { get; init; }
    public string WarehouseName { get; init; } = "";
    public long BaseUnitId { get; init; }
    public string BaseUnitName { get; init; } = "";
    public long? MovementId { get; init; }
    public string ReferenceType { get; init; } = "";
    public string ReferenceId { get; init; } = "";
    public string EntryType { get; init; } = "";
    public decimal QuantityBefore { get; init; }
    public decimal QuantityDelta { get; init; }
    public decimal QuantityAfter { get; init; }
    public decimal UnitCost { get; init; }
    public decimal ValueBefore { get; init; }
    public decimal ValueDelta { get; init; }
    public decimal ValueAfter { get; init; }
    public decimal AverageUnitCostAfter { get; init; }
    public long? CreatedBy { get; init; }
    public DateTime CreatedAt { get; init; }
}

public sealed record WarehouseInventoryValueDto
{
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = "";
    public string WarehouseName { get; init; } = "";
    public decimal TotalInventoryValue { get; init; }
    public DateTime? LastValuationUpdate { get; init; }
}

public sealed record InventoryExpiryAlertDto
{
    public long ProductId { get; init; }
    public string ProductCode { get; init; } = "";
    public string ProductName { get; init; } = "";
    public long UnitId { get; init; }
    public string UnitCode { get; init; } = "";
    public string UnitName { get; init; } = "";
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = "";
    public string WarehouseName { get; init; } = "";
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = "";
    public string LocationName { get; init; } = "";
    public long BatchId { get; init; }
    public string BatchNumber { get; init; } = "";
    public DateTime ExpiryDate { get; init; }
    public int DaysUntilExpiry { get; init; }
    public decimal QuantityAvailable { get; init; }
}
