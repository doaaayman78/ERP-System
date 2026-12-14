using ERP.Application.Inventory.Insights;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory")]
public sealed class InventoryInsightsController : ControllerBase
{
    private static readonly HashSet<string> MovementTypes =
    ["PURCHASE_RECEIPT", "SALE", "CUSTOMER_RETURN", "SUPPLIER_RETURN", "ADJUSTMENT", "TRANSFER", "RESERVATION", "RELEASE_RESERVATION"];

    private readonly IInventoryInsightsRepository _repository;

    public InventoryInsightsController(IInventoryInsightsRepository repository) => _repository = repository;

    [HttpGet("movements")]
    public async Task<ActionResult<IReadOnlyList<StockMovementDto>>> GetMovements(
        [FromQuery] long? warehouseId = null,
        [FromQuery] long? productId = null,
        [FromQuery] string? movementType = null,
        [FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null,
        [FromQuery] int limit = 50,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        if (warehouseId is <= 0 || productId is <= 0) return BadRequest(new { message = "WarehouseId and ProductId must be positive." });
        if (limit is < 1 or > 200) return BadRequest(new { message = "Limit must be between 1 and 200." });
        if (offset < 0) return BadRequest(new { message = "Offset cannot be negative." });
        if (from.HasValue && to.HasValue && from.Value >= to.Value) return BadRequest(new { message = "The from date must be earlier than the to date." });
        if (!string.IsNullOrWhiteSpace(movementType))
        {
            movementType = movementType.Trim().ToUpperInvariant();
            if (!MovementTypes.Contains(movementType)) return BadRequest(new { message = "Unsupported movement type." });
        }
        return Ok(await _repository.GetMovementsAsync(warehouseId, productId, movementType, from, to, limit, offset, cancellationToken));
    }

    [HttpGet("mwa")]
    public async Task<ActionResult<IReadOnlyList<InventoryMwaDto>>> GetMwa(
        [FromQuery] long? warehouseId = null,
        [FromQuery] long? productId = null,
        [FromQuery] int limit = 50,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        if (warehouseId is <= 0 || productId is <= 0) return BadRequest(new { message = "WarehouseId and ProductId must be positive." });
        if (limit is < 1 or > 200) return BadRequest(new { message = "Limit must be between 1 and 200." });
        if (offset < 0) return BadRequest(new { message = "Offset cannot be negative." });
        return Ok(await _repository.GetMwaAsync(warehouseId, productId, limit, offset, cancellationToken));
    }

    [HttpGet("mwa/ledger")]
    public async Task<ActionResult<IReadOnlyList<InventoryMwaLedgerEntryDto>>> GetMwaLedger(
        [FromQuery] long? warehouseId = null,
        [FromQuery] long? productId = null,
        [FromQuery] int limit = 50,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        if (warehouseId is <= 0 || productId is <= 0) return BadRequest(new { message = "WarehouseId and ProductId must be positive." });
        if (limit is < 1 or > 200) return BadRequest(new { message = "Limit must be between 1 and 200." });
        if (offset < 0) return BadRequest(new { message = "Offset cannot be negative." });
        return Ok(await _repository.GetMwaLedgerAsync(warehouseId, productId, limit, offset, cancellationToken));
    }

    [HttpGet("mwa/total-value")]
    public async Task<ActionResult<IReadOnlyList<WarehouseInventoryValueDto>>> GetTotalInventoryValue(CancellationToken cancellationToken = default) =>
        Ok(await _repository.GetTotalInventoryValueAsync(cancellationToken));

    [HttpGet("expiry-alerts")]
    public async Task<ActionResult<IReadOnlyList<InventoryExpiryAlertDto>>> GetExpiryAlerts(
        [FromQuery] long? warehouseId = null,
        [FromQuery] long? productId = null,
        [FromQuery] int withinDays = 21,
        [FromQuery] int limit = 50,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        if (warehouseId is <= 0 || productId is <= 0) return BadRequest(new { message = "WarehouseId and ProductId must be positive." });
        if (withinDays is < 1 or > 21) return BadRequest(new { message = "withinDays must be between 1 and 21; the configured expiry view covers the next three weeks." });
        if (limit is < 1 or > 200) return BadRequest(new { message = "Limit must be between 1 and 200." });
        if (offset < 0) return BadRequest(new { message = "Offset cannot be negative." });
        return Ok(await _repository.GetExpiryAlertsAsync(warehouseId, productId, withinDays, limit, offset, cancellationToken));
    }
}
