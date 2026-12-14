using System.Data.Common;
using ERP.Application.Catalog;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/catalog")]
public sealed class ProductManagementController : ControllerBase
{
    private readonly IProductManagementRepository _repository;

    public ProductManagementController(IProductManagementRepository repository) => _repository = repository;

    [HttpGet("units")]
    public async Task<ActionResult<IReadOnlyList<CatalogUnitDto>>> GetUnits(
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        try { return Ok(await _repository.GetUnitsAsync(includeInactive, cancellationToken)); }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpGet("products/{productId:long}")]
    public async Task<ActionResult<ProductDetailDto>> GetProduct(
        long productId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var product = await _repository.GetProductDetailsAsync(productId, cancellationToken);
            if (product is null) return NotFound(new { message = "Product was not found." });
            return Ok(product);
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPost("products")]
    public async Task<IActionResult> CreateProduct(
        [FromBody] CreateProductRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var productId = await _repository.CreateProductAsync(request, cancellationToken);
            return CreatedAtAction(nameof(GetProduct), new { productId }, new { productId });
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPut("products/{productId:long}")]
    public async Task<IActionResult> UpdateProduct(
        long productId,
        [FromBody] UpdateProductRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await _repository.UpdateProductAsync(productId, request, cancellationToken);
            return NoContent();
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPut("products/{productId:long}/categories")]
    public async Task<IActionResult> SetProductCategories(
        long productId,
        [FromBody] SetProductCategoriesRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await _repository.SetProductCategoriesAsync(productId, request, cancellationToken);
            return NoContent();
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpGet("products/{productId:long}/units")]
    public async Task<IActionResult> GetProductUnits(long productId, CancellationToken cancellationToken = default)
    {
        try
        {
            var product = await _repository.GetProductDetailsAsync(productId, cancellationToken);
            return product is null ? NotFound(new { message = "Product was not found." }) : Ok(product.Units);
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPost("products/{productId:long}/units")]
    public async Task<IActionResult> AddProductUnit(long productId, [FromBody] UpsertProductUnitRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var id = await _repository.AddProductUnitAsync(productId, request, cancellationToken);
            return Created($"/api/v1/catalog/products/{productId}", new { productUnitId = id });
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPut("products/{productId:long}/units/{productUnitId:long}")]
    public async Task<IActionResult> UpdateProductUnit(long productId, long productUnitId, [FromBody] UpsertProductUnitRequest request, CancellationToken cancellationToken = default)
    {
        try { await _repository.UpdateProductUnitAsync(productId, productUnitId, request, cancellationToken); return NoContent(); }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpDelete("products/{productId:long}/units/{productUnitId:long}")]
    public async Task<IActionResult> DeleteProductUnit(long productId, long productUnitId, CancellationToken cancellationToken = default)
    {
        try { await _repository.DeleteProductUnitAsync(productId, productUnitId, cancellationToken); return NoContent(); }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpGet("products/{productId:long}/barcodes")]
    public async Task<IActionResult> GetProductBarcodes(long productId, CancellationToken cancellationToken = default)
    {
        try
        {
            var product = await _repository.GetProductDetailsAsync(productId, cancellationToken);
            return product is null ? NotFound(new { message = "Product was not found." }) : Ok(product.Barcodes);
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPost("products/{productId:long}/barcodes")]
    public async Task<IActionResult> AddProductBarcode(long productId, [FromBody] UpsertProductBarcodeRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var id = await _repository.AddProductBarcodeAsync(productId, request, cancellationToken);
            return Created($"/api/v1/catalog/products/{productId}", new { productBarcodeId = id });
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPut("products/{productId:long}/barcodes/{barcodeId:long}")]
    public async Task<IActionResult> UpdateProductBarcode(long productId, long barcodeId, [FromBody] UpsertProductBarcodeRequest request, CancellationToken cancellationToken = default)
    {
        try { await _repository.UpdateProductBarcodeAsync(productId, barcodeId, request, cancellationToken); return NoContent(); }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpDelete("products/{productId:long}/barcodes/{barcodeId:long}")]
    public async Task<IActionResult> DeactivateProductBarcode(long productId, long barcodeId, CancellationToken cancellationToken = default)
    {
        try { await _repository.DeactivateProductBarcodeAsync(productId, barcodeId, cancellationToken); return NoContent(); }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpGet("products/{productId:long}/suppliers")]
    public async Task<IActionResult> GetProductSuppliers(long productId, CancellationToken cancellationToken = default)
    {
        try
        {
            var product = await _repository.GetProductDetailsAsync(productId, cancellationToken);
            return product is null ? NotFound(new { message = "Product was not found." }) : Ok(product.Suppliers);
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPost("products/{productId:long}/suppliers")]
    public async Task<IActionResult> UpsertProductSupplier(long productId, [FromBody] UpsertProductSupplierRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var id = await _repository.UpsertProductSupplierAsync(productId, request, cancellationToken);
            return Ok(new { supplierProductId = id });
        }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpDelete("products/{productId:long}/suppliers/{supplierProductId:long}")]
    public async Task<IActionResult> DeactivateProductSupplier(long productId, long supplierProductId, CancellationToken cancellationToken = default)
    {
        try { await _repository.DeactivateProductSupplierAsync(productId, supplierProductId, cancellationToken); return NoContent(); }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPost("brands")]
    public async Task<IActionResult> CreateBrand([FromBody] CreateCatalogLookupRequest request, CancellationToken cancellationToken = default)
    {
        try { var id = await _repository.CreateBrandAsync(request, cancellationToken); return Ok(new { brandId = id }); }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPut("brands/{brandId:long}")]
    public async Task<IActionResult> UpdateBrand(long brandId, [FromBody] UpdateCatalogLookupRequest request, CancellationToken cancellationToken = default)
    {
        try { await _repository.UpdateBrandAsync(brandId, request, cancellationToken); return NoContent(); }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPost("categories")]
    public async Task<IActionResult> CreateCategory([FromBody] CreateCatalogLookupRequest request, CancellationToken cancellationToken = default)
    {
        try { var id = await _repository.CreateCategoryAsync(request, cancellationToken); return Ok(new { categoryId = id }); }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPut("categories/{categoryId:long}")]
    public async Task<IActionResult> UpdateCategory(long categoryId, [FromBody] UpdateCatalogLookupRequest request, CancellationToken cancellationToken = default)
    {
        try { await _repository.UpdateCategoryAsync(categoryId, request, cancellationToken); return NoContent(); }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPost("units")]
    public async Task<IActionResult> CreateUnit([FromBody] CreateCatalogLookupRequest request, CancellationToken cancellationToken = default)
    {
        try { var id = await _repository.CreateUnitAsync(request, cancellationToken); return Ok(new { unitId = id }); }
        catch (Exception ex) { return MapException(ex); }
    }

    [HttpPut("units/{unitId:long}")]
    public async Task<IActionResult> UpdateUnit(long unitId, [FromBody] UpdateCatalogLookupRequest request, CancellationToken cancellationToken = default)
    {
        try { await _repository.UpdateUnitAsync(unitId, request, cancellationToken); return NoContent(); }
        catch (Exception ex) { return MapException(ex); }
    }

    private ActionResult MapException(Exception exception)
    {
        if (exception is ArgumentException) return BadRequest(new { message = exception.Message });
        if (exception is KeyNotFoundException) return NotFound(new { message = exception.Message });
        if (exception is InvalidOperationException) return Conflict(new { message = exception.Message });
        if (exception is DbException) return Conflict(new { message = "The database rejected the change. Check unique values and referenced records." });
        return Problem(title: "Catalog operation failed", detail: exception.Message, statusCode: 500);
    }
}
