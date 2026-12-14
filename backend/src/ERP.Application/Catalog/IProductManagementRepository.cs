namespace ERP.Application.Catalog;

public interface IProductManagementRepository
{
    Task<IReadOnlyList<CatalogUnitDto>> GetUnitsAsync(bool includeInactive, CancellationToken cancellationToken);
    Task<ProductDetailDto?> GetProductDetailsAsync(long productId, CancellationToken cancellationToken);
    Task<long> CreateProductAsync(CreateProductRequest request, CancellationToken cancellationToken);
    Task UpdateProductAsync(long productId, UpdateProductRequest request, CancellationToken cancellationToken);
    Task SetProductCategoriesAsync(long productId, SetProductCategoriesRequest request, CancellationToken cancellationToken);

    Task<long> AddProductUnitAsync(long productId, UpsertProductUnitRequest request, CancellationToken cancellationToken);
    Task UpdateProductUnitAsync(long productId, long productUnitId, UpsertProductUnitRequest request, CancellationToken cancellationToken);
    Task DeleteProductUnitAsync(long productId, long productUnitId, CancellationToken cancellationToken);

    Task<long> AddProductBarcodeAsync(long productId, UpsertProductBarcodeRequest request, CancellationToken cancellationToken);
    Task UpdateProductBarcodeAsync(long productId, long barcodeId, UpsertProductBarcodeRequest request, CancellationToken cancellationToken);
    Task DeactivateProductBarcodeAsync(long productId, long barcodeId, CancellationToken cancellationToken);

    Task<long> UpsertProductSupplierAsync(long productId, UpsertProductSupplierRequest request, CancellationToken cancellationToken);
    Task DeactivateProductSupplierAsync(long productId, long supplierProductId, CancellationToken cancellationToken);

    Task<long> CreateBrandAsync(CreateCatalogLookupRequest request, CancellationToken cancellationToken);
    Task UpdateBrandAsync(long brandId, UpdateCatalogLookupRequest request, CancellationToken cancellationToken);
    Task<long> CreateCategoryAsync(CreateCatalogLookupRequest request, CancellationToken cancellationToken);
    Task UpdateCategoryAsync(long categoryId, UpdateCatalogLookupRequest request, CancellationToken cancellationToken);
    Task<long> CreateUnitAsync(CreateCatalogLookupRequest request, CancellationToken cancellationToken);
    Task UpdateUnitAsync(long unitId, UpdateCatalogLookupRequest request, CancellationToken cancellationToken);
}
