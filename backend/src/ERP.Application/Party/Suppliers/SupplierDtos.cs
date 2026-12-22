namespace ERP.Application.Party.Suppliers;

public sealed record SupplierListItemDto
{
    public long SupplierId { get; init; }
    public string EntityCode { get; init; } = "";
    public string Name { get; init; } = "";
    public string? DisplayName { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string Status { get; init; } = "ACTIVE";
    public decimal CreditLimit { get; init; }
    public int PaymentTermsDays { get; init; }
    public decimal Balance { get; init; }
    public DateTime CreatedAt { get; init; }
}

public sealed record SupplierDetailDto
{
    public long SupplierId { get; init; }
    public string EntityCode { get; init; } = "";
    public string EntityType { get; init; } = "ORGANIZATION";
    public string LegalName { get; init; } = "";
    public string? DisplayName { get; init; }
    public string Name { get; init; } = "";
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? Address { get; init; }
    public string? TaxNumber { get; init; }
    public string? CommercialRegistrationNumber { get; init; }
    public string? Notes { get; init; }
    public string Status { get; init; } = "ACTIVE";
    public decimal CreditLimit { get; init; }
    public int PaymentTermsDays { get; init; }
    public decimal Balance { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public bool IsAlsoCustomer { get; init; }
}

public sealed record SupplierTransactionDto
{
    public DateTime StatementDate { get; init; }
    public string Reference { get; init; } = "";
    public string EntryType { get; init; } = "";
    public decimal Amount { get; init; }
}

public sealed record SupplierFilter
{
    public string? Search { get; init; }
    public string? Status { get; init; }
    public bool IncludeInactive { get; init; }
    public int Limit { get; init; } = 100;
    public int Offset { get; init; }
}

public sealed record CreateSupplierRequest
{
    public string? EntityCode { get; init; }
    public string EntityType { get; init; } = "ORGANIZATION";
    public string LegalName { get; init; } = "";
    public string? DisplayName { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? Address { get; init; }
    public string? TaxNumber { get; init; }
    public string? CommercialRegistrationNumber { get; init; }
    public string? Notes { get; init; }
    public decimal CreditLimit { get; init; }
    public int PaymentTermsDays { get; init; }
    public bool AlsoCustomer { get; init; }
}

public sealed record UpdateSupplierRequest
{
    public string LegalName { get; init; } = "";
    public string? DisplayName { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? Address { get; init; }
    public string? TaxNumber { get; init; }
    public string? CommercialRegistrationNumber { get; init; }
    public string? Notes { get; init; }
    public string Status { get; init; } = "ACTIVE";
}

public sealed record SetSupplierCreditLimitRequest
{
    public decimal CreditLimit { get; init; }
}

public sealed record SetSupplierPaymentTermsRequest
{
    public int PaymentTermsDays { get; init; }
}
