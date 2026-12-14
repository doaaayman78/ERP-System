namespace ERP.Application.Catalog;

public sealed record CatalogUnitDto
{
    public long UnitId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed record ProductUnitDto
{
    public long ProductUnitId { get; init; }
    public long ProductId { get; init; }
    public long UnitId { get; init; }
    public string UnitCode { get; init; } = "";
    public string UnitName { get; init; } = "";
    public decimal ConversionFactor { get; init; }
    public bool IsBaseUnit { get; init; }
    public bool IsDefaultPurchaseUnit { get; init; }
    public bool IsDefaultSalesUnit { get; init; }
}

public sealed record ProductBarcodeDto
{
    public long ProductBarcodeId { get; init; }
    public long ProductId { get; init; }
    public long? ProductUnitId { get; init; }
    public string Barcode { get; init; } = "";
    public string BarcodeType { get; init; } = "OTHER";
    public bool IsPrimary { get; init; }
    public bool IsActive { get; init; }
    public string Source { get; init; } = "MANUAL";
}

public sealed record ProductSupplierDto
{
    public long SupplierProductId { get; init; }
    public long SupplierId { get; init; }
    public string SupplierName { get; init; } = "";
    public long ProductId { get; init; }
    public string? SupplierProductCode { get; init; }
    public string? SupplierProductName { get; init; }
    public decimal? LastPurchasePrice { get; init; }
    public int? LeadTimeDays { get; init; }
    public bool IsPreferred { get; init; }
    public bool IsActive { get; init; }
}

public sealed record ProductDetailDto
{
    public ProductCatalogItemDto Product { get; init; } = new();
    public IReadOnlyList<ProductUnitDto> Units { get; init; } = [];
    public IReadOnlyList<ProductBarcodeDto> Barcodes { get; init; } = [];
    public IReadOnlyList<ProductCategoryDto> Categories { get; init; } = [];
    public IReadOnlyList<ProductSupplierDto> Suppliers { get; init; } = [];
}

public sealed record CreateProductRequest
{
    public string ProductCode { get; init; } = "";
    public string Name { get; init; } = "";
    public long BrandId { get; init; }
    public long BaseUnitId { get; init; }
    public decimal MinimumStock { get; init; }
    public bool ExpiryRequired { get; init; }
    public long[] CategoryIds { get; init; } = [];
    public long? PrimaryCategoryId { get; init; }
    public string? PrimaryBarcode { get; init; }
    public string PrimaryBarcodeType { get; init; } = "OTHER";
}

public sealed record UpdateProductRequest
{
    public string ProductCode { get; init; } = "";
    public string Name { get; init; } = "";
    public long BrandId { get; init; }
    public decimal MinimumStock { get; init; }
    public bool ExpiryRequired { get; init; }
    public bool IsActive { get; init; } = true;
}

public sealed record SetProductCategoriesRequest
{
    public long[] CategoryIds { get; init; } = [];
    public long? PrimaryCategoryId { get; init; }
}

public sealed record UpsertProductUnitRequest
{
    public long UnitId { get; init; }
    public decimal ConversionFactor { get; init; }
    public bool IsDefaultPurchaseUnit { get; init; }
    public bool IsDefaultSalesUnit { get; init; }
}

public sealed record UpsertProductBarcodeRequest
{
    public long? ProductUnitId { get; init; }
    public string Barcode { get; init; } = "";
    public string BarcodeType { get; init; } = "OTHER";
    public bool IsPrimary { get; init; }
}

public sealed record UpsertProductSupplierRequest
{
    public long SupplierId { get; init; }
    public string? SupplierProductCode { get; init; }
    public string? SupplierProductName { get; init; }
    public decimal? LastPurchasePrice { get; init; }
    public int? LeadTimeDays { get; init; }
    public bool IsPreferred { get; init; }
    public bool IsActive { get; init; } = true;
}

public sealed record CreateCatalogLookupRequest
{
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsActive { get; init; } = true;
}

public sealed record UpdateCatalogLookupRequest
{
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsActive { get; init; } = true;
}
