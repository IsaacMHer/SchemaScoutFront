using Dapper;
using Npgsql;
using SchemaScout.Domain;
using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.MaskedTargets;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>Adaptador Dapper de <see cref="IMaskedTargetRepository"/> sobre la tabla <c>masked_target</c> (ADR-014 §A).</summary>
public sealed class MaskedTargetRepository(NpgsqlDataSource dataSource) : IMaskedTargetRepository
{
    private const string SelectColumns = """
        id AS "Id", name AS "Name", engine AS "Engine", host AS "Host", port AS "Port",
        database_name AS "DatabaseName", secret_ref AS "SecretRef", status AS "Status",
        verified_at AS "VerifiedAt", created_at AS "CreatedAt"
        """;

    public async Task AddAsync(MaskedTarget target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        const string sql = $"""
            INSERT INTO masked_target (id, name, engine, host, port, database_name, secret_ref, status, verified_at, created_at)
            VALUES (@Id, @Name, @Engine, @Host, @Port, @DatabaseName, @SecretRef, @Status, @VerifiedAt, @CreatedAt)
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(sql, ToParameters(target), cancellationToken: cancellationToken))
                .ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainConflictException($"Ya existe un destino registrado con el nombre '{target.Name}'.", ex);
        }
    }

    public async Task SaveAsync(MaskedTarget target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        const string sql = """
            UPDATE masked_target
            SET secret_ref = @SecretRef, status = @Status, verified_at = @VerifiedAt
            WHERE id = @Id
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.ExecuteAsync(new CommandDefinition(sql, ToParameters(target), cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        if (rows == 0)
        {
            throw new KeyNotFoundException($"El destino {target.Id} no está registrado.");
        }
    }

    public async Task<MaskedTarget?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {SelectColumns} FROM masked_target WHERE id = @Id";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<MaskedTargetRow>(
            new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : Rehydrate(row);
    }

    public async Task<IReadOnlyList<MaskedTarget>> ListAsync(MaskedTargetStatus? status = null, CancellationToken cancellationToken = default)
    {
        var sql = status is null
            ? $"SELECT {SelectColumns} FROM masked_target ORDER BY name"
            : $"SELECT {SelectColumns} FROM masked_target WHERE status = @Status ORDER BY name";

        object? parameters = status is null ? null : new { Status = ToStatusString(status.Value) };

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<MaskedTargetRow>(
            new CommandDefinition(sql, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(Rehydrate).ToList();
    }

    private static object ToParameters(MaskedTarget target) => new
    {
        target.Id,
        target.Name,
        Engine = ToEngineString(target.Engine),
        target.Connection.Host,
        target.Connection.Port,
        target.Connection.DatabaseName,
        SecretRef = target.Secret.Protected,
        Status = ToStatusString(target.Status),
        target.VerifiedAt,
        target.CreatedAt
    };

    /// <summary>Reconstruye el agregado reproduciendo sus transiciones legales, igual que <c>DataSourceRepository.Rehydrate</c>.</summary>
    private static MaskedTarget Rehydrate(MaskedTargetRow row)
    {
        var connection = new ConnectionDescriptor(row.Host, row.Port, row.DatabaseName);
        var secret = new SecretReference(row.SecretRef);
        var entity = MaskedTarget.Register(row.Id, row.Name, ToEngine(row.Engine), connection, secret, row.CreatedAt);

        var status = ToStatus(row.Status);
        if (status is MaskedTargetStatus.Verified or MaskedTargetStatus.Retired && row.VerifiedAt is { } verifiedAt)
        {
            entity.MarkVerified(verifiedAt);
        }

        if (status == MaskedTargetStatus.Retired)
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

    private static string ToStatusString(MaskedTargetStatus status) => status switch
    {
        MaskedTargetStatus.Registered => "registered",
        MaskedTargetStatus.Verified => "verified",
        MaskedTargetStatus.Retired => "retired",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    private static MaskedTargetStatus ToStatus(string status) => status switch
    {
        "registered" => MaskedTargetStatus.Registered,
        "verified" => MaskedTargetStatus.Verified,
        "retired" => MaskedTargetStatus.Retired,
        _ => throw new InvalidOperationException($"Status desconocido en el metadata store: '{status}'.")
    };

    private sealed class MaskedTargetRow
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
