namespace ERP.Application.Inventory.Operations;

public sealed class WarehouseUpsertRequest
{
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Address { get; init; }
    public long? ManagerUserId { get; init; }
    public bool IsActive { get; init; } = true;
    public long PerformedBy { get; init; }
}

public sealed class StorageLocationUpsertRequest
{
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsActive { get; init; } = true;
    public long PerformedBy { get; init; }
}

public sealed class StockIssueLineRequest
{
    public long ProductId { get; init; }
    public long UnitId { get; init; }
    public decimal Quantity { get; init; }
    public long? SourceLocationId { get; init; }
    public long? BatchId { get; init; }
    public string? Notes { get; init; }
}

public sealed class CreateStockIssueRequest
{
    public long WarehouseId { get; init; }
    public long CreatedBy { get; init; }
    public string ReasonCode { get; init; } = "GENERAL";
    public string? Notes { get; init; }
    public List<StockIssueLineRequest> Lines { get; init; } = [];
}

public sealed class StockTransferLineRequest
{
    public long ProductId { get; init; }
    public long UnitId { get; init; }
    public decimal Quantity { get; init; }
    public long? SourceLocationId { get; init; }
    public long DestinationLocationId { get; init; }
    public long? BatchId { get; init; }
    public string? Notes { get; init; }
}

public sealed class CreateStockTransferRequest
{
    public long FromWarehouseId { get; init; }
    public long ToWarehouseId { get; init; }
    public long CreatedBy { get; init; }
    public string? Notes { get; init; }
    public DateOnly? TransferDate { get; init; }
    public List<StockTransferLineRequest> Lines { get; init; } = [];
}

public sealed class CreateStockCountRequest
{
    public long WarehouseId { get; init; }
    public long CreatedBy { get; init; }
    public DateOnly? CountDate { get; init; }
    public string? Notes { get; init; }
}

public sealed class AddStockCountLineRequest
{
    public long ProductId { get; init; }
    public long UnitId { get; init; }
    public long LocationId { get; init; }
    public long? BatchId { get; init; }
    public string? ReasonCode { get; init; }
    public string? Notes { get; init; }
    public decimal? CountedUnitCostEgp { get; init; }
    public long PerformedBy { get; init; }
}

public sealed class SetStockCountLineRequest
{
    public decimal CountedQuantity { get; init; }
    public decimal? CountedUnitCostEgp { get; init; }
    public string? ReasonCode { get; init; }
    public string? Notes { get; init; }
    public long PerformedBy { get; init; }
}

public sealed class StandaloneReservationLineRequest
{
    public long ProductId { get; init; }
    public long UnitId { get; init; }
    public long WarehouseId { get; init; }
    public decimal Quantity { get; init; }
}

public sealed class CreateStandaloneReservationRequest
{
    public long CustomerId { get; init; }
    public long CreatedBy { get; init; }
    public DateOnly? ExpiryDate { get; init; }
    public string? Notes { get; init; }
    public List<StandaloneReservationLineRequest> Lines { get; init; } = [];
}
