using ERP.Application.Inventory.Batches;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory/batches")]
public sealed class BatchesController : ControllerBase
{
    private static readonly HashSet<string> AllowedExpiryStatuses =
    [
        "all",
        "expired",
        "expiring",
        "valid",
        "no-expiry",
        "untracked"
    ];

    private readonly IBatchRepository _repository;

    public BatchesController(IBatchRepository repository)
    {
        _repository = repository;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<BatchStockDto>>> GetBatchStock(
        [FromQuery] long? warehouseId = null,
        [FromQuery] long? productId = null,
        [FromQuery] string expiryStatus = "all",
        [FromQuery] int expiryWithinDays = 21,
        [FromQuery] int limit = 50,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        expiryStatus = expiryStatus.Trim().ToLowerInvariant();

        if (warehouseId is <= 0 || productId is <= 0)
        {
            return BadRequest(new
            {
                message = "Warehouse ID and Product ID must be positive."
            });
        }

        if (!AllowedExpiryStatuses.Contains(expiryStatus))
        {
            return BadRequest(new
            {
                message = "Invalid expiryStatus. Allowed values: all, expired, expiring, valid, no-expiry, untracked."
            });
        }

        if (expiryWithinDays is < 1 or > 365)
        {
            return BadRequest(new
            {
                message = "expiryWithinDays must be between 1 and 365."
            });
        }

        if (limit is < 1 or > 200)
        {
            return BadRequest(new
            {
                message = "Limit must be between 1 and 200."
            });
        }

        if (offset < 0)
        {
            return BadRequest(new
            {
                message = "Offset cannot be negative."
            });
        }

        var result = await _repository.GetBatchStockAsync(
            warehouseId,
            productId,
            expiryStatus,
            expiryWithinDays,
            limit,
            offset,
            cancellationToken);

        return Ok(result);
    }
}
