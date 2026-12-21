using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace ERP.IntegrationTests;

/// <summary>
/// End-to-end tests that exercise the Suppliers API through real HTTP calls
/// against a real PostgreSQL database (see database/schema.sql).
///
/// These tests read the same Database:* configuration keys as the API
/// (Database__Host, Database__Port, Database__Name, Database__Username,
/// Database__Password). Point them at a disposable/test database before
/// running "dotnet test" - see TESTING_SUPPLIERS.md for setup steps.
/// </summary>
public sealed class SuppliersApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly WebApplicationFactory<Program> _factory;

    public SuppliersApiTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configBuilder) =>
            {
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:Host"] = Environment.GetEnvironmentVariable("Database__Host") ?? "localhost",
                    ["Database:Port"] = Environment.GetEnvironmentVariable("Database__Port") ?? "5432",
                    ["Database:Name"] = Environment.GetEnvironmentVariable("Database__Name") ?? "erp",
                    ["Database:Username"] = Environment.GetEnvironmentVariable("Database__Username") ?? "erp_app",
                    ["Database:Password"] = Environment.GetEnvironmentVariable("Database__Password")
                        ?? throw new InvalidOperationException(
                            "Set the Database__Password environment variable to a reachable test database before running integration tests."),
                });
            });
        });
    }

    [Fact]
    public async Task CreateThenReadSupplier_ReturnsConsistentData()
    {
        var client = _factory.CreateClient();
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..8];

        var createResponse = await client.PostAsJsonAsync("/api/v1/suppliers", new
        {
            entityType = "ORGANIZATION",
            legalName = $"Integration Test Supplier {uniqueSuffix}",
            displayName = $"ITS {uniqueSuffix}",
            phone = "+20-100-000-0000",
            email = $"its-{uniqueSuffix}@example.test",
            creditLimit = 25000,
            paymentTermsDays = 30,
        });

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<CreatedSupplier>(JsonOptions);
        Assert.NotNull(created);
        Assert.True(created!.SupplierId > 0);

        var getResponse = await client.GetAsync($"/api/v1/suppliers/{created.SupplierId}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var detail = await getResponse.Content.ReadFromJsonAsync<SupplierDetail>(JsonOptions);
        Assert.NotNull(detail);
        Assert.Equal($"Integration Test Supplier {uniqueSuffix}", detail!.LegalName);
        Assert.Equal(25000m, detail.CreditLimit);
        Assert.Equal(30, detail.PaymentTermsDays);
        Assert.Equal("ACTIVE", detail.Status);

        var setCreditLimitResponse = await client.PutAsJsonAsync(
            $"/api/v1/suppliers/{created.SupplierId}/credit-limit",
            new { creditLimit = 40000 });
        Assert.Equal(HttpStatusCode.NoContent, setCreditLimitResponse.StatusCode);

        var balanceResponse = await client.GetAsync($"/api/v1/suppliers/{created.SupplierId}/balance");
        Assert.Equal(HttpStatusCode.OK, balanceResponse.StatusCode);

        var transactionsResponse = await client.GetAsync($"/api/v1/suppliers/{created.SupplierId}/transactions");
        Assert.Equal(HttpStatusCode.OK, transactionsResponse.StatusCode);

        var listResponse = await client.GetAsync($"/api/v1/suppliers?search={uniqueSuffix}");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var list = await listResponse.Content.ReadFromJsonAsync<List<SupplierListItem>>(JsonOptions);
        Assert.NotNull(list);
        Assert.Contains(list!, item => item.SupplierId == created.SupplierId);
    }

    [Fact]
    public async Task CreateSupplier_WithBlankLegalName_ReturnsBadRequest()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/suppliers", new
        {
            entityType = "ORGANIZATION",
            legalName = "",
            creditLimit = 0,
            paymentTermsDays = 0,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetSupplier_WithUnknownId_ReturnsNotFound()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/suppliers/999999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private sealed record CreatedSupplier(long SupplierId);

    private sealed record SupplierDetail(
        long SupplierId,
        string EntityCode,
        string LegalName,
        string Status,
        decimal CreditLimit,
        int PaymentTermsDays);

    private sealed record SupplierListItem(long SupplierId, string Name);
}
