using ERP.Application.Inventory.Operations;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory/reports")]
public sealed class InventoryReportsController : ControllerBase
{
    private readonly IInventoryOperationsRepository _repository;
    public InventoryReportsController(IInventoryOperationsRepository repository) => _repository = repository;

    [HttpGet("warehouse-summary")]
    public async Task<IActionResult> WarehouseSummary(CancellationToken cancellationToken) =>
        Ok(await _repository.GetWarehouseSummaryAsync(cancellationToken));

    [HttpGet("low-stock")]
    public async Task<IActionResult> LowStock([FromQuery] int limit = 50, [FromQuery] int offset = 0, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 200 || offset < 0) return BadRequest(new { message = "Limit must be between 1 and 200 and offset cannot be negative." });
        return Ok(await _repository.GetLowStockReportAsync(limit, offset, cancellationToken));
    }

    [HttpGet("out-of-stock")]
    public async Task<IActionResult> OutOfStock([FromQuery] int limit = 50, [FromQuery] int offset = 0, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 200 || offset < 0) return BadRequest(new { message = "Limit must be between 1 and 200 and offset cannot be negative." });
        return Ok(await _repository.GetOutOfStockReportAsync(limit, offset, cancellationToken));
    }
}
