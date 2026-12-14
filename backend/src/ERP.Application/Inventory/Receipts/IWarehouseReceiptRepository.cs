namespace ERP.Application.Inventory.Receipts;

public interface IWarehouseReceiptRepository
{
    Task<IReadOnlyList<WarehouseReceiptDto>> GetAllAsync(
        long? warehouseId,
        string? status,
        int limit,
        int offset,
        CancellationToken cancellationToken);

    Task<WarehouseReceiptDto?> GetByIdAsync(
        long receiptId,
        CancellationToken cancellationToken);

    Task<WarehouseReceiptDto?> CreateDraftAsync(
        CreateWarehouseReceiptRequest request,
        string receiptNumber,
        CancellationToken cancellationToken);
}
