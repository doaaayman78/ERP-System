using System.Data;
using System.Data.Common;
using System.Text.Json;
using ERP.Application.Inventory.Operations;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Inventory.Operations;

/// <summary>
/// Transactional implementation for Inventory master data and operational documents.
/// Posted movements are created only by database posting functions; the API never
/// edits stock quantities directly from an unposted UI request.
/// </summary>
public sealed class InventoryOperationsRepository : IInventoryOperationsRepository
{
    private readonly ErpDbContext _db;

    public InventoryOperationsRepository(ErpDbContext db) => _db = db;

    // ---------------------------------------------------------------------
    // Warehouse and storage-location master data
    // ---------------------------------------------------------------------

    public Task<long> CreateWarehouseAsync(WarehouseUpsertRequest request, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, request.PerformedBy, ct);
            if (request.ManagerUserId.HasValue)
                await EnsureActiveUserAsync(connection, transaction, request.ManagerUserId.Value, ct);

            var id = await ScalarAsync<long>(connection, transaction, """
                INSERT INTO inventory.warehouses(code,name,address,manager_user_id,is_active)
                VALUES(@code,@name,@address,@manager_user_id,@is_active)
                RETURNING warehouse_id;
                """,
                ct,
                ("code", request.Code.Trim()), ("name", request.Name.Trim()),
                ("address", Db(request.Address)), ("manager_user_id", Db(request.ManagerUserId)),
                ("is_active", request.IsActive));

            await AuditAsync(connection, transaction, request.PerformedBy, "CREATE", "WAREHOUSE", id,
                new { request.Code, request.Name, request.Address, request.ManagerUserId, request.IsActive }, ct);
            return id;
        }, ct);

    public Task<bool> UpdateWarehouseAsync(long warehouseId, WarehouseUpsertRequest request, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, request.PerformedBy, ct);
            if (request.ManagerUserId.HasValue)
                await EnsureActiveUserAsync(connection, transaction, request.ManagerUserId.Value, ct);

            var old = await ReadOneAsync(connection, transaction, """
                SELECT warehouse_id,code,name,address,manager_user_id,is_active
                FROM inventory.warehouses WHERE warehouse_id=@id FOR UPDATE;
                """, ct, ("id", warehouseId));
            if (old is null) return false;

            if (!request.IsActive && await ExistsAsync(connection, transaction, """
                SELECT EXISTS(SELECT 1 FROM inventory.stock_balances
                  WHERE warehouse_id=@id AND (quantity_on_hand>0 OR quantity_reserved>0));
                """, ct, ("id", warehouseId)))
                throw new InvalidOperationException("A warehouse with on-hand or reserved stock cannot be deactivated.");

            await ExecuteAsync(connection, transaction, """
                UPDATE inventory.warehouses
                   SET code=@code,name=@name,address=@address,manager_user_id=@manager_user_id,is_active=@is_active
                 WHERE warehouse_id=@id;
                """, ct,
                ("id", warehouseId), ("code", request.Code.Trim()), ("name", request.Name.Trim()),
                ("address", Db(request.Address)), ("manager_user_id", Db(request.ManagerUserId)),
                ("is_active", request.IsActive));
            await AuditAsync(connection, transaction, request.PerformedBy, "UPDATE", "WAREHOUSE", warehouseId,
                new { request.Code, request.Name, request.Address, request.ManagerUserId, request.IsActive }, ct);
            return true;
        }, ct);

    public Task<long> CreateLocationAsync(long warehouseId, StorageLocationUpsertRequest request, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, request.PerformedBy, ct);
            if (!await ExistsAsync(connection, transaction,
                "SELECT EXISTS(SELECT 1 FROM inventory.warehouses WHERE warehouse_id=@id AND is_active);", ct,
                ("id", warehouseId)))
                throw new InvalidOperationException("Warehouse does not exist or is inactive.");

            var id = await ScalarAsync<long>(connection, transaction, """
                INSERT INTO inventory.storage_locations(warehouse_id,code,name,is_active)
                VALUES(@warehouse_id,@code,@name,@is_active)
                RETURNING location_id;
                """, ct,
                ("warehouse_id", warehouseId), ("code", request.Code.Trim()),
                ("name", request.Name.Trim()), ("is_active", request.IsActive));
            await AuditAsync(connection, transaction, request.PerformedBy, "CREATE", "STORAGE_LOCATION", id,
                new { warehouseId, request.Code, request.Name, request.IsActive }, ct);
            return id;
        }, ct);

    public Task<bool> UpdateLocationAsync(long warehouseId, long locationId, StorageLocationUpsertRequest request, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, request.PerformedBy, ct);
            var exists = await ExistsAsync(connection, transaction, """
                SELECT EXISTS(SELECT 1 FROM inventory.storage_locations
                  WHERE location_id=@location_id AND warehouse_id=@warehouse_id);
                """, ct, ("location_id", locationId), ("warehouse_id", warehouseId));
            if (!exists) return false;

            if (!request.IsActive && await ExistsAsync(connection, transaction, """
                SELECT EXISTS(SELECT 1 FROM inventory.stock_balances
                  WHERE location_id=@id AND (quantity_on_hand>0 OR quantity_reserved>0));
                """, ct, ("id", locationId)))
                throw new InvalidOperationException("A storage location with on-hand or reserved stock cannot be deactivated.");

            await ExecuteAsync(connection, transaction, """
                UPDATE inventory.storage_locations SET code=@code,name=@name,is_active=@is_active
                 WHERE location_id=@location_id AND warehouse_id=@warehouse_id;
                """, ct, ("location_id", locationId), ("warehouse_id", warehouseId),
                ("code", request.Code.Trim()), ("name", request.Name.Trim()), ("is_active", request.IsActive));
            await AuditAsync(connection, transaction, request.PerformedBy, "UPDATE", "STORAGE_LOCATION", locationId,
                new { warehouseId, request.Code, request.Name, request.IsActive }, ct);
            return true;
        }, ct);

    // ---------------------------------------------------------------------
    // Standalone stock issues
    // ---------------------------------------------------------------------

    public Task<long> CreateStockIssueAsync(CreateStockIssueRequest request, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, request.CreatedBy, ct);
            await EnsureActiveWarehouseAsync(connection, transaction, request.WarehouseId, ct);
            var number = $"ISS-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
            var id = await ScalarAsync<long>(connection, transaction, """
                INSERT INTO inventory.stock_issues(issue_number,warehouse_id,reason_code,notes,created_by)
                VALUES(@number,@warehouse_id,@reason,@notes,@created_by)
                RETURNING stock_issue_id;
                """, ct, ("number", number), ("warehouse_id", request.WarehouseId),
                ("reason", request.ReasonCode.Trim().ToUpperInvariant()), ("notes", Db(request.Notes)),
                ("created_by", request.CreatedBy));

            foreach (var line in request.Lines)
            {
                await EnsureProductUnitAsync(connection, transaction, line.ProductId, line.UnitId, ct);
                if (line.SourceLocationId.HasValue && !await LocationBelongsToWarehouseAsync(connection, transaction, line.SourceLocationId.Value, request.WarehouseId, ct))
                    throw new InvalidOperationException($"Source location {line.SourceLocationId} does not belong to warehouse {request.WarehouseId}.");
                await EnsureBatchMatchesProductAsync(connection, transaction, line.BatchId, line.ProductId, ct);
                await ExecuteAsync(connection, transaction, """
                    INSERT INTO inventory.stock_issue_lines(stock_issue_id,product_id,unit_id,requested_quantity,source_location_id,batch_id,notes)
                    VALUES(@issue_id,@product_id,@unit_id,@quantity,@location_id,@batch_id,@notes);
                    """, ct, ("issue_id", id), ("product_id", line.ProductId), ("unit_id", line.UnitId),
                    ("quantity", line.Quantity), ("location_id", Db(line.SourceLocationId)),
                    ("batch_id", Db(line.BatchId)), ("notes", Db(line.Notes)));
            }
            await AuditAsync(connection, transaction, request.CreatedBy, "CREATE", "STOCK_ISSUE", id,
                new { number, request.WarehouseId, request.ReasonCode, lineCount = request.Lines.Count }, ct);
            return id;
        }, ct);

    public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetStockIssuesAsync(long? warehouseId, int limit, int offset, CancellationToken ct) =>
        WithConnectionAsync(async connection => await ReadManyAsync(connection, null, """
            SELECT i.stock_issue_id,i.issue_number,i.warehouse_id,w.name AS warehouse_name,
                   i.status,i.reason_code,i.notes,i.created_by,i.posted_by,i.created_at,i.posted_at,
                   COUNT(l.stock_issue_line_id)::INT AS line_count
              FROM inventory.stock_issues i
              JOIN inventory.warehouses w USING(warehouse_id)
              LEFT JOIN inventory.stock_issue_lines l USING(stock_issue_id)
             WHERE CAST(@warehouse_id AS bigint) IS NULL OR i.warehouse_id=@warehouse_id
             GROUP BY i.stock_issue_id,w.name
             ORDER BY i.created_at DESC,i.stock_issue_id DESC LIMIT @limit OFFSET @offset;
            """, ct, ("warehouse_id", Db(warehouseId)), ("limit", limit), ("offset", offset)), ct);

    public Task<IReadOnlyDictionary<string, object?>?> GetStockIssueAsync(long stockIssueId, CancellationToken ct) =>
        WithConnectionAsync<IReadOnlyDictionary<string, object?>?>(async connection =>
        {
            var header = await ReadOneAsync(connection, null, """
                SELECT i.*,w.name AS warehouse_name FROM inventory.stock_issues i
                JOIN inventory.warehouses w USING(warehouse_id) WHERE i.stock_issue_id=@id;
                """, ct, ("id", stockIssueId));
            if (header is null) return null;
            var lines = await ReadManyAsync(connection, null, """
                SELECT l.*,p.product_code,p.name AS product_name,u.code AS unit_code,u.name AS unit_name
                  FROM inventory.stock_issue_lines l
                  JOIN catalog.products p USING(product_id)
                  JOIN catalog.units u USING(unit_id)
                 WHERE l.stock_issue_id=@id ORDER BY l.stock_issue_line_id;
                """, ct, ("id", stockIssueId));
            var allocations = await ReadManyAsync(connection, null, """
                SELECT a.*,m.occurred_at FROM inventory.stock_issue_allocations a
                JOIN inventory.stock_issue_lines l USING(stock_issue_line_id)
                JOIN inventory.stock_movements m USING(movement_id)
                WHERE l.stock_issue_id=@id ORDER BY a.stock_issue_allocation_id;
                """, ct, ("id", stockIssueId));
            return new Dictionary<string, object?> { ["header"] = header, ["lines"] = lines, ["allocations"] = allocations };
        }, ct);

    public Task<bool> PostStockIssueAsync(long stockIssueId, long postedBy, CancellationToken ct) =>
        CallPostingFunctionAsync("inventory.post_stock_issue(@id,@actor);", stockIssueId, postedBy, ct);

    // ---------------------------------------------------------------------
    // Inter-warehouse transfers
    // ---------------------------------------------------------------------

    public Task<long> CreateStockTransferAsync(CreateStockTransferRequest request, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, request.CreatedBy, ct);
            if (request.FromWarehouseId == request.ToWarehouseId)
                throw new InvalidOperationException("Source and destination warehouses must be different.");
            await EnsureActiveWarehouseAsync(connection, transaction, request.FromWarehouseId, ct);
            await EnsureActiveWarehouseAsync(connection, transaction, request.ToWarehouseId, ct);
            var number = $"TRF-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
            var id = await ScalarAsync<long>(connection, transaction, """
                INSERT INTO inventory.stock_transfers(transfer_number,from_warehouse_id,to_warehouse_id,transfer_date,notes,created_by)
                VALUES(@number,@from_id,@to_id,@transfer_date,@notes,@created_by)
                RETURNING stock_transfer_id;
                """, ct, ("number", number), ("from_id", request.FromWarehouseId), ("to_id", request.ToWarehouseId),
                ("transfer_date", request.TransferDate.HasValue ? request.TransferDate.Value.ToDateTime(TimeOnly.MinValue) : DateTime.UtcNow.Date),
                ("notes", Db(request.Notes)), ("created_by", request.CreatedBy));

            foreach (var line in request.Lines)
            {
                await EnsureProductUnitAsync(connection, transaction, line.ProductId, line.UnitId, ct);
                if (line.SourceLocationId.HasValue && !await LocationBelongsToWarehouseAsync(connection, transaction, line.SourceLocationId.Value, request.FromWarehouseId, ct))
                    throw new InvalidOperationException($"Source location {line.SourceLocationId} does not belong to source warehouse.");
                if (!await LocationBelongsToWarehouseAsync(connection, transaction, line.DestinationLocationId, request.ToWarehouseId, ct))
                    throw new InvalidOperationException($"Destination location {line.DestinationLocationId} does not belong to destination warehouse.");
                await EnsureBatchMatchesProductAsync(connection, transaction, line.BatchId, line.ProductId, ct);
                await ExecuteAsync(connection, transaction, """
                    INSERT INTO inventory.stock_transfer_lines(stock_transfer_id,product_id,unit_id,requested_quantity,
                        source_location_id,destination_location_id,batch_id,notes)
                    VALUES(@transfer_id,@product_id,@unit_id,@quantity,@source_location_id,@destination_location_id,@batch_id,@notes);
                    """, ct, ("transfer_id", id), ("product_id", line.ProductId), ("unit_id", line.UnitId),
                    ("quantity", line.Quantity), ("source_location_id", Db(line.SourceLocationId)),
                    ("destination_location_id", line.DestinationLocationId), ("batch_id", Db(line.BatchId)),
                    ("notes", Db(line.Notes)));
            }
            await AuditAsync(connection, transaction, request.CreatedBy, "CREATE", "STOCK_TRANSFER", id,
                new { number, request.FromWarehouseId, request.ToWarehouseId, lineCount = request.Lines.Count }, ct);
            return id;
        }, ct);

    public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetStockTransfersAsync(long? warehouseId, int limit, int offset, CancellationToken ct) =>
        WithConnectionAsync(async connection => await ReadManyAsync(connection, null, """
            SELECT t.stock_transfer_id,t.transfer_number,t.from_warehouse_id,fw.name AS from_warehouse_name,
                   t.to_warehouse_id,tw.name AS to_warehouse_name,t.status,t.transfer_date,t.created_at,
                   t.dispatched_at,t.received_at,COUNT(l.stock_transfer_line_id)::INT AS line_count
              FROM inventory.stock_transfers t
              JOIN inventory.warehouses fw ON fw.warehouse_id=t.from_warehouse_id
              JOIN inventory.warehouses tw ON tw.warehouse_id=t.to_warehouse_id
              LEFT JOIN inventory.stock_transfer_lines l USING(stock_transfer_id)
             WHERE CAST(@warehouse_id AS bigint) IS NULL OR t.from_warehouse_id=@warehouse_id OR t.to_warehouse_id=@warehouse_id
             GROUP BY t.stock_transfer_id,fw.name,tw.name
             ORDER BY t.created_at DESC,t.stock_transfer_id DESC LIMIT @limit OFFSET @offset;
            """, ct, ("warehouse_id", Db(warehouseId)), ("limit", limit), ("offset", offset)), ct);

    public Task<IReadOnlyDictionary<string, object?>?> GetStockTransferAsync(long stockTransferId, CancellationToken ct) =>
        WithConnectionAsync<IReadOnlyDictionary<string, object?>?>(async connection =>
        {
            var header = await ReadOneAsync(connection, null, """
                SELECT t.*,fw.name AS from_warehouse_name,tw.name AS to_warehouse_name
                  FROM inventory.stock_transfers t
                  JOIN inventory.warehouses fw ON fw.warehouse_id=t.from_warehouse_id
                  JOIN inventory.warehouses tw ON tw.warehouse_id=t.to_warehouse_id
                 WHERE t.stock_transfer_id=@id;
                """, ct, ("id", stockTransferId));
            if (header is null) return null;
            var lines = await ReadManyAsync(connection, null, """
                SELECT l.*,p.product_code,p.name AS product_name,u.code AS unit_code,u.name AS unit_name
                  FROM inventory.stock_transfer_lines l
                  JOIN catalog.products p USING(product_id)
                  JOIN catalog.units u USING(unit_id)
                 WHERE l.stock_transfer_id=@id ORDER BY l.stock_transfer_line_id;
                """, ct, ("id", stockTransferId));
            var allocations = await ReadManyAsync(connection, null, """
                SELECT a.* FROM inventory.stock_transfer_allocations a
                JOIN inventory.stock_transfer_lines l USING(stock_transfer_line_id)
                WHERE l.stock_transfer_id=@id ORDER BY a.stock_transfer_allocation_id;
                """, ct, ("id", stockTransferId));
            return new Dictionary<string, object?> { ["header"] = header, ["lines"] = lines, ["allocations"] = allocations };
        }, ct);

    public Task<bool> DispatchStockTransferAsync(long stockTransferId, long dispatchedBy, CancellationToken ct) =>
        CallPostingFunctionAsync("inventory.dispatch_stock_transfer(@id,@actor);", stockTransferId, dispatchedBy, ct);

    public Task<bool> ReceiveStockTransferAsync(long stockTransferId, long receivedBy, CancellationToken ct) =>
        CallPostingFunctionAsync("inventory.receive_stock_transfer(@id,@actor);", stockTransferId, receivedBy, ct);

    // ---------------------------------------------------------------------
    // Physical stock counts
    // ---------------------------------------------------------------------

    public Task<long> CreateStockCountAsync(CreateStockCountRequest request, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, request.CreatedBy, ct);
            await EnsureActiveWarehouseAsync(connection, transaction, request.WarehouseId, ct);
            var number = $"CNT-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
            var id = await ScalarAsync<long>(connection, transaction, """
                INSERT INTO inventory.stock_counts(count_number,warehouse_id,count_date,notes,created_by)
                VALUES(@number,@warehouse_id,@count_date,@notes,@created_by)
                RETURNING stock_count_id;
                """, ct, ("number", number), ("warehouse_id", request.WarehouseId),
                ("count_date", request.CountDate.HasValue ? request.CountDate.Value.ToDateTime(TimeOnly.MinValue) : DateTime.UtcNow.Date),
                ("notes", Db(request.Notes)), ("created_by", request.CreatedBy));

            await ExecuteAsync(connection, transaction, """
                INSERT INTO inventory.stock_count_lines(
                    stock_count_id,stock_balance_id,product_id,unit_id,location_id,batch_id,
                    system_quantity,system_version,counted_quantity)
                SELECT @count_id,s.stock_balance_id,s.product_id,s.unit_id,s.location_id,s.batch_id,
                       s.quantity_on_hand,s.version,NULL
                  FROM inventory.stock_balances s
                 WHERE s.warehouse_id=@warehouse_id
                 ORDER BY s.product_id,s.location_id,s.batch_id NULLS FIRST,s.stock_balance_id;
                """, ct, ("count_id", id), ("warehouse_id", request.WarehouseId));
            await AuditAsync(connection, transaction, request.CreatedBy, "CREATE", "STOCK_COUNT", id,
                new { number, request.WarehouseId, request.CountDate }, ct);
            return id;
        }, ct);

    public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetStockCountsAsync(long? warehouseId, string? status, int limit, int offset, CancellationToken ct) =>
        WithConnectionAsync(async connection => await ReadManyAsync(connection, null, """
            SELECT c.stock_count_id,c.count_number,c.warehouse_id,w.name AS warehouse_name,c.status,c.count_date,
                   c.created_by,c.submitted_by,c.approved_by,c.posted_by,c.created_at,c.submitted_at,c.approved_at,c.posted_at,
                   COUNT(l.stock_count_line_id)::INT AS line_count,
                   COUNT(l.counted_quantity)::INT AS counted_line_count,
                   COALESCE(SUM(ABS(l.difference_quantity)),0)::NUMERIC(19,6) AS absolute_difference
              FROM inventory.stock_counts c
              JOIN inventory.warehouses w USING(warehouse_id)
              LEFT JOIN inventory.stock_count_lines l USING(stock_count_id)
             WHERE (CAST(@warehouse_id AS bigint) IS NULL OR c.warehouse_id=@warehouse_id)
               AND (CAST(@status AS text) IS NULL OR c.status=@status)
             GROUP BY c.stock_count_id,w.name
             ORDER BY c.created_at DESC,c.stock_count_id DESC LIMIT @limit OFFSET @offset;
            """, ct, ("warehouse_id", Db(warehouseId)), ("status", Db(status)), ("limit", limit), ("offset", offset)), ct);

    public Task<IReadOnlyDictionary<string, object?>?> GetStockCountAsync(long stockCountId, CancellationToken ct) =>
        WithConnectionAsync<IReadOnlyDictionary<string, object?>?>(async connection =>
        {
            var header = await ReadOneAsync(connection, null, """
                SELECT c.*,w.name AS warehouse_name FROM inventory.stock_counts c
                JOIN inventory.warehouses w USING(warehouse_id) WHERE c.stock_count_id=@id;
                """, ct, ("id", stockCountId));
            if (header is null) return null;
            var lines = await ReadManyAsync(connection, null, """
                SELECT l.*,p.product_code,p.name AS product_name,u.code AS unit_code,u.name AS unit_name,
                       b.batch_number,b.expiry_date
                  FROM inventory.stock_count_lines l
                  JOIN catalog.products p USING(product_id)
                  JOIN catalog.units u USING(unit_id)
                  LEFT JOIN inventory.inventory_batches b USING(batch_id)
                 WHERE l.stock_count_id=@id ORDER BY l.stock_count_line_id;
                """, ct, ("id", stockCountId));
            return new Dictionary<string, object?> { ["header"] = header, ["lines"] = lines };
        }, ct);

    public Task<long> AddStockCountLineAsync(long stockCountId, AddStockCountLineRequest request, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, request.PerformedBy, ct);
            var header = await ReadOneAsync(connection, transaction,
                "SELECT warehouse_id,status FROM inventory.stock_counts WHERE stock_count_id=@id FOR UPDATE;", ct,
                ("id", stockCountId));
            if (header is null || !string.Equals(header["status"]?.ToString(), "COUNTING", StringComparison.Ordinal))
                throw new InvalidOperationException("Stock count is missing or no longer in COUNTING status.");
            var warehouseId = Convert.ToInt64(header["warehouse_id"]);
            if (!await LocationBelongsToWarehouseAsync(connection, transaction, request.LocationId, warehouseId, ct))
                throw new InvalidOperationException("The count location does not belong to the count warehouse.");
            await EnsureProductUnitAsync(connection, transaction, request.ProductId, request.UnitId, ct);
            await EnsureBatchMatchesProductAsync(connection, transaction, request.BatchId, request.ProductId, ct);
            var expiryRequired = await ScalarAsync<bool>(connection, transaction, """
                SELECT expiry_required FROM catalog.products WHERE product_id=@product_id AND is_active;
                """, ct, ("product_id", request.ProductId));
            if (expiryRequired)
            {
                if (!request.BatchId.HasValue)
                    throw new InvalidOperationException("An expiry-controlled product must be counted against a specific batch.");
                var batchHasExpiry = await ExistsAsync(connection, transaction, """
                    SELECT EXISTS(SELECT 1 FROM inventory.inventory_batches
                     WHERE batch_id=@batch_id AND product_id=@product_id AND expiry_date IS NOT NULL);
                    """, ct, ("batch_id", request.BatchId.Value), ("product_id", request.ProductId));
                if (!batchHasExpiry)
                    throw new InvalidOperationException("The selected batch has no expiry date, but this product requires expiry tracking.");
            }

            var duplicate = await ExistsAsync(connection, transaction, """
                SELECT EXISTS(SELECT 1 FROM inventory.stock_count_lines
                 WHERE stock_count_id=@count_id AND product_id=@product_id AND unit_id=@unit_id
                   AND location_id=@location_id AND batch_id IS NOT DISTINCT FROM @batch_id);
                """, ct, ("count_id", stockCountId), ("product_id", request.ProductId),
                ("unit_id", request.UnitId), ("location_id", request.LocationId), ("batch_id", Db(request.BatchId)));
            if (duplicate) throw new InvalidOperationException("This product/unit/location/batch is already included in the count.");


            // This API adds an item that was not present in the count's original snapshot.
            // If a balance now exists, it was created/changed after the count began; do not
            // silently treat that stock as zero. The count must be restarted or reconciled.
            var balanceAppearedAfterSnapshot = await ExistsAsync(connection, transaction, """
                SELECT EXISTS(SELECT 1 FROM inventory.stock_balances
                 WHERE product_id=@product_id AND unit_id=@unit_id AND warehouse_id=@warehouse_id
                   AND location_id=@location_id AND batch_id IS NOT DISTINCT FROM @batch_id);
                """, ct, ("product_id", request.ProductId), ("unit_id", request.UnitId),
                ("warehouse_id", warehouseId), ("location_id", request.LocationId), ("batch_id", Db(request.BatchId)));
            if (balanceAppearedAfterSnapshot)
                throw new InvalidOperationException("A stock balance exists for this item but was not in the count snapshot. Restart the count or recount the item before adding it.");

            var lineId = await ScalarAsync<long>(connection, transaction, """
                INSERT INTO inventory.stock_count_lines(stock_count_id,product_id,unit_id,location_id,batch_id,
                    system_quantity,system_version,counted_quantity,counted_unit_cost_egp,reason_code,notes)
                VALUES(@count_id,@product_id,@unit_id,@location_id,@batch_id,0,0,NULL,@cost,@reason,@notes)
                RETURNING stock_count_line_id;
                """, ct, ("count_id", stockCountId), ("product_id", request.ProductId), ("unit_id", request.UnitId),
                ("location_id", request.LocationId), ("batch_id", Db(request.BatchId)),
                ("cost", Db(request.CountedUnitCostEgp)), ("reason", Db(request.ReasonCode)), ("notes", Db(request.Notes)));
            await AuditAsync(connection, transaction, request.PerformedBy, "CREATE", "STOCK_COUNT_LINE", lineId,
                new { stockCountId, request.ProductId, request.UnitId, request.LocationId, request.BatchId }, ct);
            return lineId;
        }, ct);

    public Task<bool> SetStockCountLineAsync(long stockCountId, long lineId, SetStockCountLineRequest request, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, request.PerformedBy, ct);
            var affected = await ExecuteAsync(connection, transaction, """
                UPDATE inventory.stock_count_lines l
                   SET counted_quantity=@quantity,
                       counted_unit_cost_egp=@cost,
                       reason_code=@reason,
                       notes=@notes
                  FROM inventory.stock_counts c
                 WHERE l.stock_count_line_id=@line_id AND l.stock_count_id=@count_id
                   AND c.stock_count_id=l.stock_count_id AND c.status='COUNTING';
                """, ct, ("quantity", request.CountedQuantity), ("cost", Db(request.CountedUnitCostEgp)),
                ("reason", Db(request.ReasonCode)), ("notes", Db(request.Notes)),
                ("line_id", lineId), ("count_id", stockCountId));
            if (affected == 1)
                await AuditAsync(connection, transaction, request.PerformedBy, "UPDATE", "STOCK_COUNT_LINE", lineId,
                    new { stockCountId, request.CountedQuantity, request.CountedUnitCostEgp, request.ReasonCode }, ct);
            return affected == 1;
        }, ct);

    public Task<bool> SubmitStockCountAsync(long stockCountId, long submittedBy, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, submittedBy, ct);
            var affected = await ExecuteAsync(connection, transaction, """
                UPDATE inventory.stock_counts c
                   SET status='REVIEW',submitted_by=@actor,submitted_at=now()
                 WHERE c.stock_count_id=@id AND c.status='COUNTING'
                   AND EXISTS(SELECT 1 FROM inventory.stock_count_lines l WHERE l.stock_count_id=c.stock_count_id)
                   AND NOT EXISTS(SELECT 1 FROM inventory.stock_count_lines l WHERE l.stock_count_id=c.stock_count_id AND l.counted_quantity IS NULL);
                """, ct, ("actor", submittedBy), ("id", stockCountId));
            if (affected == 1) await AuditAsync(connection, transaction, submittedBy, "STATUS_CHANGE", "STOCK_COUNT", stockCountId, new { status = "REVIEW" }, ct);
            return affected == 1;
        }, ct);

    public Task<bool> ApproveStockCountAsync(long stockCountId, long approvedBy, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, approvedBy, ct);
            var affected = await ExecuteAsync(connection, transaction, """
                UPDATE inventory.stock_counts c
                   SET status='APPROVED',approved_by=@actor,approved_at=now()
                 WHERE c.stock_count_id=@id AND c.status='REVIEW' AND c.created_by<>@actor;
                """, ct, ("actor", approvedBy), ("id", stockCountId));
            if (affected == 1) await AuditAsync(connection, transaction, approvedBy, "STATUS_CHANGE", "STOCK_COUNT", stockCountId, new { status = "APPROVED" }, ct);
            return affected == 1;
        }, ct);

    public Task<bool> PostStockCountAsync(long stockCountId, long postedBy, CancellationToken ct) =>
        CallPostingFunctionAsync("inventory.post_stock_count(@id,@actor);", stockCountId, postedBy, ct);

    // ---------------------------------------------------------------------
    // Independent reservations (kept separate from Sales Order allocations)
    // ---------------------------------------------------------------------

    public Task<long> CreateStandaloneReservationAsync(CreateStandaloneReservationRequest request, CancellationToken ct) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            await EnsureActiveUserAsync(connection, transaction, request.CreatedBy, ct);
            var customerIsActive = await ExistsAsync(connection, transaction, """
                SELECT EXISTS(SELECT 1 FROM party.business_entities e
                  JOIN party.entity_roles r USING(entity_id)
                 WHERE e.entity_id=@customer_id AND e.status='ACTIVE' AND r.role_code='CUSTOMER');
                """, ct, ("customer_id", request.CustomerId));
            if (!customerIsActive) throw new InvalidOperationException("Customer does not exist or is inactive.");
            var number = $"RSV-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
            var id = await ScalarAsync<long>(connection, transaction, """
                INSERT INTO inventory.stock_reservations(reservation_number,customer_id,reservation_date,status,
                    expiry_date,notes,created_by)
                VALUES(@number,@customer_id,CURRENT_DATE,'DRAFT',@expiry_date,@notes,@created_by)
                RETURNING reservation_id;
                """, ct, ("number", number), ("customer_id", request.CustomerId),
                ("expiry_date", request.ExpiryDate.HasValue ? (object)request.ExpiryDate.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value),
                ("notes", Db(request.Notes)), ("created_by", request.CreatedBy));

            foreach (var line in request.Lines)
            {
                await EnsureActiveWarehouseAsync(connection, transaction, line.WarehouseId, ct);
                await EnsureProductUnitAsync(connection, transaction, line.ProductId, line.UnitId, ct);
                var factor = await ScalarAsync<decimal?>(connection, transaction, """
                    SELECT CASE WHEN p.base_unit_id=@unit_id THEN 1::numeric ELSE pu.conversion_factor END
                      FROM catalog.products p
                      LEFT JOIN catalog.product_units pu ON pu.product_id=p.product_id AND pu.unit_id=@unit_id
                     WHERE p.product_id=@product_id AND p.is_active;
                    """, ct, ("product_id", line.ProductId), ("unit_id", line.UnitId));
                if (!factor.HasValue || factor.Value <= 0)
                    throw new InvalidOperationException($"Unit {line.UnitId} is not configured for active product {line.ProductId}.");
                await ExecuteAsync(connection, transaction, """
                    INSERT INTO inventory.stock_reservation_requests(reservation_id,product_id,unit_id,warehouse_id,
                        requested_quantity,conversion_to_base)
                    VALUES(@reservation_id,@product_id,@unit_id,@warehouse_id,@quantity,@factor);
                    """, ct, ("reservation_id", id), ("product_id", line.ProductId), ("unit_id", line.UnitId),
                    ("warehouse_id", line.WarehouseId), ("quantity", line.Quantity), ("factor", factor.Value));
            }
            await AuditAsync(connection, transaction, request.CreatedBy, "CREATE", "STOCK_RESERVATION", id,
                new { number, request.CustomerId, lineCount = request.Lines.Count }, ct);
            return id;
        }, ct);

    public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetStandaloneReservationsAsync(long? customerId, string? status, int limit, int offset, CancellationToken ct) =>
        WithConnectionAsync(async connection => await ReadManyAsync(connection, null, """
            SELECT r.reservation_id,r.reservation_number,r.customer_id,e.name AS customer_name,r.reservation_date,
                   r.status,r.expiry_date,r.created_by,r.confirmed_by,r.collected_at,r.created_at,
                   COUNT(q.reservation_request_line_id)::INT AS line_count,
                   COALESCE(SUM(q.requested_base_quantity),0)::NUMERIC(19,6) AS requested_base_quantity,
                   COALESCE(SUM(q.reserved_base_quantity),0)::NUMERIC(19,6) AS reserved_base_quantity,
                   COALESCE(SUM(q.backordered_base_quantity),0)::NUMERIC(19,6) AS backordered_base_quantity
              FROM inventory.stock_reservations r
              JOIN party.business_entities e ON e.entity_id=r.customer_id
              LEFT JOIN inventory.stock_reservation_requests q USING(reservation_id)
             WHERE (CAST(@customer_id AS bigint) IS NULL OR r.customer_id=@customer_id)
               AND (CAST(@status AS text) IS NULL OR r.status=@status)
               AND EXISTS(SELECT 1 FROM inventory.stock_reservation_requests qx WHERE qx.reservation_id=r.reservation_id)
             GROUP BY r.reservation_id,e.name
             ORDER BY r.created_at DESC,r.reservation_id DESC LIMIT @limit OFFSET @offset;
            """, ct, ("customer_id", Db(customerId)), ("status", Db(status)), ("limit", limit), ("offset", offset)), ct);

    public Task<IReadOnlyDictionary<string, object?>?> GetStandaloneReservationAsync(long reservationId, CancellationToken ct) =>
        WithConnectionAsync<IReadOnlyDictionary<string, object?>?>(async connection =>
        {
            var header = await ReadOneAsync(connection, null, """
                SELECT r.*,e.name AS customer_name FROM inventory.stock_reservations r
                JOIN party.business_entities e ON e.entity_id=r.customer_id
                WHERE r.reservation_id=@id
                  AND EXISTS(SELECT 1 FROM inventory.stock_reservation_requests q WHERE q.reservation_id=r.reservation_id);
                """, ct, ("id", reservationId));
            if (header is null) return null;
            var requests = await ReadManyAsync(connection, null, """
                SELECT q.*,p.product_code,p.name AS product_name,w.name AS warehouse_name,u.code AS unit_code,u.name AS unit_name
                  FROM inventory.stock_reservation_requests q
                  JOIN catalog.products p USING(product_id)
                  JOIN inventory.warehouses w USING(warehouse_id)
                  JOIN catalog.units u USING(unit_id)
                 WHERE q.reservation_id=@id ORDER BY q.reservation_request_line_id;
                """, ct, ("id", reservationId));
            var allocations = await ReadManyAsync(connection, null, """
                SELECT a.*,q.product_id,q.reservation_id
                  FROM inventory.stock_reservation_allocations a
                  JOIN inventory.stock_reservation_requests q USING(reservation_request_line_id)
                 WHERE q.reservation_id=@id ORDER BY a.reservation_allocation_id;
                """, ct, ("id", reservationId));
            return new Dictionary<string, object?> { ["header"] = header, ["lines"] = requests, ["allocations"] = allocations };
        }, ct);

    public Task ConfirmStandaloneReservationAsync(long reservationId, long confirmedBy, CancellationToken ct) =>
        CallVoidFunctionAsync("inventory.confirm_standalone_reservation(@id,@actor);", reservationId, confirmedBy, ct);

    public Task AllocateReservationBackordersAsync(long reservationId, long allocatedBy, CancellationToken ct) =>
        CallVoidFunctionAsync("inventory.allocate_standalone_reservation_backorders(@id,@actor);", reservationId, allocatedBy, ct);

    public async Task ReleaseStandaloneReservationAsync(long reservationId, long cancelledBy, string? reason, CancellationToken ct)
    {
        _ = await WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT inventory.release_standalone_reservation(@id,@actor,@reason);";
            Add(command, "id", reservationId); Add(command, "actor", cancelledBy); Add(command, "reason", Db(reason));
            await command.ExecuteNonQueryAsync(ct);
            return true;
        }, ct);
    }

    public Task CollectStandaloneReservationAsync(long reservationId, long collectedBy, CancellationToken ct) =>
        CallVoidFunctionAsync("inventory.collect_standalone_reservation(@id,@actor);", reservationId, collectedBy, ct);

    // ---------------------------------------------------------------------
    // Inventory reporting
    // ---------------------------------------------------------------------

    public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetWarehouseSummaryAsync(CancellationToken ct) =>
        WithConnectionAsync(async connection => await ReadManyAsync(connection, null, """
            SELECT * FROM inventory.v_warehouse_stock_summary ORDER BY warehouse_id;
            """, ct), ct);

    public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetLowStockReportAsync(int limit, int offset, CancellationToken ct) =>
        WithConnectionAsync(async connection => await ReadManyAsync(connection, null, """
            SELECT * FROM inventory.v_inventory_low_stock ORDER BY quantity_available,product_code LIMIT @limit OFFSET @offset;
            """, ct, ("limit", limit), ("offset", offset)), ct);

    public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GetOutOfStockReportAsync(int limit, int offset, CancellationToken ct) =>
        WithConnectionAsync(async connection => await ReadManyAsync(connection, null, """
            SELECT * FROM inventory.v_inventory_out_of_stock ORDER BY product_code LIMIT @limit OFFSET @offset;
            """, ct, ("limit", limit), ("offset", offset)), ct);

    // ---------------------------------------------------------------------
    // Shared database helpers
    // ---------------------------------------------------------------------

    private async Task<bool> CallPostingFunctionAsync(string call, long id, long actor, CancellationToken ct)
    {
        return await WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {call}";
            Add(command, "id", id); Add(command, "actor", actor);
            await command.ExecuteNonQueryAsync(ct);
            return true;
        }, ct);
    }

    private async Task CallVoidFunctionAsync(string call, long id, long actor, CancellationToken ct)
    {
        await WithConnectionAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {call}";
            Add(command, "id", id); Add(command, "actor", actor);
            await command.ExecuteNonQueryAsync(ct);
            return true;
        }, ct);
    }

    private async Task EnsureActiveUserAsync(DbConnection connection, DbTransaction? transaction, long userId, CancellationToken ct)
    {
        if (!await ExistsAsync(connection, transaction,
            "SELECT EXISTS(SELECT 1 FROM identity.users WHERE user_id=@id AND is_active=TRUE AND status='ACTIVE');", ct,
            ("id", userId)))
            throw new InvalidOperationException($"User {userId} does not exist or is inactive.");
    }

    private static async Task EnsureActiveWarehouseAsync(DbConnection connection, DbTransaction? transaction, long warehouseId, CancellationToken ct)
    {
        if (!await ExistsAsync(connection, transaction,
            "SELECT EXISTS(SELECT 1 FROM inventory.warehouses WHERE warehouse_id=@id AND is_active=TRUE);", ct,
            ("id", warehouseId)))
            throw new InvalidOperationException($"Warehouse {warehouseId} does not exist or is inactive.");
    }

    private static async Task EnsureProductUnitAsync(DbConnection connection, DbTransaction? transaction, long productId, long unitId, CancellationToken ct)
    {
        if (!await ExistsAsync(connection, transaction, """
            SELECT EXISTS(SELECT 1 FROM catalog.products p JOIN catalog.units u ON u.unit_id=@unit_id AND u.is_active
              WHERE p.product_id=@product_id AND p.is_active AND
                (p.base_unit_id=@unit_id OR EXISTS(SELECT 1 FROM catalog.product_units pu WHERE pu.product_id=p.product_id AND pu.unit_id=@unit_id)));
            """, ct, ("product_id", productId), ("unit_id", unitId)))
            throw new InvalidOperationException($"Unit {unitId} is not configured for active product {productId}.");
    }

    private static async Task EnsureBatchMatchesProductAsync(DbConnection connection, DbTransaction? transaction, long? batchId, long productId, CancellationToken ct)
    {
        if (!batchId.HasValue) return;
        if (!await ExistsAsync(connection, transaction,
            "SELECT EXISTS(SELECT 1 FROM inventory.inventory_batches WHERE batch_id=@batch_id AND product_id=@product_id);", ct,
            ("batch_id", batchId.Value), ("product_id", productId)))
            throw new InvalidOperationException($"Batch {batchId} does not belong to product {productId}.");
    }

    private static async Task<bool> LocationBelongsToWarehouseAsync(DbConnection connection, DbTransaction? transaction, long locationId, long warehouseId, CancellationToken ct) =>
        await ExistsAsync(connection, transaction, """
            SELECT EXISTS(SELECT 1 FROM inventory.storage_locations
             WHERE location_id=@location_id AND warehouse_id=@warehouse_id AND is_active=TRUE);
            """, ct, ("location_id", locationId), ("warehouse_id", warehouseId));

    private async Task<T> WithConnectionAsync<T>(Func<DbConnection, Task<T>> action, CancellationToken ct)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;
        if (shouldClose) await connection.OpenAsync(ct);
        try { return await action(connection); }
        finally { if (shouldClose) await connection.CloseAsync(); }
    }

    private async Task<T> InTransactionAsync<T>(Func<DbConnection, DbTransaction, Task<T>> action, CancellationToken ct)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;
        if (shouldClose) await connection.OpenAsync(ct);
        try
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            try
            {
                var result = await action(connection, transaction);
                await transaction.CommitAsync(ct);
                return result;
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        }
        finally { if (shouldClose) await connection.CloseAsync(); }
    }

    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadManyAsync(
        DbConnection connection, DbTransaction? transaction, string sql, CancellationToken ct,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) Add(command, name, value);
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) rows.Add(ReadDictionary(reader));
        return rows;
    }

    private static async Task<IReadOnlyDictionary<string, object?>?> ReadOneAsync(
        DbConnection connection, DbTransaction? transaction, string sql, CancellationToken ct,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) Add(command, name, value);
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, ct);
        return await reader.ReadAsync(ct) ? ReadDictionary(reader) : null;
    }

    private static IReadOnlyDictionary<string, object?> ReadDictionary(DbDataReader reader)
    {
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var value = reader.IsDBNull(i) ? null : reader.GetValue(i);
            if (value is DateOnly date) value = date.ToString("yyyy-MM-dd");
            row[reader.GetName(i)] = value;
        }
        return row;
    }

    private static async Task<T> ScalarAsync<T>(DbConnection connection, DbTransaction? transaction, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) Add(command, name, value);
        var result = await command.ExecuteScalarAsync(ct);
        if (result is null || result is DBNull) return default!;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(result, target, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<int> ExecuteAsync(DbConnection connection, DbTransaction? transaction, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) Add(command, name, value);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<bool> ExistsAsync(DbConnection connection, DbTransaction? transaction, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters) =>
        await ScalarAsync<bool>(connection, transaction, sql, ct, parameters);

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static object Db<T>(T? value) where T : struct
    {
        if (!value.HasValue) return DBNull.Value;
        return value.Value;
    }
    private static object Db(string? value) => value is null ? DBNull.Value : value;

    private static async Task AuditAsync(DbConnection connection, DbTransaction transaction, long userId,
        string action, string entityType, long entityId, object newValues, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(newValues);
        await ExecuteAsync(connection, transaction, """
            INSERT INTO audit.audit_logs(service_name,user_id,action,entity_type,entity_id,new_values)
            VALUES('Inventory',@user_id,@action,@entity_type,@entity_id,CAST(@new_values AS jsonb));
            """, ct, ("user_id", userId), ("action", action), ("entity_type", entityType),
            ("entity_id", entityId.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("new_values", json));
    }
}
