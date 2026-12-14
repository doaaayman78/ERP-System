using System.Data;
using ERP.Application.Inventory.Locations;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Inventory.Locations;

public sealed class StorageLocationRepository : IStorageLocationRepository
{
    private readonly ErpDbContext _db;

    public StorageLocationRepository(ErpDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<StorageLocationDto>> GetByWarehouseIdAsync(
        long warehouseId,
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
                    location_id,
                    warehouse_id,
                    code,
                    name,
                    is_active
                FROM inventory.storage_locations
                WHERE warehouse_id = @warehouse_id
                  AND (@include_inactive = TRUE OR is_active = TRUE)
                ORDER BY location_id;
                """;

            var warehouseParameter = command.CreateParameter();
            warehouseParameter.ParameterName = "warehouse_id";
            warehouseParameter.Value = warehouseId;
            command.Parameters.Add(warehouseParameter);

            var inactiveParameter = command.CreateParameter();
            inactiveParameter.ParameterName = "include_inactive";
            inactiveParameter.Value = includeInactive;
            command.Parameters.Add(inactiveParameter);

            var locations = new List<StorageLocationDto>();

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                locations.Add(new StorageLocationDto
                {
                    LocationId = reader.GetInt64(
                        reader.GetOrdinal("location_id")),

                    WarehouseId = reader.GetInt64(
                        reader.GetOrdinal("warehouse_id")),

                    Code = reader.GetString(
                        reader.GetOrdinal("code")),

                    Name = reader.GetString(
                        reader.GetOrdinal("name")),

                    IsActive = reader.GetBoolean(
                        reader.GetOrdinal("is_active"))
                });
            }

            return locations;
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
