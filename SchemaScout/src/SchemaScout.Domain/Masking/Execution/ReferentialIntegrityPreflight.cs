using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>
/// Condiciones ESTÁTICAS de integridad referencial (ADR-014 §C): se verifican sin tocar datos, solo
/// con el snapshot fijado y la política Activa fijada. Se ejecuta antes de someter el run (falla
/// rápido, sin siquiera crear el <see cref="MaskingRun"/>) — distinto del preflight del
/// <see cref="IMaskedDataSink"/>, que sí toca el destino (fingerprint, permisos, FKs/triggers) y
/// corre al arrancar el motor.
/// </summary>
public static class ReferentialIntegrityPreflight
{
    /// <summary>Sobre este umbral (o estimación desconocida), una tabla sin clave de paginación es una advertencia, no un bloqueo (ADR-014 §B).</summary>
    private const long NoKeyTableSizeWarningThreshold = 5_000_000;

    public static IReadOnlyList<PreflightIssue> Check(SchemaSnapshot snapshot, MaskingPolicy policy, MaskingProviderCatalog providers)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(providers);

        var issues = new List<PreflightIssue>();
        var resolvedByColumn = new Dictionary<ColumnRef, ResolvedMaskingRule>();

        foreach (var rule in policy.Rules)
        {
            var tableName = new QualifiedTableName(rule.SchemaName, rule.TableName);
            var columnRef = new ColumnRef(rule.SchemaName, rule.TableName, rule.ColumnName);
            var table = snapshot.FindTable(tableName);

            if (table is null)
            {
                issues.Add(Blocking("table_missing", tableName,
                    $"La regla sobre {columnRef} referencia una tabla que no existe en el snapshot fijado."));
                continue;
            }

            var column = table.Columns.FirstOrDefault(c => string.Equals(c.Name, rule.ColumnName, StringComparison.Ordinal));
            if (column is null)
            {
                issues.Add(Blocking("column_missing", tableName,
                    $"La regla sobre {columnRef} referencia una columna que no existe en {tableName}."));
                continue;
            }

            if (column.IsAutoIncrement || column.IsComputed || column.Type.Facets.IsEngineGenerated)
            {
                issues.Add(Blocking("rule_on_generated_column", tableName,
                    $"{columnRef} es auto-generada o computada: nunca se lee ni se escribe (ADR-014 §C); quite la regla."));
                continue;
            }

            var resolved = MaskingRuleResolver.Resolve(rule, policy);
            if (resolved.RequiresUnprovisionedKey)
            {
                issues.Add(Blocking("standalone_key_unavailable", tableName,
                    $"{columnRef} usa '{resolved.Method}' standalone, que necesita una clave determinista; el modelo actual de " +
                    "MaskingPolicy solo provisiona claves para IdentityDomain (ver ADR-014, MaskingRuleResolver)."));
                continue;
            }

            if (providers.TryResolve(resolved.Method, resolved.OutputDomain) is null)
            {
                issues.Add(Blocking("no_provider_for_rule", tableName,
                    $"Ningún IMaskingProvider registrado implementa '{resolved.Method}' para el dominio de {columnRef}."));
                continue;
            }

            resolvedByColumn[columnRef] = resolved;
        }

        CheckSymmetricForeignKeyCoverage(snapshot, resolvedByColumn, issues);
        CheckKeyColumnInjectivity(snapshot, resolvedByColumn, providers, issues);
        CheckNoKeyTableSize(snapshot, policy, issues);

        return issues;
    }

    /// <summary>Tabla sin PK ni índice único NOT NULL elegible: se procesa en una única pasada streaming sin checkpoints intermedios (ADR-014 §B). Advertencia, no bloqueo — el llamador debe reconocerla explícitamente para someter el run.</summary>
    private static void CheckNoKeyTableSize(SchemaSnapshot snapshot, MaskingPolicy policy, List<PreflightIssue> issues)
    {
        foreach (var table in MaskingRunPlanner.Plan(snapshot, policy).Tables)
        {
            if (table.ReadPlan.OrderingKeyColumns.Count > 0)
            {
                continue;
            }

            var estimate = table.WritePlan.EstimatedRows;
            if (estimate is null || estimate > NoKeyTableSizeWarningThreshold)
            {
                issues.Add(new PreflightIssue(PreflightSeverity.Warning, "no_key_large_table",
                    $"{table.Table} no tiene PK ni índice único con columnas NOT NULL: se procesa en una única pasada sin checkpoints intermedios. Estimación de filas: {(estimate?.ToString() ?? "desconocida")}.",
                    table.Table));
            }
        }
    }

    /// <summary>Para toda FK declarada en la que al menos un extremo se enmascara, ambos extremos deben compartir IdentityDomain.</summary>
    private static void CheckSymmetricForeignKeyCoverage(
        SchemaSnapshot snapshot, IReadOnlyDictionary<ColumnRef, ResolvedMaskingRule> resolvedByColumn, List<PreflightIssue> issues)
    {
        foreach (var fk in snapshot.ForeignKeys)
        {
            foreach (var pair in fk.Columns)
            {
                var childRef = new ColumnRef(fk.ChildTable.Schema, fk.ChildTable.Name, pair.ChildColumn);
                var parentRef = new ColumnRef(fk.ParentTable.Schema, fk.ParentTable.Name, pair.ParentColumn);

                var childResolved = resolvedByColumn.GetValueOrDefault(childRef);
                var parentResolved = resolvedByColumn.GetValueOrDefault(parentRef);

                if (childResolved is null && parentResolved is null)
                {
                    continue;
                }

                if (childResolved is null || parentResolved is null)
                {
                    issues.Add(Blocking("asymmetric_fk_coverage", fk.ChildTable,
                        $"La FK '{fk.ConstraintName}' enmascara solo un extremo ({(childResolved is null ? parentRef : childRef)}): " +
                        "ambos extremos deben compartir IdentityDomain, o ninguno debe enmascararse."));
                    continue;
                }

                var childDomainId = childResolved.IdentityDomain?.Id;
                var parentDomainId = parentResolved.IdentityDomain?.Id;

                if (childDomainId is null || parentDomainId is null || childDomainId != parentDomainId)
                {
                    issues.Add(Blocking("fk_identity_domain_mismatch", fk.ChildTable,
                        $"La FK '{fk.ConstraintName}' enmascara ambos extremos ({childRef} / {parentRef}) pero no comparten el mismo IdentityDomain: el join se rompe."));
                }
            }
        }
    }

    /// <summary>Un método no inyectivo sobre una PK, constraint única o columna de FK es error de preflight, no advertencia.</summary>
    private static void CheckKeyColumnInjectivity(
        SchemaSnapshot snapshot, IReadOnlyDictionary<ColumnRef, ResolvedMaskingRule> resolvedByColumn,
        MaskingProviderCatalog providers, List<PreflightIssue> issues)
    {
        foreach (var table in snapshot.Tables)
        {
            foreach (var columnName in KeyColumnNames(table, snapshot))
            {
                var columnRef = new ColumnRef(table.Name.Schema, table.Name.Name, columnName);
                if (!resolvedByColumn.TryGetValue(columnRef, out var resolved))
                {
                    continue;
                }

                var provider = providers.TryResolve(resolved.Method, resolved.OutputDomain);
                if (provider is not null && !provider.DescribeCapabilities().IsInjective)
                {
                    issues.Add(Blocking("non_injective_on_key_column", table.Name,
                        $"{columnRef} participa en una PK, constraint única o FK, pero su método '{resolved.Method}' no es inyectivo: colisiones fusionarían identidades distintas."));
                }
            }
        }
    }

    private static IEnumerable<string> KeyColumnNames(TableDef table, SchemaSnapshot snapshot)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        if (table.PrimaryKey is { } pk)
        {
            foreach (var c in pk.Columns)
            {
                names.Add(c.ColumnName);
            }
        }

        foreach (var unique in table.UniqueConstraints)
        {
            foreach (var c in unique.Columns)
            {
                names.Add(c.ColumnName);
            }
        }

        foreach (var fk in snapshot.ForeignKeys)
        {
            if (fk.ChildTable == table.Name)
            {
                foreach (var pair in fk.Columns)
                {
                    names.Add(pair.ChildColumn);
                }
            }

            if (fk.ParentTable == table.Name)
            {
                foreach (var pair in fk.Columns)
                {
                    names.Add(pair.ParentColumn);
                }
            }
        }

        return names;
    }

    private static PreflightIssue Blocking(string code, QualifiedTableName table, string detail) =>
        new(PreflightSeverity.Blocking, code, detail, table);
}
