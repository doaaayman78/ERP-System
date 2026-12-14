using System.Data.Common;
using ERP.Application.Inventory.Operations;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory/stock-counts")]
public sealed class StockCountsController : ControllerBase
{
    private readonly IInventoryOperationsRepository _repository;
    public StockCountsController(IInventoryOperationsRepository repository) => _repository = repository;

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateStockCountRequest request, CancellationToken cancellationToken)
    {
        if (request.WarehouseId <= 0 || request.CreatedBy <= 0)
            return BadRequest(new { message = "Warehouse ID and creating user must be positive." });
        try
        {
            var id = await _repository.CreateStockCountAsync(request, cancellationToken);
            return CreatedAtAction(nameof(GetById), new { stockCountId = id }, new { stockCountId = id, status = "COUNTING" });
        }
        catch (InvalidOperationException ex) { return UnprocessableEntity(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] long? warehouseId = null, [FromQuery] string? status = null,
        [FromQuery] int limit = 50, [FromQuery] int offset = 0, CancellationToken cancellationToken = default)
    {
        if (warehouseId is <= 0 || limit is < 1 or > 200 || offset < 0)
            return BadRequest(new { message = "Warehouse ID must be positive; limit must be 1–200; offset cannot be negative." });
        if (!string.IsNullOrWhiteSpace(status))
        {
            status = status.Trim().ToUpperInvariant();
            if (!new[] { "COUNTING", "REVIEW", "APPROVED", "POSTED", "CANCELLED" }.Contains(status))
                return BadRequest(new { message = "Unsupported stock count status." });
        }
        return Ok(await _repository.GetStockCountsAsync(warehouseId, status, limit, offset, cancellationToken));
    }

    [HttpGet("{stockCountId:long}")]
    public async Task<IActionResult> GetById(long stockCountId, CancellationToken cancellationToken)
    {
        if (stockCountId <= 0) return BadRequest(new { message = "Stock count ID must be positive." });
        var count = await _repository.GetStockCountAsync(stockCountId, cancellationToken);
        return count is not null ? Ok(count) : NotFound();
    }

    [HttpPost("{stockCountId:long}/lines")]
    public async Task<IActionResult> AddLine(long stockCountId, [FromBody] AddStockCountLineRequest request, CancellationToken cancellationToken)
    {
        if (stockCountId <= 0 || request.ProductId <= 0 || request.UnitId <= 0 || request.LocationId <= 0 || request.BatchId is <= 0 || request.PerformedBy <= 0)
            return BadRequest(new { message = "Count ID, product, unit, location, and performing user IDs must be positive." });
        try
        {
            var id = await _repository.AddStockCountLineAsync(stockCountId, request, cancellationToken);
            return CreatedAtAction(nameof(GetById), new { stockCountId }, new { stockCountLineId = id });
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPut("{stockCountId:long}/lines/{lineId:long}")]
    public async Task<IActionResult> SetLine(long stockCountId, long lineId, [FromBody] SetStockCountLineRequest request, CancellationToken cancellationToken)
    {
        if (stockCountId <= 0 || lineId <= 0 || request.PerformedBy <= 0 || request.CountedQuantity < 0 || request.CountedUnitCostEgp is < 0)
            return BadRequest(new { message = "Count ID, line ID, and performing user must be positive; counted quantity/cost cannot be negative." });
        try
        {
            var changed = await _repository.SetStockCountLineAsync(stockCountId, lineId, request, cancellationToken);
            return changed ? NoContent() : Conflict(new { message = "Count line does not exist or is no longer editable." });
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("{stockCountId:long}/submit")]
    public async Task<IActionResult> Submit(long stockCountId, [FromQuery] long submittedBy, CancellationToken cancellationToken)
    {
        if (stockCountId <= 0 || submittedBy <= 0) return BadRequest(new { message = "Count ID and submitting user must be positive." });
        var changed = await _repository.SubmitStockCountAsync(stockCountId, submittedBy, cancellationToken);
        return changed ? Ok(new { stockCountId, status = "REVIEW" }) : Conflict(new { message = "All lines must be counted and the count must be in COUNTING status." });
    }

    [HttpPost("{stockCountId:long}/approve")]
    public async Task<IActionResult> Approve(long stockCountId, [FromQuery] long approvedBy, CancellationToken cancellationToken)
    {
        if (stockCountId <= 0 || approvedBy <= 0) return BadRequest(new { message = "Count ID and approving user must be positive." });
        var changed = await _repository.ApproveStockCountAsync(stockCountId, approvedBy, cancellationToken);
        return changed ? Ok(new { stockCountId, status = "APPROVED" }) : Conflict(new { message = "Only a REVIEW count can be approved by an active user other than the creator." });
    }

    [HttpPost("{stockCountId:long}/post")]
    public async Task<IActionResult> Post(long stockCountId, [FromQuery] long postedBy, CancellationToken cancellationToken)
    {
        if (stockCountId <= 0 || postedBy <= 0) return BadRequest(new { message = "Count ID and posting user must be positive." });
        try
        {
            var changed = await _repository.PostStockCountAsync(stockCountId, postedBy, cancellationToken);
            return changed ? Ok(new { stockCountId, status = "POSTED" }) : NotFound();
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }
}
