namespace ERP.Application.Inventory.Receipts;

public interface IWarehouseReceiptLineRepository
{
    Task<IReadOnlyList<WarehouseReceiptLineDto>> GetByReceiptIdAsync(
        long receiptId,
        CancellationToken cancellationToken);

    Task<WarehouseReceiptLineDto?> AddDraftLineAsync(
        long receiptId,
        AddWarehouseReceiptLineRequest request,
        CancellationToken cancellationToken);
}
