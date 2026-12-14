using ERP.Application.Inventory.Receipts;
using ERP.Application.Sales.Orders;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory/receipts")]
public sealed class WarehouseReceiptsController : ControllerBase
{
    private static readonly HashSet<string> AllowedStatuses =
    [
        "DRAFT",
        "CONFIRMED",
        "CANCELLED"
    ];

    private readonly IWarehouseReceiptRepository _repository;
    private readonly IWarehouseReceiptLineRepository _lineRepository;
    private readonly IWarehouseReceiptLineMaintenanceRepository _maintenanceRepository;
    private readonly IWarehouseReceiptConfirmationRepository _confirmationRepository;
    private readonly IBackorderAllocationRepository _backorderAllocationRepository;
    private readonly ILogger<WarehouseReceiptsController> _logger;

    public WarehouseReceiptsController(
        IWarehouseReceiptRepository repository,
        IWarehouseReceiptLineRepository lineRepository,
        IWarehouseReceiptLineMaintenanceRepository maintenanceRepository,
        IWarehouseReceiptConfirmationRepository confirmationRepository,
        IBackorderAllocationRepository backorderAllocationRepository,
        ILogger<WarehouseReceiptsController> logger)
    {
        _repository = repository;
        _lineRepository = lineRepository;
        _maintenanceRepository = maintenanceRepository;
        _confirmationRepository = confirmationRepository;
        _backorderAllocationRepository = backorderAllocationRepository;
        _logger = logger;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<WarehouseReceiptDto>>> GetAll(
        [FromQuery] long? warehouseId = null,
        [FromQuery] string? status = null,
        [FromQuery] int limit = 50,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        if (warehouseId is <= 0)
            return BadRequest(new { message = "Warehouse ID must be positive." });

        if (limit is < 1 or > 200)
            return BadRequest(new { message = "Limit must be between 1 and 200." });

        if (offset < 0)
            return BadRequest(new { message = "Offset cannot be negative." });

        if (status is not null)
        {
            status = status.Trim().ToUpperInvariant();

            if (!AllowedStatuses.Contains(status))
                return BadRequest(new
                {
                    message = "Status must be DRAFT, CONFIRMED, or CANCELLED."
                });
        }

        var result = await _repository.GetAllAsync(
            warehouseId, status, limit, offset, cancellationToken);

        return Ok(result);
    }

    [HttpGet("{receiptId:long}")]
    public async Task<ActionResult<WarehouseReceiptDto>> GetById(
        long receiptId,
        CancellationToken cancellationToken)
    {
        if (receiptId <= 0)
            return BadRequest(new { message = "Receipt ID must be positive." });

        var receipt = await _repository.GetByIdAsync(
            receiptId, cancellationToken);

        if (receipt is null)
            return NotFound();

        return Ok(receipt);
    }

    [HttpPost]
    public async Task<ActionResult<WarehouseReceiptDto>> CreateDraft(
        [FromBody] CreateWarehouseReceiptRequest request,
        CancellationToken cancellationToken)
    {
        if (request.SupplierId <= 0 ||
            request.WarehouseId <= 0 ||
            request.LocationId <= 0 ||
            request.ReceivedBy <= 0 ||
            request.PurchaseInvoiceId is <= 0)
        {
            return BadRequest(new
            {
                message = "Supplier, warehouse, location, and receiver IDs must be positive."
            });
        }

        var receiptNumber =
            $"WR-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}";

        var receipt = await _repository.CreateDraftAsync(
            request, receiptNumber, cancellationToken);

        if (receipt is null)
        {
            return UnprocessableEntity(new
            {
                message = "Supplier, warehouse, location, or purchase invoice is invalid, inactive, or inconsistent."
            });
        }

        return CreatedAtAction(
            nameof(GetById),
            new { receiptId = receipt.ReceiptId },
            receipt);
    }

    [HttpGet("{receiptId:long}/lines")]
    public async Task<ActionResult<IReadOnlyList<WarehouseReceiptLineDto>>> GetLines(
        long receiptId,
        CancellationToken cancellationToken)
    {
        if (receiptId <= 0)
            return BadRequest(new { message = "Receipt ID must be positive." });

        var receipt = await _repository.GetByIdAsync(
            receiptId, cancellationToken);

        if (receipt is null)
            return NotFound(new { message = "Receipt was not found." });

        var lines = await _lineRepository.GetByReceiptIdAsync(
            receiptId, cancellationToken);

        return Ok(lines);
    }

    [HttpPost("{receiptId:long}/lines")]
    public async Task<ActionResult<WarehouseReceiptLineDto>> AddLine(
        long receiptId,
        [FromBody] AddWarehouseReceiptLineRequest request,
        CancellationToken cancellationToken)
    {
        var validation = ValidateLineRequest(receiptId, request);
        if (validation is not null)
            return BadRequest(new { message = validation });

        var receipt = await _repository.GetByIdAsync(
            receiptId, cancellationToken);

        if (receipt is null)
            return NotFound(new { message = "Receipt was not found." });

        if (receipt.Status != "DRAFT")
            return Conflict(new { message = "Lines can only be added to a DRAFT receipt." });

        var line = await _lineRepository.AddDraftLineAsync(
            receiptId, request, cancellationToken);

        if (line is null)
        {
            return UnprocessableEntity(new
            {
                message = "The product, unit, or purchase invoice line is invalid, or the purchase quantity would be exceeded."
            });
        }

        return CreatedAtAction(nameof(GetLines), new { receiptId }, line);
    }

    [HttpPut("{receiptId:long}/lines/{lineId:long}")]
    public async Task<ActionResult<WarehouseReceiptLineDto>> UpdateLine(
        long receiptId,
        long lineId,
        [FromBody] AddWarehouseReceiptLineRequest request,
        CancellationToken cancellationToken)
    {
        var validation = ValidateLineRequest(receiptId, request);
        if (validation is not null)
            return BadRequest(new { message = validation });

        if (lineId <= 0)
            return BadRequest(new { message = "Receipt line ID must be positive." });

        var receipt = await _repository.GetByIdAsync(
            receiptId, cancellationToken);

        if (receipt is null)
            return NotFound(new { message = "Receipt was not found." });

        if (receipt.Status != "DRAFT")
            return Conflict(new { message = "Only DRAFT receipt lines can be updated." });

        var updated = await _maintenanceRepository.UpdateDraftLineAsync(
            receiptId, lineId, request, cancellationToken);

        if (updated is not null)
            return Ok(updated);

        // Recheck state to distinguish a stale draft from invalid line data.
        receipt = await _repository.GetByIdAsync(receiptId, cancellationToken);

        if (receipt is null)
            return NotFound(new { message = "Receipt was not found." });

        if (receipt.Status != "DRAFT")
            return Conflict(new { message = "The receipt is no longer a DRAFT." });

        return UnprocessableEntity(new
        {
            message = "The line, product, unit, or purchase invoice allocation is invalid."
        });
    }

    [HttpDelete("{receiptId:long}/lines/{lineId:long}")]
    public async Task<IActionResult> DeleteLine(
        long receiptId,
        long lineId,
        CancellationToken cancellationToken)
    {
        if (receiptId <= 0 || lineId <= 0)
            return BadRequest(new { message = "Receipt IDs must be positive." });

        var receipt = await _repository.GetByIdAsync(
            receiptId, cancellationToken);

        if (receipt is null)
            return NotFound(new { message = "Receipt was not found." });

        if (receipt.Status != "DRAFT")
            return Conflict(new { message = "Only DRAFT receipt lines can be deleted." });

        var deleted = await _maintenanceRepository.DeleteDraftLineAsync(
            receiptId, lineId, cancellationToken);

        if (deleted)
            return NoContent();

        receipt = await _repository.GetByIdAsync(receiptId, cancellationToken);

        if (receipt is null)
            return NotFound(new { message = "Receipt was not found." });

        if (receipt.Status != "DRAFT")
            return Conflict(new { message = "The receipt is no longer a DRAFT." });

        return NotFound(new { message = "Receipt line was not found." });
    }

    [HttpPost("{receiptId:long}/confirm")]
    public async Task<IActionResult> Confirm(
        long receiptId,
        [FromBody] ConfirmWarehouseReceiptRequest request,
        CancellationToken cancellationToken)
    {
        if (receiptId <= 0 || request is null || request.ConfirmedBy <= 0)
            return BadRequest(new { message = "Receipt ID and confirming user ID must be positive." });

        var existing = await _repository.GetByIdAsync(receiptId, cancellationToken);
        if (existing is null)
            return NotFound(new { message = "Warehouse receipt was not found." });

        if (existing.Status != "DRAFT")
            return Conflict(new { message = "Only DRAFT warehouse receipts can be confirmed." });

        WarehouseReceiptConfirmationResult? confirmation;
        try
        {
            confirmation = await _confirmationRepository.ConfirmAsync(
                receiptId, request.ConfirmedBy, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            return UnprocessableEntity(new { message = ex.Message });
        }

        if (confirmation is null)
            return Conflict(new { message = "The receipt could not be confirmed. It may no longer be a DRAFT." });

        var updated = await _repository.GetByIdAsync(receiptId, cancellationToken);
        if (updated is null)
            return NotFound();

        var allocationResults = new List<BackorderAllocationResult>();
        var allocationPendingForProductIds = new List<long>();

        // Receipt inventory is committed before allocation starts. Each product
        // allocation runs in its own transaction. If one allocation fails, the
        // confirmed receipt remains valid and that product can be retried using
        // the existing backorder allocation endpoint.
        foreach (var productId in confirmation.ProductIds)
        {
            try
            {
                var allocation = await _backorderAllocationRepository.AllocateForWarehouseAsync(
                    confirmation.WarehouseId,
                    request.ConfirmedBy,
                    productId,
                    cancellationToken);
                allocationResults.Add(allocation);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(
                    ex,
                    "Warehouse receipt {ReceiptId} was confirmed, but backorder allocation failed for product {ProductId} in warehouse {WarehouseId}.",
                    receiptId,
                    productId,
                    confirmation.WarehouseId);
                allocationPendingForProductIds.Add(productId);
            }
        }

        return Ok(new
        {
            receipt = updated,
            backorderAllocation = new
            {
                ordersUpdated = allocationResults.Sum(x => x.OrdersUpdated),
                linesAllocated = allocationResults.Sum(x => x.LinesAllocated),
                reservationLinesCreated = allocationResults.Sum(x => x.ReservationLinesCreated)
            },
            allocationPendingForProductIds
        });
    }

    private static string? ValidateLineRequest(
        long receiptId,
        AddWarehouseReceiptLineRequest request)
    {
        if (receiptId <= 0 || request.ProductId <= 0 || request.UnitId <= 0)
            return "Receipt, product, and unit IDs must be positive.";

        if (request.Quantity <= 0 ||
            request.BonusQuantity < 0 ||
            request.Discount < 0 ||
            request.PurchasePrice is < 0)
        {
            return "Quantity must be positive; bonus quantity, purchase price, and discount cannot be negative.";
        }

        if (request.SupplierLotNumber?.Length > 100)
            return "Supplier lot number cannot exceed 100 characters.";

        return null;
    }
}
