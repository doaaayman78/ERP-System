namespace ERP.Application.Catalog;

public interface ICatalogRepository
{
    Task<IReadOnlyList<ProductCatalogItemDto>> GetProductsAsync(
        string? search,
        long? categoryId,
        long? brandId,
        bool includeInactive,
        int limit,
        int offset,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ProductCategoryDto>> GetCategoriesAsync(
        bool includeInactive,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ProductBrandDto>> GetBrandsAsync(
        bool includeInactive,
        CancellationToken cancellationToken);
}
