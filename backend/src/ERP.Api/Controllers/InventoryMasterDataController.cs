using System.Data.Common;
using ERP.Application.Inventory.Operations;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventory")]
public sealed class InventoryMasterDataController : ControllerBase
{
    private readonly IInventoryOperationsRepository _repository;
    public InventoryMasterDataController(IInventoryOperationsRepository repository) => _repository = repository;

    [HttpPost("warehouses")]
    public async Task<IActionResult> CreateWarehouse([FromBody] WarehouseUpsertRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name) || request.PerformedBy <= 0)
            return BadRequest(new { message = "Warehouse code, name, and performing user are required." });
        try
        {
            var id = await _repository.CreateWarehouseAsync(request, cancellationToken);
            return Created("/api/v1/inventory/warehouses", new { warehouseId = id });
        }
        catch (InvalidOperationException ex) { return UnprocessableEntity(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPut("warehouses/{warehouseId:long}")]
    public async Task<IActionResult> UpdateWarehouse(long warehouseId, [FromBody] WarehouseUpsertRequest request, CancellationToken cancellationToken)
    {
        if (warehouseId <= 0 || string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name) || request.PerformedBy <= 0)
            return BadRequest(new { message = "Warehouse ID, code, name, and performing user are required." });
        try
        {
            var changed = await _repository.UpdateWarehouseAsync(warehouseId, request, cancellationToken);
            return changed ? NoContent() : NotFound();
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("warehouses/{warehouseId:long}/locations")]
    public async Task<IActionResult> CreateLocation(long warehouseId, [FromBody] StorageLocationUpsertRequest request, CancellationToken cancellationToken)
    {
        if (warehouseId <= 0 || string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name) || request.PerformedBy <= 0)
            return BadRequest(new { message = "Warehouse ID, location code, name, and performing user are required." });
        try
        {
            var id = await _repository.CreateLocationAsync(warehouseId, request, cancellationToken);
            return Created($"/api/v1/inventory/warehouses/{warehouseId}/locations", new { locationId = id, warehouseId });
        }
        catch (InvalidOperationException ex) { return UnprocessableEntity(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPut("warehouses/{warehouseId:long}/locations/{locationId:long}")]
    public async Task<IActionResult> UpdateLocation(long warehouseId, long locationId, [FromBody] StorageLocationUpsertRequest request, CancellationToken cancellationToken)
    {
        if (warehouseId <= 0 || locationId <= 0 || string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name) || request.PerformedBy <= 0)
            return BadRequest(new { message = "Warehouse ID, location ID, code, name, and performing user are required." });
        try
        {
            var changed = await _repository.UpdateLocationAsync(warehouseId, locationId, request, cancellationToken);
            return changed ? NoContent() : NotFound();
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (DbException ex) { return Conflict(new { message = ex.Message }); }
    }
}
