using System.Data.Common;
using ERP.Application.Inventory.Operations;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory/stock-transfers")]
public sealed class StockTransfersController : ControllerBase
{
    private readonly IInventoryOperationsRepository _repository;
    public StockTransfersController(IInventoryOperationsRepository repository) => _repository = repository;

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateStockTransferRequest request, CancellationToken cancellationToken)
    {
        if (request.FromWarehouseId <= 0 || request.ToWarehouseId <= 0 || request.FromWarehouseId == request.ToWarehouseId ||
            request.CreatedBy <= 0 || request.Lines.Count == 0 || request.Lines.Any(x =>
                x.ProductId <= 0 || x.UnitId <= 0 || x.Quantity <= 0 || x.DestinationLocationId <= 0 ||
                x.SourceLocationId is <= 0 || x.BatchId is <= 0))
            return BadRequest(new { message = "Different source/destination warehouses, creator, and valid transfer lines are required." });
        try
        {
            var id = await _repository.CreateStockTransferAsync(request, cancellationToken);
            return CreatedAtAction(nameof(GetById), new { stockTransferId = id }, new { stockTransferId = id });
        }
        catch (InvalidOperationException ex) { return UnprocessableEntity(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] long? warehouseId = null, [FromQuery] int limit = 50, [FromQuery] int offset = 0, CancellationToken cancellationToken = default)
    {
        if (warehouseId is <= 0 || limit is < 1 or > 200 || offset < 0)
            return BadRequest(new { message = "Warehouse ID must be positive; limit must be 1–200; offset cannot be negative." });
        return Ok(await _repository.GetStockTransfersAsync(warehouseId, limit, offset, cancellationToken));
    }

    [HttpGet("{stockTransferId:long}")]
    public async Task<IActionResult> GetById(long stockTransferId, CancellationToken cancellationToken)
    {
        if (stockTransferId <= 0) return BadRequest(new { message = "Transfer ID must be positive." });
        var transfer = await _repository.GetStockTransferAsync(stockTransferId, cancellationToken);
        return transfer is not null ? Ok(transfer) : NotFound();
    }

    [HttpPost("{stockTransferId:long}/dispatch")]
    public async Task<IActionResult> Dispatch(long stockTransferId, [FromQuery] long dispatchedBy, CancellationToken cancellationToken)
    {
        if (stockTransferId <= 0 || dispatchedBy <= 0) return BadRequest(new { message = "Transfer ID and dispatch user must be positive." });
        try
        {
            var changed = await _repository.DispatchStockTransferAsync(stockTransferId, dispatchedBy, cancellationToken);
            return changed ? Ok(new { stockTransferId, status = "IN_TRANSIT" }) : NotFound();
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("{stockTransferId:long}/receive")]
    public async Task<IActionResult> Receive(long stockTransferId, [FromQuery] long receivedBy, CancellationToken cancellationToken)
    {
        if (stockTransferId <= 0 || receivedBy <= 0) return BadRequest(new { message = "Transfer ID and receiving user must be positive." });
        try
        {
            var changed = await _repository.ReceiveStockTransferAsync(stockTransferId, receivedBy, cancellationToken);
            return changed ? Ok(new { stockTransferId, status = "RECEIVED" }) : NotFound();
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }
}
