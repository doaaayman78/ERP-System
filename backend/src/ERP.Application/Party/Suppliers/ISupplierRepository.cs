namespace ERP.Application.Party.Suppliers;

public interface ISupplierRepository
{
    Task<IReadOnlyList<SupplierListItemDto>> GetAllAsync(
        SupplierFilter filter,
        CancellationToken cancellationToken);

    Task<SupplierDetailDto?> GetByIdAsync(
        long supplierId,
        CancellationToken cancellationToken);

    Task<long> CreateAsync(
        CreateSupplierRequest request,
        CancellationToken cancellationToken);

    Task UpdateAsync(
        long supplierId,
        UpdateSupplierRequest request,
        CancellationToken cancellationToken);

    Task SetCreditLimitAsync(
        long supplierId,
        SetSupplierCreditLimitRequest request,
        CancellationToken cancellationToken);

    Task SetPaymentTermsAsync(
        long supplierId,
        SetSupplierPaymentTermsRequest request,
        CancellationToken cancellationToken);

    Task<decimal> GetBalanceAsync(
        long supplierId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<SupplierTransactionDto>> GetTransactionsAsync(
        long supplierId,
        CancellationToken cancellationToken);
}
