using ERP.Application.Party.Suppliers;

namespace ERP.UnitTests;

public class SupplierDtoTests
{
    [Fact]
    public void SupplierFilter_DefaultsToFirstPageOfActiveSuppliers()
    {
        var filter = new SupplierFilter();

        Assert.Equal(100, filter.Limit);
        Assert.Equal(0, filter.Offset);
        Assert.False(filter.IncludeInactive);
        Assert.Null(filter.Search);
        Assert.Null(filter.Status);
    }

    [Fact]
    public void CreateSupplierRequest_DefaultsToOrganizationWithNoCreditGranted()
    {
        var request = new CreateSupplierRequest { LegalName = "Acme Trading Co." };

        Assert.Equal("ORGANIZATION", request.EntityType);
        Assert.Equal(0m, request.CreditLimit);
        Assert.Equal(0, request.PaymentTermsDays);
        Assert.False(request.AlsoCustomer);
        Assert.Equal("Acme Trading Co.", request.LegalName);
    }

    [Fact]
    public void UpdateSupplierRequest_DefaultsToActiveStatus()
    {
        var request = new UpdateSupplierRequest { LegalName = "Acme Trading Co." };

        Assert.Equal("ACTIVE", request.Status);
    }
}
