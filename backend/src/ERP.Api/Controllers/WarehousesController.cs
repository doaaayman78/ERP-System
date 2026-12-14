using ERP.Application.Inventory.Warehouses;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory/warehouses")]
public sealed class WarehousesController : ControllerBase
{
    private readonly IWarehouseRepository _warehouseRepository;

    public WarehousesController(IWarehouseRepository warehouseRepository)
    {
        _warehouseRepository = warehouseRepository;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<WarehouseDto>>> GetAll(
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        var warehouses = await _warehouseRepository.GetAllAsync(
            includeInactive,
            cancellationToken);

        return Ok(warehouses);
    }
}
