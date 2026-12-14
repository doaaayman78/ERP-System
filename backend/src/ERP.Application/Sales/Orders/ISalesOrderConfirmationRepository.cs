namespace ERP.Application.Sales.Orders;

public interface ISalesOrderConfirmationRepository
{
    Task<bool> ConfirmAsync(
        long salesOrderId,
        long confirmedBy,
        string reservationNumber,
        CancellationToken cancellationToken);
}
