using ERP.Application.Inventory.Locations;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory/warehouses/{warehouseId:long}/locations")]
public sealed class StorageLocationsController : ControllerBase
{
    private readonly IStorageLocationRepository _repository;

    public StorageLocationsController(IStorageLocationRepository repository)
    {
        _repository = repository;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<StorageLocationDto>>> GetByWarehouse(
        long warehouseId,
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        if (warehouseId <= 0)
        {
            return BadRequest(new
            {
                message = "Warehouse ID must be greater than zero."
            });
        }

        var locations = await _repository.GetByWarehouseIdAsync(
            warehouseId,
            includeInactive,
            cancellationToken);

        return Ok(locations);
    }
}
