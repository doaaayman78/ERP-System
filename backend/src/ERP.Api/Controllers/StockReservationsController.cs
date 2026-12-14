using System.Data.Common;
using ERP.Application.Inventory.Operations;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory/reservations")]
public sealed class StockReservationsController : ControllerBase
{
    private readonly IInventoryOperationsRepository _repository;
    public StockReservationsController(IInventoryOperationsRepository repository) => _repository = repository;

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateStandaloneReservationRequest request, CancellationToken cancellationToken)
    {
        if (request.CustomerId <= 0 || request.CreatedBy <= 0 || request.Lines.Count == 0 || request.Lines.Any(x =>
            x.ProductId <= 0 || x.UnitId <= 0 || x.WarehouseId <= 0 || x.Quantity <= 0))
            return BadRequest(new { message = "Customer, creator, and positive reservation lines are required." });
        try
        {
            var id = await _repository.CreateStandaloneReservationAsync(request, cancellationToken);
            return CreatedAtAction(nameof(GetById), new { reservationId = id }, new { reservationId = id, status = "DRAFT" });
        }
        catch (InvalidOperationException ex) { return UnprocessableEntity(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] long? customerId = null, [FromQuery] string? status = null,
        [FromQuery] int limit = 50, [FromQuery] int offset = 0, CancellationToken cancellationToken = default)
    {
        if (customerId is <= 0 || limit is < 1 or > 200 || offset < 0)
            return BadRequest(new { message = "Customer ID must be positive; limit must be 1–200; offset cannot be negative." });
        if (!string.IsNullOrWhiteSpace(status))
        {
            status = status.Trim().ToUpperInvariant();
            if (!new[] { "DRAFT", "CONFIRMED", "PARTIALLY_COLLECTED", "COLLECTED", "CANCELLED", "EXPIRED" }.Contains(status))
                return BadRequest(new { message = "Unsupported reservation status." });
        }
        return Ok(await _repository.GetStandaloneReservationsAsync(customerId, status, limit, offset, cancellationToken));
    }

    [HttpGet("{reservationId:long}")]
    public async Task<IActionResult> GetById(long reservationId, CancellationToken cancellationToken)
    {
        if (reservationId <= 0) return BadRequest(new { message = "Reservation ID must be positive." });
        var result = await _repository.GetStandaloneReservationAsync(reservationId, cancellationToken);
        return result is not null ? Ok(result) : NotFound();
    }

    [HttpPost("{reservationId:long}/confirm")]
    public async Task<IActionResult> Confirm(long reservationId, [FromQuery] long confirmedBy, CancellationToken cancellationToken)
    {
        if (reservationId <= 0 || confirmedBy <= 0) return BadRequest(new { message = "Reservation ID and confirming user must be positive." });
        try
        {
            await _repository.ConfirmStandaloneReservationAsync(reservationId, confirmedBy, cancellationToken);
            var result = await _repository.GetStandaloneReservationAsync(reservationId, cancellationToken);
            return result is not null ? Ok(result) : NotFound();
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("{reservationId:long}/allocate-backorders")]
    public async Task<IActionResult> AllocateBackorders(long reservationId, [FromQuery] long allocatedBy, CancellationToken cancellationToken)
    {
        if (reservationId <= 0 || allocatedBy <= 0) return BadRequest(new { message = "Reservation ID and allocating user must be positive." });
        try
        {
            await _repository.AllocateReservationBackordersAsync(reservationId, allocatedBy, cancellationToken);
            var result = await _repository.GetStandaloneReservationAsync(reservationId, cancellationToken);
            return result is not null ? Ok(result) : NotFound();
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("{reservationId:long}/release")]
    public async Task<IActionResult> Release(long reservationId, [FromQuery] long cancelledBy, [FromQuery] string? reason, CancellationToken cancellationToken)
    {
        if (reservationId <= 0 || cancelledBy <= 0) return BadRequest(new { message = "Reservation ID and cancelling user must be positive." });
        try
        {
            await _repository.ReleaseStandaloneReservationAsync(reservationId, cancelledBy, reason, cancellationToken);
            return Ok(new { reservationId, status = "CANCELLED" });
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("{reservationId:long}/collect")]
    public async Task<IActionResult> Collect(long reservationId, [FromQuery] long collectedBy, CancellationToken cancellationToken)
    {
        if (reservationId <= 0 || collectedBy <= 0) return BadRequest(new { message = "Reservation ID and collecting user must be positive." });
        try
        {
            await _repository.CollectStandaloneReservationAsync(reservationId, collectedBy, cancellationToken);
            return Ok(new { reservationId, status = "COLLECTED" });
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }
}
