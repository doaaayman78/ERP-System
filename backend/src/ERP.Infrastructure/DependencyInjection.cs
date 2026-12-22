using ERP.Application.Inventory.Batches;
using ERP.Application.Inventory.Locations;
using ERP.Application.Inventory.Receipts;
using ERP.Application.Inventory.Stock;
using ERP.Application.Inventory.Warehouses;
using ERP.Application.Inventory.Insights;
using ERP.Application.Inventory.Operations;
using ERP.Application.Sales.Orders;
using ERP.Application.Catalog;
using ERP.Application.Party.Suppliers;

using ERP.Infrastructure.Inventory.Batches;
using ERP.Infrastructure.Inventory.Locations;
using ERP.Infrastructure.Inventory.Receipts;
using ERP.Infrastructure.Inventory.Stock;
using ERP.Infrastructure.Inventory.Warehouses;
using ERP.Infrastructure.Inventory.Insights;
using ERP.Infrastructure.Inventory.Operations;
using ERP.Infrastructure.Sales.Orders;
using ERP.Infrastructure.Catalog;
using ERP.Infrastructure.Party.Suppliers;
using ERP.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ERP.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        string Required(string key) =>
            configuration[key] is { Length: > 0 } value
                ? value
                : throw new InvalidOperationException(
                    $"Missing configuration: {key}");

        if (!int.TryParse(configuration["Database:Port"], out var port))
        {
            throw new InvalidOperationException(
                "Database:Port must be a valid number.");
        }

        var connectionString = new NpgsqlConnectionStringBuilder
        {
            Host = Required("Database:Host"),
            Port = port,
            Database = Required("Database:Name"),
            Username = Required("Database:Username"),
            Password = Required("Database:Password")
        }.ConnectionString;

        services.AddDbContext<ErpDbContext>(options =>
            options.UseNpgsql(connectionString));

        services.AddScoped<IWarehouseRepository, WarehouseRepository>();
        services.AddScoped<ICatalogRepository, CatalogRepository>();
        services.AddScoped<IProductManagementRepository, ProductManagementRepository>();
        services.AddScoped<IInventoryInsightsRepository, InventoryInsightsRepository>();
        services.AddScoped<IInventoryOperationsRepository, InventoryOperationsRepository>();
        services.AddScoped<IStorageLocationRepository, StorageLocationRepository>();
        services.AddScoped<IStockRepository, StockRepository>();
        services.AddScoped<ISalesOrderRepository, SalesOrderRepository>();
        services.AddScoped<ISalesOrderConfirmationRepository, SalesOrderConfirmationRepository>();
        services.AddScoped<ISalesOrderFulfillmentRepository, SalesOrderFulfillmentRepository>();
        services.AddScoped<ISalesOrderCancellationRepository, SalesOrderCancellationRepository>();
        services.AddScoped<IBackorderAllocationRepository, BackorderAllocationRepository>();
        services.AddScoped<IBatchRepository, BatchRepository>();

        services.AddScoped<IWarehouseReceiptRepository, WarehouseReceiptRepository>();
        services.AddScoped<IWarehouseReceiptLineRepository, WarehouseReceiptLineRepository>();
        services.AddScoped<IWarehouseReceiptLineMaintenanceRepository, WarehouseReceiptLineMaintenanceRepository>();
        services.AddScoped<IWarehouseReceiptConfirmationRepository, WarehouseReceiptConfirmationRepository>();

        services.AddScoped<ISupplierRepository, SupplierRepository>();

        return services;
    }
}
