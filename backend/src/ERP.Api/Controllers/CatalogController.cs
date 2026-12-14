using ERP.Application.Catalog;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/v1/catalog")]
public sealed class CatalogController : ControllerBase
{
    private readonly ICatalogRepository _repository;

    public CatalogController(ICatalogRepository repository)
    {
        _repository = repository;
    }

    [HttpGet("products")]
    public async Task<ActionResult<IReadOnlyList<ProductCatalogItemDto>>> GetProducts(
        [FromQuery] string? search = null,
        [FromQuery] long? categoryId = null,
        [FromQuery] long? brandId = null,
        [FromQuery] bool includeInactive = false,
        [FromQuery] int limit = 50,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        if (categoryId is <= 0 || brandId is <= 0)
        {
            return BadRequest(new
            {
                message = "Category ID and Brand ID must be positive."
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

        if (search?.Length > 100)
        {
            return BadRequest(new
            {
                message = "Search text cannot exceed 100 characters."
            });
        }

        var products = await _repository.GetProductsAsync(
            search,
            categoryId,
            brandId,
            includeInactive,
            limit,
            offset,
            cancellationToken);

        return Ok(products);
    }

    [HttpGet("categories")]
    public async Task<ActionResult<IReadOnlyList<ProductCategoryDto>>> GetCategories(
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        var categories = await _repository.GetCategoriesAsync(
            includeInactive,
            cancellationToken);

        return Ok(categories);
    }

    [HttpGet("brands")]
    public async Task<ActionResult<IReadOnlyList<ProductBrandDto>>> GetBrands(
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        var brands = await _repository.GetBrandsAsync(
            includeInactive,
            cancellationToken);

        return Ok(brands);
    }
}
