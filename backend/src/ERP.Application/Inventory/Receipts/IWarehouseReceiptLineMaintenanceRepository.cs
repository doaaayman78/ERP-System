namespace ERP.Application.Inventory.Receipts;

public interface IWarehouseReceiptLineMaintenanceRepository
{
    Task<WarehouseReceiptLineDto?> UpdateDraftLineAsync(
        long receiptId,
        long lineId,
        AddWarehouseReceiptLineRequest request,
        CancellationToken cancellationToken);

    Task<bool> DeleteDraftLineAsync(
        long receiptId,
        long lineId,
        CancellationToken cancellationToken);
}
