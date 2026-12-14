using ERP.Application.Sales.Orders;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/sales/backorders")]
public sealed class BackordersController : ControllerBase
{
    private readonly IBackorderAllocationRepository _repository;

    public BackordersController(IBackorderAllocationRepository repository)
    {
        _repository = repository;
    }

    [HttpPost("allocate")]
    public async Task<ActionResult<BackorderAllocationResult>> Allocate(
        [FromBody] BackorderAllocationRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null || request.WarehouseId <= 0 || request.AllocatedBy <= 0 ||
            (request.ProductId.HasValue && request.ProductId.Value <= 0))
        {
            return BadRequest(new
            {
                message = "Warehouse ID, allocating user ID, and any supplied product ID must be positive."
            });
        }

        try
        {
            var result = await _repository.AllocateForWarehouseAsync(
                request.WarehouseId,
                request.AllocatedBy,
                request.ProductId,
                cancellationToken);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return UnprocessableEntity(new { message = ex.Message });
        }
    }
}
