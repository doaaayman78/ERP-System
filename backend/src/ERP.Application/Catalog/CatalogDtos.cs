namespace ERP.Application.Catalog;

public sealed record ProductCatalogItemDto
{
    public long ProductId { get; init; }
    public string ProductCode { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Barcode { get; init; }
    public long[] CategoryIds { get; init; } = [];
    public string[] CategoryNames { get; init; } = [];
    public long? BrandId { get; init; }
    public string? BrandName { get; init; }
    public long? BaseUnitId { get; init; }
    public string? BaseUnitName { get; init; }
    public decimal MinimumStock { get; init; }
    public bool ExpiryRequired { get; init; }
    public bool IsActive { get; init; }
    public DateTime CreatedAt { get; init; }
    public long UnitsCount { get; init; }
    public long BarcodesCount { get; init; }
    public long SuppliersCount { get; init; }
}

public sealed record ProductCategoryDto
{
    public long CategoryId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsActive { get; init; }
    public long ProductCount { get; init; }
}

public sealed record ProductBrandDto
{
    public long BrandId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsActive { get; init; }
    public long ProductCount { get; init; }
}
