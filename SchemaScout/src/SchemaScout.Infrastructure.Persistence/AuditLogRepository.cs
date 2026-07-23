using Dapper;
using Npgsql;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>Adaptador Dapper de <see cref="IAuditLog"/>: append-only sobre <c>audit_log</c>.</summary>
public sealed class AuditLogRepository(NpgsqlDataSource dataSource) : IAuditLog
{
    public async Task RecordAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        const string sql = """
            INSERT INTO audit_log (actor_username, actor_role, action, entity_type, entity_id, detail, outcome)
            VALUES (@ActorUsername, @ActorRole, @Action, @EntityType, @EntityId, @Detail::jsonb, @Outcome)
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            entry.ActorUsername,
            entry.ActorRole,
            entry.Action,
            entry.EntityType,
            entry.EntityId,
            entry.Detail,
            Outcome = entry.Success ? "success" : "failure"
        }, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
