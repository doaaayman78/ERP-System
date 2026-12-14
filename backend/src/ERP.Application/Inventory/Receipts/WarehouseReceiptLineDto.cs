namespace ERP.Application.Inventory.Receipts;

public sealed record WarehouseReceiptLineDto
{
    public long ReceiptLineId { get; init; }
    public long ReceiptId { get; init; }
    public long ProductId { get; init; }
    public string ProductCode { get; init; } = string.Empty;
    public string ProductName { get; init; } = string.Empty;
    public long UnitId { get; init; }
    public string UnitName { get; init; } = string.Empty;

    public decimal Quantity { get; init; }
    public decimal BonusQuantity { get; init; }

    public long? PurchaseInvoiceLineId { get; init; }
    public decimal PurchasePrice { get; init; }
    public decimal Discount { get; init; }

    public long? BatchId { get; init; }
    public DateOnly? ExpiryDate { get; init; }
    public string? SupplierLotNumber { get; init; }
    public DateOnly? ManufactureDate { get; init; }
}
