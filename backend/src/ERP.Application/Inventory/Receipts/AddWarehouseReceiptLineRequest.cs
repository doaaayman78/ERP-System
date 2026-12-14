namespace ERP.Application.Inventory.Receipts;

public sealed record AddWarehouseReceiptLineRequest
{
    public long ProductId { get; init; }
    public long UnitId { get; init; }

    public decimal Quantity { get; init; }
    public decimal BonusQuantity { get; init; }

    public long? PurchaseInvoiceLineId { get; init; }

    // Required when the receipt is not linked to a purchase invoice.
    public decimal? PurchasePrice { get; init; }

    // Monetary amount, not a percentage.
    public decimal Discount { get; init; }

    public DateOnly? ExpiryDate { get; init; }
    public string? SupplierLotNumber { get; init; }
    public DateOnly? ManufactureDate { get; init; }
}
