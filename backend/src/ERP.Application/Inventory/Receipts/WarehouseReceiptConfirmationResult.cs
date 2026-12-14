using System.Collections.Generic;

namespace ERP.Application.Inventory.Receipts;

public sealed record WarehouseReceiptConfirmationResult(
    long WarehouseId,
    IReadOnlyList<long> ProductIds);
