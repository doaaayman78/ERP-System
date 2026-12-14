using ERP.Application.Inventory.Stock;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory/stock")]
public sealed class StockController : ControllerBase
{
    private readonly IStockRepository _repository;

    public StockController(IStockRepository repository)
    {
        _repository = repository;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<StockBalanceDto>>> GetBalances(
        [FromQuery] long? warehouseId = null,
        [FromQuery] long? productId = null,
        [FromQuery] int limit = 50,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        if (warehouseId is <= 0 || productId is <= 0)
        {
            return BadRequest(new
            {
                message = "Warehouse ID and Product ID must be positive."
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

        var balances = await _repository.GetBalancesAsync(
            warehouseId,
            productId,
            limit,
            offset,
            cancellationToken);

        return Ok(balances);
    }
}
