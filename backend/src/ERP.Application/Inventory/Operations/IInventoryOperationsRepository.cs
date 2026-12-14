namespace ERP.Application.Inventory.Operations;

public interface IInventoryOperationsRepository
{
    Task<long> CreateWarehouseAsync(WarehouseUpsertRequest request, CancellationToken cancellationToken);
    Task<bool> UpdateWarehouseAsync(long warehouseId, WarehouseUpsertRequest request, CancellationToken cancellationToken);
    Task<long> CreateLocationAsync(long warehouseId, StorageLocationUpsertRequest request, CancellationToken cancellationToken);
    Task<bool> UpdateLocationAsync(long warehouseId, long locationId, StorageLocationUpsertRequest request, CancellationToken cancellationToken);

    Task<long> CreateStockIssueAsync(CreateStockIssueRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetStockIssuesAsync(long? warehouseId, int limit, int offset, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<string, object?>?> GetStockIssueAsync(long stockIssueId, CancellationToken cancellationToken);
    Task<bool> PostStockIssueAsync(long stockIssueId, long postedBy, CancellationToken cancellationToken);

    Task<long> CreateStockTransferAsync(CreateStockTransferRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetStockTransfersAsync(long? warehouseId, int limit, int offset, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<string, object?>?> GetStockTransferAsync(long stockTransferId, CancellationToken cancellationToken);
    Task<bool> DispatchStockTransferAsync(long stockTransferId, long dispatchedBy, CancellationToken cancellationToken);
    Task<bool> ReceiveStockTransferAsync(long stockTransferId, long receivedBy, CancellationToken cancellationToken);

    Task<long> CreateStockCountAsync(CreateStockCountRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetStockCountsAsync(long? warehouseId, string? status, int limit, int offset, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<string, object?>?> GetStockCountAsync(long stockCountId, CancellationToken cancellationToken);
    Task<long> AddStockCountLineAsync(long stockCountId, AddStockCountLineRequest request, CancellationToken cancellationToken);
    Task<bool> SetStockCountLineAsync(long stockCountId, long lineId, SetStockCountLineRequest request, CancellationToken cancellationToken);
    Task<bool> SubmitStockCountAsync(long stockCountId, long submittedBy, CancellationToken cancellationToken);
    Task<bool> ApproveStockCountAsync(long stockCountId, long approvedBy, CancellationToken cancellationToken);
    Task<bool> PostStockCountAsync(long stockCountId, long postedBy, CancellationToken cancellationToken);

    Task<long> CreateStandaloneReservationAsync(CreateStandaloneReservationRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetStandaloneReservationsAsync(long? customerId, string? status, int limit, int offset, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<string, object?>?> GetStandaloneReservationAsync(long reservationId, CancellationToken cancellationToken);
    Task ConfirmStandaloneReservationAsync(long reservationId, long confirmedBy, CancellationToken cancellationToken);
    Task AllocateReservationBackordersAsync(long reservationId, long allocatedBy, CancellationToken cancellationToken);
    Task ReleaseStandaloneReservationAsync(long reservationId, long cancelledBy, string? reason, CancellationToken cancellationToken);
    Task CollectStandaloneReservationAsync(long reservationId, long collectedBy, CancellationToken cancellationToken);

    Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetWarehouseSummaryAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetLowStockReportAsync(int limit, int offset, CancellationToken cancellationToken);
    Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetOutOfStockReportAsync(int limit, int offset, CancellationToken cancellationToken);
}
