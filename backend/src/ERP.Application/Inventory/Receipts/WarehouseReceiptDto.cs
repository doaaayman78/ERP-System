namespace ERP.Application.Inventory.Receipts;

public sealed record WarehouseReceiptDto
{
    public long ReceiptId { get; init; }
    public string ReceiptNumber { get; init; } = string.Empty;
    public long? PurchaseInvoiceId { get; init; }
    public long SupplierId { get; init; }
    public long WarehouseId { get; init; }
    public long LocationId { get; init; }
    public long ReceivedBy { get; init; }
    public long? ConfirmedBy { get; init; }
    public DateTime ReceivedAt { get; init; }
    public string Status { get; init; } = string.Empty;
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}
