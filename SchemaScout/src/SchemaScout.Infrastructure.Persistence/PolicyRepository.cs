using Dapper;
using Npgsql;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Masking;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Adaptador Dapper de <see cref="IPolicyRepository"/>. Genera y envuelve la clave de cada
/// <see cref="IdentityDomain"/> nuevo (<see cref="DomainKeyWrapper.CreateAndWrap"/>) e inserta la
/// fila <c>crypto_key</c> en la MISMA transacción que <c>identity_domain</c> — no vía
/// <c>IWrappedKeyStore.StoreAsync</c>, que abre su propia conexión y no podría revertirse si un
/// paso posterior de este método falla (ver <see cref="WrappedKeyCodec"/>).
/// </summary>
public sealed class PolicyRepository(NpgsqlDataSource dataSource, IMasterKeyProvider masterKeyProvider) : IPolicyRepository
{
    public async Task<Guid> AddAsync(MaskingPolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        await UpsertAsync(policy, cancellationToken).ConfigureAwait(false);
        return policy.Id;
    }

    public async Task SaveAsync(MaskingPolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        await UpsertAsync(policy, cancellationToken).ConfigureAwait(false);
    }

    public async Task<MaskingPolicy?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var policyRow = await connection.QuerySingleOrDefaultAsync<PolicyRow>(new CommandDefinition(
            """
            SELECT id AS "Id", data_source_id AS "DataSourceId", name AS "Name", version AS "Version",
                   status AS "Status", created_at AS "CreatedAt"
            FROM masking_policy WHERE id = @Id
            """,
            new { Id = id }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return policyRow is null ? null : await LoadAggregateAsync(connection, policyRow, cancellationToken).ConfigureAwait(false);
    }

    public async Task<MaskingPolicy?> FindActiveAsync(Guid dataSourceId, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var policyRow = await connection.QuerySingleOrDefaultAsync<PolicyRow>(new CommandDefinition(
            """
            SELECT id AS "Id", data_source_id AS "DataSourceId", name AS "Name", version AS "Version",
                   status AS "Status", created_at AS "CreatedAt"
            FROM masking_policy
            WHERE data_source_id = @DataSourceId AND name = @Name AND status = 'active'
            ORDER BY version DESC
            LIMIT 1
            """,
            new { DataSourceId = dataSourceId, Name = name }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return policyRow is null ? null : await LoadAggregateAsync(connection, policyRow, cancellationToken).ConfigureAwait(false);
    }

    private async Task UpsertAsync(MaskingPolicy policy, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        const string upsertPolicySql = """
            INSERT INTO masking_policy (id, data_source_id, name, version, status, created_at)
            VALUES (@Id, @DataSourceId, @Name, @Version, @Status, @CreatedAt)
            ON CONFLICT (id) DO UPDATE SET status = EXCLUDED.status
            """;

        await connection.ExecuteAsync(new CommandDefinition(upsertPolicySql, new
        {
            policy.Id,
            policy.DataSourceId,
            policy.Name,
            policy.Version,
            Status = PolicyJsonMapping.ToStatusString(policy.Status),
            policy.CreatedAt
        }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

        // Los dominios y reglas ya persistidos nunca cambian (MaskingPolicy no expone forma de
        // editarlos, solo de añadir más mientras está Draft): solo se insertan los que faltan.
        foreach (var domain in policy.IdentityDomains)
        {
            var exists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                """SELECT EXISTS(SELECT 1 FROM identity_domain WHERE id = @Id)""",
                new { domain.Id }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

            if (!exists)
            {
                await InsertIdentityDomainAsync(connection, transaction, policy.Id, domain, cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var rule in policy.Rules)
        {
            var exists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                """SELECT EXISTS(SELECT 1 FROM masking_rule WHERE id = @Id)""",
                new { rule.Id }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

            if (!exists)
            {
                await InsertRuleAsync(connection, transaction, policy.Id, rule, cancellationToken).ConfigureAwait(false);
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task InsertIdentityDomainAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid policyId, IdentityDomain domain, CancellationToken cancellationToken)
    {
        var wrapped = DomainKeyWrapper.CreateAndWrap(masterKeyProvider, domain.Id, domain.SchemeVersion);

        const string insertKeySql = """
            INSERT INTO crypto_key (id, purpose, algorithm, encrypted_key, key_check_value, status)
            VALUES (@Id, 'masking', 'aes256-gcm', @EncryptedKey, @KeyCheckValue, 'active')
            """;

        await connection.ExecuteAsync(new CommandDefinition(insertKeySql, new
        {
            Id = wrapped.KeyId,
            EncryptedKey = WrappedKeyCodec.Combine(wrapped.Nonce, wrapped.Ciphertext, wrapped.Tag),
            wrapped.KeyCheckValue
        }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

        const string insertDomainSql = """
            INSERT INTO identity_domain (id, policy_id, name, method, format, canonicalization, scheme_version, key_id)
            VALUES (@Id, @PolicyId, @Name, @Method, @Format::jsonb, @Canonicalization::jsonb, @SchemeVersion, @KeyId)
            """;

        await connection.ExecuteAsync(new CommandDefinition(insertDomainSql, new
        {
            domain.Id,
            PolicyId = policyId,
            domain.Name,
            Method = PolicyJsonMapping.ToMethodString(domain.Method),
            Format = PolicyJsonMapping.SerializeFormat(domain.Format),
            Canonicalization = PolicyJsonMapping.SerializeCanonicalization(domain.Canonicalization),
            domain.SchemeVersion,
            KeyId = wrapped.KeyId
        }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private static async Task InsertRuleAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid policyId, MaskingRule rule, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO masking_rule (id, policy_id, schema_name, table_name, column_name, identity_domain_id, method, params)
            VALUES (@Id, @PolicyId, @SchemaName, @TableName, @ColumnName, @IdentityDomainId, @Method, @Params::jsonb)
            """;

        await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            rule.Id,
            PolicyId = policyId,
            rule.SchemaName,
            rule.TableName,
            rule.ColumnName,
            rule.IdentityDomainId,
            Method = rule.Method is { } method ? PolicyJsonMapping.ToMethodString(method) : null,
            Params = rule.ParamsJson
        }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private static async Task<MaskingPolicy> LoadAggregateAsync(
        NpgsqlConnection connection, PolicyRow policyRow, CancellationToken cancellationToken)
    {
        var domainRows = (await connection.QueryAsync<IdentityDomainRow>(new CommandDefinition(
            """
            SELECT id AS "Id", name AS "Name", method AS "Method", format::text AS "Format",
                   canonicalization::text AS "Canonicalization", scheme_version AS "SchemeVersion"
            FROM identity_domain WHERE policy_id = @PolicyId
            """,
            new { PolicyId = policyRow.Id }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var ruleRows = (await connection.QueryAsync<MaskingRuleRow>(new CommandDefinition(
            """
            SELECT id AS "Id", schema_name AS "SchemaName", table_name AS "TableName", column_name AS "ColumnName",
                   identity_domain_id AS "IdentityDomainId", method AS "Method", params::text AS "Params"
            FROM masking_rule WHERE policy_id = @PolicyId
            """,
            new { PolicyId = policyRow.Id }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var domains = domainRows.Select(row => new IdentityDomain(
            row.Id,
            row.Name,
            PolicyJsonMapping.ToMaskingMethod(row.Method),
            PolicyJsonMapping.DeserializeFormat(row.Format),
            PolicyJsonMapping.DeserializeCanonicalization(row.Canonicalization),
            row.SchemeVersion));

        var rules = ruleRows.Select(row => row.IdentityDomainId is { } domainId
            ? MaskingRule.ForIdentityDomain(row.Id, row.SchemaName, row.TableName, row.ColumnName, domainId)
            : MaskingRule.Standalone(
                row.Id, row.SchemaName, row.TableName, row.ColumnName,
                PolicyJsonMapping.ToMaskingMethod(row.Method
                    ?? throw new InvalidOperationException($"La regla standalone {row.Id} no tiene method.")),
                row.Params));

        return MaskingPolicy.Reconstitute(
            policyRow.Id, policyRow.DataSourceId, policyRow.Name, policyRow.Version,
            PolicyJsonMapping.ToPolicyStatus(policyRow.Status), policyRow.CreatedAt, domains, rules);
    }

    private sealed class PolicyRow
    {
        public Guid Id { get; init; }
        public Guid DataSourceId { get; init; }
        public string Name { get; init; } = string.Empty;
        public int Version { get; init; }
        public string Status { get; init; } = string.Empty;
        public DateTimeOffset CreatedAt { get; init; }
    }

    private sealed class IdentityDomainRow
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Method { get; init; } = string.Empty;
        public string Format { get; init; } = "{}";
        public string Canonicalization { get; init; } = "{}";
        public int SchemeVersion { get; init; }
    }

    private sealed class MaskingRuleRow
    {
        public Guid Id { get; init; }
        public string SchemaName { get; init; } = string.Empty;
        public string TableName { get; init; } = string.Empty;
        public string ColumnName { get; init; } = string.Empty;
        public Guid? IdentityDomainId { get; init; }
        public string? Method { get; init; }
        public string? Params { get; init; }
    }
}
