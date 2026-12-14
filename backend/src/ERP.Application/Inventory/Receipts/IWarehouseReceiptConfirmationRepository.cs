using System.Threading;
using System.Threading.Tasks;

namespace ERP.Application.Inventory.Receipts;

public interface IWarehouseReceiptConfirmationRepository
{
    Task<WarehouseReceiptConfirmationResult?> ConfirmAsync(
        long receiptId,
        long confirmedBy,
        CancellationToken cancellationToken);
}
