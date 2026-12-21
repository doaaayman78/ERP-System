using System.Data;
using System.Data.Common;
using ERP.Application.Party.Suppliers;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ERP.Infrastructure.Party.Suppliers;

public sealed class SupplierRepository : ISupplierRepository
{
    private static readonly HashSet<string> EntityTypes = ["PERSON", "ORGANIZATION"];
    private static readonly HashSet<string> SupplierStatuses = ["ACTIVE", "INACTIVE", "BLOCKED"];

    private readonly ErpDbContext _db;

    public SupplierRepository(ErpDbContext db) => _db = db;

    private const string ListSelectSql = """
        SELECT
            e.entity_id,
            e.entity_code,
            e.name,
            e.display_name,
            e.phone,
            e.email,
            sp.status,
            sp.credit_limit,
            sp.payment_terms_days,
            COALESCE(bal.balance, 0) AS balance,
            e.created_at
        FROM party.business_entities e
        JOIN party.entity_roles r ON r.entity_id = e.entity_id AND r.role_code = 'SUPPLIER'
        JOIN party.supplier_profiles sp ON sp.entity_id = e.entity_id
        LEFT JOIN finance.v_supplier_balance bal ON bal.entity_id = e.entity_id
        """;

    public Task<IReadOnlyList<SupplierListItemDto>> GetAllAsync(
        SupplierFilter filter,
        CancellationToken cancellationToken) =>
        WithConnectionAsync(async connection =>
        {
            var limit = filter.Limit is <= 0 or > 500 ? 100 : filter.Limit;
            var offset = filter.Offset < 0 ? 0 : filter.Offset;

            await using var command = connection.CreateCommand();
            command.CommandText = ListSelectSql + """

                WHERE (@include_inactive OR sp.status = 'ACTIVE')
                  AND (@status IS NULL OR sp.status = @status)
                  AND (
                        @search IS NULL
                        OR e.name ILIKE @search
                        OR e.entity_code ILIKE @search
                        OR COALESCE(e.display_name, '') ILIKE @search
                        OR COALESCE(e.phone, '') ILIKE @search
                        OR COALESCE(e.email, '') ILIKE @search
                      )
                ORDER BY e.name, e.entity_id
                LIMIT @limit OFFSET @offset;
                """;

            AddParameter(command, "include_inactive", DbType.Boolean, filter.IncludeInactive);
            AddParameter(command, "status", DbType.String, NormalizeOrNull(filter.Status)?.ToUpperInvariant());
            AddParameter(command, "search", DbType.String,
                string.IsNullOrWhiteSpace(filter.Search) ? null : $"%{filter.Search.Trim()}%");
            AddParameter(command, "limit", DbType.Int32, limit);
            AddParameter(command, "offset", DbType.Int32, offset);

            var rows = new List<SupplierListItemDto>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadListItem(reader));
            return (IReadOnlyList<SupplierListItemDto>)rows;
        }, cancellationToken);

    public Task<SupplierDetailDto?> GetByIdAsync(long supplierId, CancellationToken cancellationToken) =>
        WithConnectionAsync(async connection =>
        {
            if (supplierId <= 0) throw new ArgumentOutOfRangeException(nameof(supplierId));

            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT
                    e.entity_id,
                    e.entity_code,
                    e.entity_type,
                    e.legal_name,
                    e.display_name,
                    e.name,
                    e.phone,
                    e.email,
                    e.address,
                    e.tax_number,
                    e.commercial_registration_number,
                    e.notes,
                    sp.status,
                    sp.credit_limit,
                    sp.payment_terms_days,
                    COALESCE(bal.balance, 0) AS balance,
                    e.created_at,
                    e.updated_at,
                    EXISTS(
                        SELECT 1 FROM party.entity_roles cr
                        WHERE cr.entity_id = e.entity_id AND cr.role_code = 'CUSTOMER'
                    ) AS is_also_customer
                FROM party.business_entities e
                JOIN party.entity_roles r ON r.entity_id = e.entity_id AND r.role_code = 'SUPPLIER'
                JOIN party.supplier_profiles sp ON sp.entity_id = e.entity_id
                LEFT JOIN finance.v_supplier_balance bal ON bal.entity_id = e.entity_id
                WHERE e.entity_id = @supplier_id;
                """;
            AddParameter(command, "supplier_id", DbType.Int64, supplierId);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;

            return new SupplierDetailDto
            {
                SupplierId = reader.GetInt64(0),
                EntityCode = reader.GetString(1),
                EntityType = reader.GetString(2),
                LegalName = reader.GetString(3),
                DisplayName = reader.IsDBNull(4) ? null : reader.GetString(4),
                Name = reader.GetString(5),
                Phone = reader.IsDBNull(6) ? null : reader.GetString(6),
                Email = reader.IsDBNull(7) ? null : reader.GetString(7),
                Address = reader.IsDBNull(8) ? null : reader.GetString(8),
                TaxNumber = reader.IsDBNull(9) ? null : reader.GetString(9),
                CommercialRegistrationNumber = reader.IsDBNull(10) ? null : reader.GetString(10),
                Notes = reader.IsDBNull(11) ? null : reader.GetString(11),
                Status = reader.GetString(12),
                CreditLimit = reader.GetDecimal(13),
                PaymentTermsDays = reader.GetInt32(14),
                Balance = reader.GetDecimal(15),
                CreatedAt = reader.GetDateTime(16),
                UpdatedAt = reader.GetDateTime(17),
                IsAlsoCustomer = reader.GetBoolean(18),
            };
        }, cancellationToken);

    public Task<long> CreateAsync(CreateSupplierRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            ValidateSupplierFields(request.EntityType, request.LegalName, request.CreditLimit, request.PaymentTermsDays);

            var entityCode = NormalizeOrNull(request.EntityCode)?.Trim().ToUpperInvariant();

            var insertEntity = connection.CreateCommand();
            insertEntity.Transaction = transaction;
            insertEntity.CommandText = """
                INSERT INTO party.business_entities
                    (entity_code, entity_type, legal_name, display_name, name, phone, email,
                     address, tax_number, commercial_registration_number, status, notes)
                VALUES
                    (COALESCE(@entity_code, 'SUP-PENDING-' || gen_random_uuid()), @entity_type, @legal_name,
                     @display_name, @name, @phone, @email, @address, @tax_number,
                     @commercial_registration_number, 'ACTIVE', @notes)
                RETURNING entity_id;
                """;
            AddParameter(insertEntity, "entity_code", DbType.String, entityCode);
            AddParameter(insertEntity, "entity_type", DbType.String, request.EntityType.Trim().ToUpperInvariant());
            AddParameter(insertEntity, "legal_name", DbType.String, request.LegalName.Trim());
            AddParameter(insertEntity, "display_name", DbType.String, NormalizeOrNull(request.DisplayName));
            AddParameter(insertEntity, "name", DbType.String,
                NormalizeOrNull(request.DisplayName) ?? request.LegalName.Trim());
            AddParameter(insertEntity, "phone", DbType.String, NormalizeOrNull(request.Phone));
            AddParameter(insertEntity, "email", DbType.String, NormalizeOrNull(request.Email));
            AddParameter(insertEntity, "address", DbType.String, NormalizeOrNull(request.Address));
            AddParameter(insertEntity, "tax_number", DbType.String, NormalizeOrNull(request.TaxNumber));
            AddParameter(insertEntity, "commercial_registration_number", DbType.String,
                NormalizeOrNull(request.CommercialRegistrationNumber));
            AddParameter(insertEntity, "notes", DbType.String, NormalizeOrNull(request.Notes));
            var entityId = Convert.ToInt64(await insertEntity.ExecuteScalarAsync(cancellationToken));

            if (entityCode is null)
            {
                var generatedCode = $"SUP-{entityId:000000}";
                var updateCode = connection.CreateCommand();
                updateCode.Transaction = transaction;
                updateCode.CommandText = "UPDATE party.business_entities SET entity_code = @entity_code WHERE entity_id = @entity_id;";
                AddParameter(updateCode, "entity_code", DbType.String, generatedCode);
                AddParameter(updateCode, "entity_id", DbType.Int64, entityId);
                await updateCode.ExecuteNonQueryAsync(cancellationToken);
            }

            var insertRole = connection.CreateCommand();
            insertRole.Transaction = transaction;
            insertRole.CommandText = """
                INSERT INTO party.entity_roles(entity_id, role_code)
                VALUES (@entity_id, 'SUPPLIER')
                ON CONFLICT (entity_id, role_code) DO NOTHING;
                """;
            AddParameter(insertRole, "entity_id", DbType.Int64, entityId);
            await insertRole.ExecuteNonQueryAsync(cancellationToken);

            var insertProfile = connection.CreateCommand();
            insertProfile.Transaction = transaction;
            insertProfile.CommandText = """
                INSERT INTO party.supplier_profiles(entity_id, credit_limit, payment_terms_days, status)
                VALUES (@entity_id, @credit_limit, @payment_terms_days, 'ACTIVE');
                """;
            AddParameter(insertProfile, "entity_id", DbType.Int64, entityId);
            AddParameter(insertProfile, "credit_limit", DbType.Decimal, request.CreditLimit);
            AddParameter(insertProfile, "payment_terms_days", DbType.Int32, request.PaymentTermsDays);
            await insertProfile.ExecuteNonQueryAsync(cancellationToken);

            if (request.AlsoCustomer)
            {
                var insertCustomerRole = connection.CreateCommand();
                insertCustomerRole.Transaction = transaction;
                insertCustomerRole.CommandText = """
                    INSERT INTO party.entity_roles(entity_id, role_code)
                    VALUES (@entity_id, 'CUSTOMER')
                    ON CONFLICT (entity_id, role_code) DO NOTHING;
                    """;
                AddParameter(insertCustomerRole, "entity_id", DbType.Int64, entityId);
                await insertCustomerRole.ExecuteNonQueryAsync(cancellationToken);

                var insertCustomerProfile = connection.CreateCommand();
                insertCustomerProfile.Transaction = transaction;
                insertCustomerProfile.CommandText = """
                    INSERT INTO party.customer_profiles(entity_id)
                    VALUES (@entity_id)
                    ON CONFLICT (entity_id) DO NOTHING;
                    """;
                AddParameter(insertCustomerProfile, "entity_id", DbType.Int64, entityId);
                await insertCustomerProfile.ExecuteNonQueryAsync(cancellationToken);
            }

            return entityId;
        }, cancellationToken);

    public Task UpdateAsync(long supplierId, UpdateSupplierRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            if (supplierId <= 0) throw new ArgumentOutOfRangeException(nameof(supplierId));
            ValidateLegalName(request.LegalName);
            ValidateStatus(request.Status);
            await EnsureSupplierExistsAsync(connection, transaction, supplierId, cancellationToken);

            var updateEntity = connection.CreateCommand();
            updateEntity.Transaction = transaction;
            updateEntity.CommandText = """
                UPDATE party.business_entities
                SET legal_name = @legal_name,
                    display_name = @display_name,
                    name = @name,
                    phone = @phone,
                    email = @email,
                    address = @address,
                    tax_number = @tax_number,
                    commercial_registration_number = @commercial_registration_number,
                    notes = @notes,
                    status = @status,
                    updated_at = now(),
                    version = version + 1
                WHERE entity_id = @entity_id;
                """;
            AddParameter(updateEntity, "legal_name", DbType.String, request.LegalName.Trim());
            AddParameter(updateEntity, "display_name", DbType.String, NormalizeOrNull(request.DisplayName));
            AddParameter(updateEntity, "name", DbType.String,
                NormalizeOrNull(request.DisplayName) ?? request.LegalName.Trim());
            AddParameter(updateEntity, "phone", DbType.String, NormalizeOrNull(request.Phone));
            AddParameter(updateEntity, "email", DbType.String, NormalizeOrNull(request.Email));
            AddParameter(updateEntity, "address", DbType.String, NormalizeOrNull(request.Address));
            AddParameter(updateEntity, "tax_number", DbType.String, NormalizeOrNull(request.TaxNumber));
            AddParameter(updateEntity, "commercial_registration_number", DbType.String,
                NormalizeOrNull(request.CommercialRegistrationNumber));
            AddParameter(updateEntity, "notes", DbType.String, NormalizeOrNull(request.Notes));
            AddParameter(updateEntity, "status", DbType.String, request.Status.Trim().ToUpperInvariant());
            AddParameter(updateEntity, "entity_id", DbType.Int64, supplierId);
            await updateEntity.ExecuteNonQueryAsync(cancellationToken);

            var updateProfile = connection.CreateCommand();
            updateProfile.Transaction = transaction;
            updateProfile.CommandText = """
                UPDATE party.supplier_profiles
                SET status = @status, updated_at = now()
                WHERE entity_id = @entity_id;
                """;
            AddParameter(updateProfile, "status", DbType.String, request.Status.Trim().ToUpperInvariant());
            AddParameter(updateProfile, "entity_id", DbType.Int64, supplierId);
            await updateProfile.ExecuteNonQueryAsync(cancellationToken);

            return true;
        }, cancellationToken);

    public Task SetCreditLimitAsync(
        long supplierId,
        SetSupplierCreditLimitRequest request,
        CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            if (supplierId <= 0) throw new ArgumentOutOfRangeException(nameof(supplierId));
            if (request.CreditLimit < 0)
                throw new ArgumentException("Credit limit cannot be negative.", nameof(request.CreditLimit));

            await EnsureSupplierExistsAsync(connection, transaction, supplierId, cancellationToken);

            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE party.supplier_profiles
                SET credit_limit = @credit_limit, updated_at = now()
                WHERE entity_id = @entity_id;
                """;
            AddParameter(command, "credit_limit", DbType.Decimal, request.CreditLimit);
            AddParameter(command, "entity_id", DbType.Int64, supplierId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public Task SetPaymentTermsAsync(
        long supplierId,
        SetSupplierPaymentTermsRequest request,
        CancellationToken cancellationToken) =>
        InTransactionAsync(async (connection, transaction) =>
        {
            if (supplierId <= 0) throw new ArgumentOutOfRangeException(nameof(supplierId));
            if (request.PaymentTermsDays < 0)
                throw new ArgumentException("Payment terms cannot be negative.", nameof(request.PaymentTermsDays));

            await EnsureSupplierExistsAsync(connection, transaction, supplierId, cancellationToken);

            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE party.supplier_profiles
                SET payment_terms_days = @payment_terms_days, updated_at = now()
                WHERE entity_id = @entity_id;
                """;
            AddParameter(command, "payment_terms_days", DbType.Int32, request.PaymentTermsDays);
            AddParameter(command, "entity_id", DbType.Int64, supplierId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public Task<decimal> GetBalanceAsync(long supplierId, CancellationToken cancellationToken) =>
        WithConnectionAsync(async connection =>
        {
            if (supplierId <= 0) throw new ArgumentOutOfRangeException(nameof(supplierId));

            await using var exists = connection.CreateCommand();
            exists.CommandText = """
                SELECT 1 FROM party.entity_roles
                WHERE entity_id = @entity_id AND role_code = 'SUPPLIER';
                """;
            AddParameter(exists, "entity_id", DbType.Int64, supplierId);
            if (await exists.ExecuteScalarAsync(cancellationToken) is null)
                throw new KeyNotFoundException($"Supplier {supplierId} was not found.");

            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT balance FROM finance.v_supplier_balance WHERE entity_id = @entity_id;";
            AddParameter(command, "entity_id", DbType.Int64, supplierId);
            var value = await command.ExecuteScalarAsync(cancellationToken);
            return value is null or DBNull ? 0m : Convert.ToDecimal(value);
        }, cancellationToken);

    public Task<IReadOnlyList<SupplierTransactionDto>> GetTransactionsAsync(
        long supplierId,
        CancellationToken cancellationToken) =>
        WithConnectionAsync(async connection =>
        {
            if (supplierId <= 0) throw new ArgumentOutOfRangeException(nameof(supplierId));

            await using var exists = connection.CreateCommand();
            exists.CommandText = """
                SELECT 1 FROM party.entity_roles
                WHERE entity_id = @entity_id AND role_code = 'SUPPLIER';
                """;
            AddParameter(exists, "entity_id", DbType.Int64, supplierId);
            if (await exists.ExecuteScalarAsync(cancellationToken) is null)
                throw new KeyNotFoundException($"Supplier {supplierId} was not found.");

            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT statement_date, reference, entry_type, amount
                FROM finance.v_supplier_statement
                WHERE entity_id = @entity_id
                ORDER BY statement_date DESC;
                """;
            AddParameter(command, "entity_id", DbType.Int64, supplierId);

            var rows = new List<SupplierTransactionDto>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new SupplierTransactionDto
                {
                    StatementDate = reader.GetDateTime(0),
                    Reference = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    EntryType = reader.GetString(2),
                    Amount = reader.GetDecimal(3),
                });
            }
            return (IReadOnlyList<SupplierTransactionDto>)rows;
        }, cancellationToken);

    private static SupplierListItemDto ReadListItem(DbDataReader reader) => new()
    {
        SupplierId = reader.GetInt64(0),
        EntityCode = reader.GetString(1),
        Name = reader.GetString(2),
        DisplayName = reader.IsDBNull(3) ? null : reader.GetString(3),
        Phone = reader.IsDBNull(4) ? null : reader.GetString(4),
        Email = reader.IsDBNull(5) ? null : reader.GetString(5),
        Status = reader.GetString(6),
        CreditLimit = reader.GetDecimal(7),
        PaymentTermsDays = reader.GetInt32(8),
        Balance = reader.GetDecimal(9),
        CreatedAt = reader.GetDateTime(10),
    };

    private static async Task EnsureSupplierExistsAsync(
        DbConnection connection,
        DbTransaction transaction,
        long supplierId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM party.entity_roles
            WHERE entity_id = @entity_id AND role_code = 'SUPPLIER';
            """;
        AddParameter(command, "entity_id", DbType.Int64, supplierId);
        var exists = await command.ExecuteScalarAsync(cancellationToken);
        if (exists is null) throw new KeyNotFoundException($"Supplier {supplierId} was not found.");
    }

    private static void ValidateSupplierFields(string entityType, string legalName, decimal creditLimit, int paymentTermsDays)
    {
        if (string.IsNullOrWhiteSpace(entityType) || !EntityTypes.Contains(entityType.Trim().ToUpperInvariant()))
            throw new ArgumentException("Entity type must be PERSON or ORGANIZATION.", nameof(entityType));
        ValidateLegalName(legalName);
        if (creditLimit < 0) throw new ArgumentException("Credit limit cannot be negative.", nameof(creditLimit));
        if (paymentTermsDays < 0)
            throw new ArgumentException("Payment terms cannot be negative.", nameof(paymentTermsDays));
    }

    private static void ValidateLegalName(string legalName)
    {
        if (string.IsNullOrWhiteSpace(legalName))
            throw new ArgumentException("Legal name is required.", nameof(legalName));
        if (legalName.Trim().Length > 250)
            throw new ArgumentException("Legal name must be 250 characters or fewer.", nameof(legalName));
    }

    private static void ValidateStatus(string status)
    {
        if (string.IsNullOrWhiteSpace(status) || !SupplierStatuses.Contains(status.Trim().ToUpperInvariant()))
            throw new ArgumentException("Status must be ACTIVE, INACTIVE or BLOCKED.", nameof(status));
    }

    private static string? NormalizeOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<T> InTransactionAsync<T>(
        Func<DbConnection, DbTransaction, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;
        if (shouldClose) await _db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            try
            {
                var result = await operation(connection, transaction);
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }
        finally
        {
            if (shouldClose) await _db.Database.CloseConnectionAsync();
        }
    }

    private async Task<T> WithConnectionAsync<T>(
        Func<DbConnection, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State == ConnectionState.Closed;
        if (shouldClose) await _db.Database.OpenConnectionAsync(cancellationToken);
        try { return await operation(connection); }
        finally { if (shouldClose) await _db.Database.CloseConnectionAsync(); }
    }

    private static void AddParameter(DbCommand command, string name, DbType type, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
