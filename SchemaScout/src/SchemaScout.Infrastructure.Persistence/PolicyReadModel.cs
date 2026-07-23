using Dapper;
using Npgsql;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Read model de exploración de políticas de masking (ADR-010, §5 arquitectura, y comentario de
/// <c>IPolicyRepository</c>: ese puerto es de escritura, "no para explorarla — eso va por un read
/// model aparte"). Proyecta directamente <c>masking_policy</c>/<c>identity_domain</c>/<c>masking_rule</c>;
/// nunca reconstruye el agregado <c>MaskingPolicy</c>.
/// </summary>
public sealed class PolicyReadModel(NpgsqlDataSource dataSource)
{
    public async Task<IReadOnlyList<PolicySummaryRow>> ListByDataSourceAsync(
        Guid dataSourceId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT p.id AS "Id", p.data_source_id AS "DataSourceId", p.name AS "Name", p.version AS "Version",
                   p.status AS "Status", p.created_at AS "CreatedAt",
                   (SELECT COUNT(*) FROM identity_domain d WHERE d.policy_id = p.id) AS "DomainCount",
                   (SELECT COUNT(*) FROM masking_rule r WHERE r.policy_id = p.id) AS "RuleCount"
            FROM masking_policy p
            WHERE p.data_source_id = @DataSourceId
            ORDER BY p.name, p.version DESC
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<PolicySummaryRow>(
            new CommandDefinition(sql, new { DataSourceId = dataSourceId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToList();
    }

    public async Task<PolicyDetailRow?> GetDetailAsync(Guid policyId, CancellationToken cancellationToken = default)
    {
        const string policySql = """
            SELECT id AS "Id", data_source_id AS "DataSourceId", name AS "Name", version AS "Version",
                   status AS "Status", created_at AS "CreatedAt"
            FROM masking_policy WHERE id = @Id
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var header = await connection.QuerySingleOrDefaultAsync<PolicyHeaderRow>(
            new CommandDefinition(policySql, new { Id = policyId }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (header is null)
        {
            return null;
        }

        const string domainsSql = """
            SELECT id AS "Id", name AS "Name", method AS "Method", format::text AS "Format",
                   scheme_version AS "SchemeVersion"
            FROM identity_domain WHERE policy_id = @PolicyId ORDER BY name
            """;

        var domainRows = (await connection.QueryAsync<IdentityDomainDetailRow>(new CommandDefinition(
            domainsSql, new { PolicyId = policyId }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var domains = domainRows.Select(d => new IdentityDomainSummaryRow(
            d.Id, d.Name, d.Method, PolicyJsonMapping.DeserializeFormat(d.Format).Kind.ToString(), d.SchemeVersion)).ToList();

        const string rulesSql = """
            SELECT id AS "Id", schema_name AS "SchemaName", table_name AS "TableName", column_name AS "ColumnName",
                   identity_domain_id AS "IdentityDomainId", method AS "Method"
            FROM masking_rule WHERE policy_id = @PolicyId ORDER BY schema_name, table_name, column_name
            """;

        var rules = (await connection.QueryAsync<MaskingRuleSummaryRow>(new CommandDefinition(
            rulesSql, new { PolicyId = policyId }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        return new PolicyDetailRow(header.Id, header.DataSourceId, header.Name, header.Version, header.Status, header.CreatedAt, domains, rules);
    }

    private sealed class PolicyHeaderRow
    {
        public Guid Id { get; init; }
        public Guid DataSourceId { get; init; }
        public string Name { get; init; } = string.Empty;
        public int Version { get; init; }
        public string Status { get; init; } = string.Empty;
        public DateTime CreatedAt { get; init; }
    }

    private sealed class IdentityDomainDetailRow
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Method { get; init; } = string.Empty;
        public string Format { get; init; } = "{}";
        public int SchemeVersion { get; init; }
    }
}

/// <summary>Row posicional de Dapper: tipos EXACTOS del reader (timestamptz → DateTime UTC,
/// COUNT() → long) — ver el comentario de <see cref="SnapshotSummaryRow"/>.</summary>
public sealed record PolicySummaryRow(
    Guid Id, Guid DataSourceId, string Name, int Version, string Status, DateTime CreatedAt,
    long DomainCount, long RuleCount);

public sealed record IdentityDomainSummaryRow(Guid Id, string Name, string Method, string ValueDomainKind, int SchemeVersion);

public sealed record MaskingRuleSummaryRow(
    Guid Id, string SchemaName, string TableName, string ColumnName, Guid? IdentityDomainId, string? Method);

public sealed record PolicyDetailRow(
    Guid Id, Guid DataSourceId, string Name, int Version, string Status, DateTime CreatedAt,
    IReadOnlyList<IdentityDomainSummaryRow> Domains, IReadOnlyList<MaskingRuleSummaryRow> Rules);
