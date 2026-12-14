namespace ERP.Application.Inventory.Receipts;

public sealed record CreateWarehouseReceiptRequest
{
    public long? PurchaseInvoiceId { get; init; }
    public long SupplierId { get; init; }
    public long WarehouseId { get; init; }
    public long LocationId { get; init; }
    public long ReceivedBy { get; init; }
}
