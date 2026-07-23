using Dapper;
using Npgsql;
using SchemaScout.Domain;
using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>Adaptador Dapper de <see cref="IDataSourceRepository"/> sobre la tabla <c>data_source</c>.</summary>
public sealed class DataSourceRepository(NpgsqlDataSource dataSource) : IDataSourceRepository
{
    private const string SelectColumns = """
        id AS "Id", name AS "Name", engine AS "Engine", host AS "Host", port AS "Port",
        database_name AS "DatabaseName", secret_ref AS "SecretRef", status AS "Status",
        verified_at AS "VerifiedAt", created_at AS "CreatedAt"
        """;

    public async Task AddAsync(DataSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        const string sql = $"""
            INSERT INTO data_source (id, name, engine, host, port, database_name, secret_ref, status, verified_at, created_at)
            VALUES (@Id, @Name, @Engine, @Host, @Port, @DatabaseName, @SecretRef, @Status, @VerifiedAt, @CreatedAt)
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(sql, ToParameters(source), cancellationToken: cancellationToken))
                .ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainConflictException($"Ya existe una fuente registrada con el nombre '{source.Name}'.", ex);
        }
    }

    public async Task SaveAsync(DataSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        // host/puerto/base no cambian tras el registro; solo el secreto y el ciclo de vida.
        const string sql = """
            UPDATE data_source
            SET secret_ref = @SecretRef, status = @Status, verified_at = @VerifiedAt
            WHERE id = @Id
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.ExecuteAsync(new CommandDefinition(sql, ToParameters(source), cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        if (rows == 0)
        {
            throw new KeyNotFoundException($"La fuente {source.Id} no está registrada.");
        }
    }

    public async Task<DataSource?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {SelectColumns} FROM data_source WHERE id = @Id";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<DataSourceRow>(
            new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : Rehydrate(row);
    }

    public async Task<DataSource?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var sql = $"SELECT {SelectColumns} FROM data_source WHERE name = @Name";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<DataSourceRow>(
            new CommandDefinition(sql, new { Name = name }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : Rehydrate(row);
    }

    public async Task<IReadOnlyList<DataSource>> ListAsync(DataSourceStatus? status = null, CancellationToken cancellationToken = default)
    {
        var sql = status is null
            ? $"SELECT {SelectColumns} FROM data_source ORDER BY name"
            : $"SELECT {SelectColumns} FROM data_source WHERE status = @Status ORDER BY name";

        object? parameters = status is null ? null : new { Status = ToStatusString(status.Value) };

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<DataSourceRow>(
            new CommandDefinition(sql, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(Rehydrate).ToList();
    }

    private static object ToParameters(DataSource source) => new
    {
        source.Id,
        source.Name,
        Engine = ToEngineString(source.Engine),
        source.Connection.Host,
        source.Connection.Port,
        source.Connection.DatabaseName,
        SecretRef = source.Secret.Protected,
        Status = ToStatusString(source.Status),
        source.VerifiedAt,
        source.CreatedAt
    };

    /// <summary>
    /// Reconstruye el agregado reproduciendo sus transiciones legales (Register → MarkVerified →
    /// Retire) en vez de exponer un constructor de carga cruda que eludiría las invariantes que
    /// el propio agregado protege.
    /// </summary>
    private static DataSource Rehydrate(DataSourceRow row)
    {
        var connection = new ConnectionDescriptor(row.Host, row.Port, row.DatabaseName);
        var secret = new SecretReference(row.SecretRef);
        var entity = DataSource.Register(row.Id, row.Name, ToEngine(row.Engine), connection, secret, row.CreatedAt);

        var status = ToStatus(row.Status);
        if (status is DataSourceStatus.Verified or DataSourceStatus.Retired && row.VerifiedAt is { } verifiedAt)
        {
            entity.MarkVerified(verifiedAt);
        }

        if (status == DataSourceStatus.Retired)
        {
            entity.Retire();
        }

        return entity;
    }

    private static string ToEngineString(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.MySql => "mysql",
        DatabaseEngine.SqlServer => "sqlserver",
        DatabaseEngine.PostgreSql => "postgresql",
        _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, null)
    };

    private static DatabaseEngine ToEngine(string engine) => engine switch
    {
        "mysql" => DatabaseEngine.MySql,
        "sqlserver" => DatabaseEngine.SqlServer,
        "postgresql" => DatabaseEngine.PostgreSql,
        _ => throw new InvalidOperationException($"Motor desconocido en el metadata store: '{engine}'.")
    };

    private static string ToStatusString(DataSourceStatus status) => status switch
    {
        DataSourceStatus.Registered => "registered",
        DataSourceStatus.Verified => "verified",
        DataSourceStatus.Retired => "retired",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    private static DataSourceStatus ToStatus(string status) => status switch
    {
        "registered" => DataSourceStatus.Registered,
        "verified" => DataSourceStatus.Verified,
        "retired" => DataSourceStatus.Retired,
        _ => throw new InvalidOperationException($"Status desconocido en el metadata store: '{status}'.")
    };

    private sealed class DataSourceRow
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Engine { get; init; } = string.Empty;
        public string Host { get; init; } = string.Empty;
        public int Port { get; init; }
        public string DatabaseName { get; init; } = string.Empty;
        public string SecretRef { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
        public DateTimeOffset? VerifiedAt { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
    }
}
