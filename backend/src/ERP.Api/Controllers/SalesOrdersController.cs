using ERP.Application.Sales.Orders;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/sales/orders")]
public sealed class SalesOrdersController : ControllerBase
{
    private static readonly HashSet<string> AllowedSaleTypes =
    [
        "RETAIL",
        "WHOLESALE"
    ];

    private readonly ISalesOrderRepository _repository;
    private readonly ISalesOrderConfirmationRepository _confirmationRepository;
    private readonly ISalesOrderFulfillmentRepository _fulfillmentRepository;
    private readonly ISalesOrderCancellationRepository _cancellationRepository;
    private readonly IBackorderAllocationRepository _backorderAllocationRepository;
    private readonly ILogger<SalesOrdersController> _logger;

    public SalesOrdersController(
        ISalesOrderRepository repository,
        ISalesOrderConfirmationRepository confirmationRepository,
        ISalesOrderFulfillmentRepository fulfillmentRepository,
        ISalesOrderCancellationRepository cancellationRepository,
        IBackorderAllocationRepository backorderAllocationRepository,
        ILogger<SalesOrdersController> logger)
    {
        _repository = repository;
        _confirmationRepository = confirmationRepository;
        _fulfillmentRepository = fulfillmentRepository;
        _cancellationRepository = cancellationRepository;
        _backorderAllocationRepository = backorderAllocationRepository;
        _logger = logger;
    }

    [HttpPost]
    public async Task<ActionResult<SalesOrderDto>> CreateDraft(
        [FromBody] CreateSalesOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (request.CustomerId <= 0 ||
            request.WarehouseId <= 0 ||
            request.CreatedBy <= 0)
        {
            return BadRequest(new
            {
                message = "Customer, warehouse, and user IDs must be positive."
            });
        }

        if (string.IsNullOrWhiteSpace(request.SaleType))
        {
            return BadRequest(new { message = "Sale type is required." });
        }

        var saleType = request.SaleType.Trim().ToUpperInvariant();

        if (!AllowedSaleTypes.Contains(saleType))
        {
            return BadRequest(new
            {
                message = "Sale type must be RETAIL or WHOLESALE."
            });
        }

        var normalizedRequest = request with { SaleType = saleType };

        var orderNumber =
            $"SO-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}";

        var order = await _repository.CreateDraftAsync(
            normalizedRequest,
            orderNumber,
            cancellationToken);

        if (order is null)
        {
            return UnprocessableEntity(new
            {
                message = "Customer, warehouse, or user is invalid or inactive."
            });
        }

        return CreatedAtAction(
            nameof(GetById),
            new { salesOrderId = order.SalesOrderId },
            order);
    }

    [HttpGet("{salesOrderId:long}")]
    public async Task<ActionResult<SalesOrderDto>> GetById(
        long salesOrderId,
        CancellationToken cancellationToken)
    {
        if (salesOrderId <= 0)
            return BadRequest(new { message = "Sales order ID must be positive." });

        var order = await _repository.GetByIdAsync(
            salesOrderId, cancellationToken);

        if (order is null)
            return NotFound();

        return Ok(order);
    }

    [HttpPost("{salesOrderId:long}/lines")]
    public async Task<ActionResult<SalesOrderLineDto>> AddLine(
        long salesOrderId,
        [FromBody] AddSalesOrderLineRequest request,
        CancellationToken cancellationToken)
    {
        if (salesOrderId <= 0 ||
            request.ProductId <= 0 ||
            request.UnitId <= 0 ||
            request.Quantity <= 0)
        {
            return BadRequest(new
            {
                message = "Order ID, product ID, unit ID, and quantity must be positive."
            });
        }

        var order = await _repository.GetByIdAsync(
            salesOrderId, cancellationToken);

        if (order is null)
            return NotFound(new { message = "Sales order was not found." });

        if (order.Status != "DRAFT")
        {
            return Conflict(new
            {
                message = "Products can only be added to a DRAFT sales order."
            });
        }

        var line = await _repository.AddDraftLineAsync(
            salesOrderId, request, cancellationToken);

        if (line is null)
        {
            return UnprocessableEntity(new
            {
                message = "Product, sales unit, or effective selling price is invalid or unavailable."
            });
        }

        return CreatedAtAction(
            nameof(GetById),
            new { salesOrderId },
            line);
    }

    [HttpPost("{salesOrderId:long}/fulfill")]
    public async Task<ActionResult<SalesOrderDto>> Fulfill(
        long salesOrderId,
        [FromBody] FulfillSalesOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (salesOrderId <= 0 ||
            request is null ||
            request.FulfilledBy <= 0 ||
            request.Lines is null ||
            request.Lines.Count == 0 ||
            request.Lines.Any(x =>
                x.SalesOrderLineId <= 0 || x.Quantity <= 0) ||
            request.Lines.Select(x => x.SalesOrderLineId).Distinct().Count()
                != request.Lines.Count)
        {
            return BadRequest(new
            {
                message = "Order ID, fulfilling user, unique order line IDs, and positive quantities are required."
            });
        }

        var existing = await _repository.GetByIdAsync(
            salesOrderId, cancellationToken);

        if (existing is null)
            return NotFound(new { message = "Sales order was not found." });

        try
        {
            var fulfilled = await _fulfillmentRepository.FulfillAsync(
                salesOrderId, request, cancellationToken);

            if (!fulfilled)
            {
                return Conflict(new
                {
                    message = "The order could not be fulfilled. Check its status, active user, reservation, and reserved quantities."
                });
            }
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }

        var updated = await _repository.GetByIdAsync(
            salesOrderId, cancellationToken);

        return updated is null ? NotFound() : Ok(updated);
    }

    [HttpPost("{salesOrderId:long}/cancel")]
    public async Task<ActionResult<SalesOrderDto>> Cancel(
        long salesOrderId,
        [FromBody] CancelSalesOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (salesOrderId <= 0 || request is null || request.CancelledBy <= 0)
        {
            return BadRequest(new
            {
                message = "Sales order ID and cancelling user ID must be positive."
            });
        }

        var existing = await _repository.GetByIdAsync(
            salesOrderId, cancellationToken);

        if (existing is null)
            return NotFound(new { message = "Sales order was not found." });

        try
        {
            var cancelled = await _cancellationRepository.CancelAsync(
                salesOrderId, request, cancellationToken);

            if (!cancelled)
            {
                return Conflict(new
                {
                    message = "The order could not be cancelled. Check its status, active user, and reservation state."
                });
            }
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }

        // Cancellation has committed. Reallocate newly available stock to older FIFO backorders.
        // Allocation failure does not undo the completed cancellation; the explicit backorder endpoint can retry.
        try
        {
            var allocation = await _backorderAllocationRepository.AllocateForWarehouseAsync(
                existing.WarehouseId,
                request.CancelledBy,
                productId: null,
                cancellationToken);

            _logger.LogInformation(
                "Backorder reallocation after cancelling order {SalesOrderId}: {OrdersUpdated} orders, {LinesAllocated} lines, {ReservationLinesCreated} reservation lines.",
                salesOrderId,
                allocation.OrdersUpdated,
                allocation.LinesAllocated,
                allocation.ReservationLinesCreated);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Sales order {SalesOrderId} was cancelled, but automatic backorder reallocation failed. Retry through POST /api/v1/sales/backorders/allocate.",
                salesOrderId);
        }

        var updated = await _repository.GetByIdAsync(
            salesOrderId, cancellationToken);

        return updated is null ? NotFound() : Ok(updated);
    }

    [HttpPost("{salesOrderId:long}/confirm")]
    public async Task<ActionResult<SalesOrderDto>> Confirm(
        long salesOrderId,
        [FromBody] ConfirmSalesOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (salesOrderId <= 0 || request.ConfirmedBy <= 0)
        {
            return BadRequest(new
            {
                message = "Sales order ID and confirming user ID must be positive."
            });
        }

        var existing = await _repository.GetByIdAsync(
            salesOrderId, cancellationToken);

        if (existing is null)
            return NotFound(new { message = "Sales order was not found." });

        if (existing.Status != "DRAFT")
        {
            return Conflict(new
            {
                message = "Only DRAFT sales orders can be confirmed."
            });
        }

        var reservationNumber =
            $"RS-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}";

        var confirmed = await _confirmationRepository.ConfirmAsync(
            salesOrderId,
            request.ConfirmedBy,
            reservationNumber,
            cancellationToken);

        if (!confirmed)
        {
            return Conflict(new
            {
                message = "The order could not be confirmed. Check its status, customer, warehouse, user, and order lines."
            });
        }

        var updated = await _repository.GetByIdAsync(
            salesOrderId, cancellationToken);

        return updated is null ? NotFound() : Ok(updated);
    }
}
