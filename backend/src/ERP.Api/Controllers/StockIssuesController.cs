using System.Data.Common;
using ERP.Application.Inventory.Operations;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory/stock-issues")]
public sealed class StockIssuesController : ControllerBase
{
    private readonly IInventoryOperationsRepository _repository;
    public StockIssuesController(IInventoryOperationsRepository repository) => _repository = repository;

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateStockIssueRequest request, CancellationToken cancellationToken)
    {
        if (request.WarehouseId <= 0 || request.CreatedBy <= 0 || string.IsNullOrWhiteSpace(request.ReasonCode) || request.Lines.Count == 0 ||
            request.Lines.Any(x => x.ProductId <= 0 || x.UnitId <= 0 || x.Quantity <= 0 || x.SourceLocationId is <= 0 || x.BatchId is <= 0))
            return BadRequest(new { message = "A warehouse, creating user, reason code, and positive issue lines are required." });
        try
        {
            var id = await _repository.CreateStockIssueAsync(request, cancellationToken);
            return CreatedAtAction(nameof(GetById), new { stockIssueId = id }, new { stockIssueId = id });
        }
        catch (InvalidOperationException ex) { return UnprocessableEntity(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] long? warehouseId = null, [FromQuery] int limit = 50, [FromQuery] int offset = 0, CancellationToken cancellationToken = default)
    {
        if (warehouseId is <= 0 || limit is < 1 or > 200 || offset < 0)
            return BadRequest(new { message = "Warehouse ID must be positive; limit must be 1–200; offset cannot be negative." });
        return Ok(await _repository.GetStockIssuesAsync(warehouseId, limit, offset, cancellationToken));
    }

    [HttpGet("{stockIssueId:long}")]
    public async Task<IActionResult> GetById(long stockIssueId, CancellationToken cancellationToken)
    {
        if (stockIssueId <= 0) return BadRequest(new { message = "Stock issue ID must be positive." });
        var issue = await _repository.GetStockIssueAsync(stockIssueId, cancellationToken);
        return issue is not null ? Ok(issue) : NotFound();
    }

    [HttpPost("{stockIssueId:long}/post")]
    public async Task<IActionResult> Post(long stockIssueId, [FromQuery] long postedBy, CancellationToken cancellationToken)
    {
        if (stockIssueId <= 0 || postedBy <= 0) return BadRequest(new { message = "Stock issue ID and posting user must be positive." });
        try
        {
            var posted = await _repository.PostStockIssueAsync(stockIssueId, postedBy, cancellationToken);
            return posted ? Ok(new { stockIssueId, status = "POSTED" }) : NotFound();
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }
}
