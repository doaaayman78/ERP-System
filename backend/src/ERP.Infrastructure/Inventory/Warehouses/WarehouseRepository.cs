using Microsoft.EntityFrameworkCore;
using System.Data;
using ERP.Application.Inventory.Warehouses;
using ERP.Infrastructure.Persistence;

namespace ERP.Infrastructure.Inventory.Warehouses;

public sealed class WarehouseRepository : IWarehouseRepository
{
    private readonly ErpDbContext _db;

    public WarehouseRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<WarehouseDto>> GetAllAsync(
        bool includeInactive,
        CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;

        if (shouldClose)
        {
            await _db.Database.OpenConnectionAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();

            command.CommandText = """
                SELECT
                    warehouse_id,
                    code,
                    name,
                    address,
                    manager_user_id,
                    is_active,
                    created_at
                FROM inventory.warehouses
                WHERE (@include_inactive = TRUE OR is_active = TRUE)
                ORDER BY warehouse_id;
                """;

            var parameter = command.CreateParameter();
            parameter.ParameterName = "include_inactive";
            parameter.Value = includeInactive;
            command.Parameters.Add(parameter);

            var warehouses = new List<WarehouseDto>();

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            var warehouseIdOrdinal = reader.GetOrdinal("warehouse_id");
            var codeOrdinal = reader.GetOrdinal("code");
            var nameOrdinal = reader.GetOrdinal("name");
            var addressOrdinal = reader.GetOrdinal("address");
            var managerOrdinal = reader.GetOrdinal("manager_user_id");
            var activeOrdinal = reader.GetOrdinal("is_active");
            var createdAtOrdinal = reader.GetOrdinal("created_at");

            while (await reader.ReadAsync(cancellationToken))
            {
                warehouses.Add(new WarehouseDto
                {
                    WarehouseId = reader.GetInt64(warehouseIdOrdinal),
                    Code = reader.GetString(codeOrdinal),
                    Name = reader.GetString(nameOrdinal),
                    Address = reader.IsDBNull(addressOrdinal)
                        ? null
                        : reader.GetString(addressOrdinal),
                    ManagerUserId = reader.IsDBNull(managerOrdinal)
                        ? null
                        : reader.GetInt64(managerOrdinal),
                    IsActive = reader.GetBoolean(activeOrdinal),
                    CreatedAt = reader.GetDateTime(createdAtOrdinal)
                });
            }

            return warehouses;
        }
        finally
        {
            if (shouldClose)
            {
                await _db.Database.CloseConnectionAsync();
            }
        }
    }
}
