using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>
/// Construye el <see cref="MaskingRunPlan"/> de un run a partir del snapshot fijado y la política
/// Activa fijada (ADR-014 §B/§E/§F). Servicio de dominio puro: mismo snapshot + misma política
/// SIEMPRE producen el mismo plan (ambos son inmutables una vez referenciados), por eso el plan no
/// necesita persistirse aparte para que la reanudación lo reproduzca exactamente.
/// </summary>
public static class MaskingRunPlanner
{
    public static MaskingRunPlan Plan(SchemaSnapshot snapshot, MaskingPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(policy);

        var ordered = new List<(TableExecutionPlan Plan, long SortKey, string SortName)>();

        foreach (var group in policy.Rules.GroupBy(r => new QualifiedTableName(r.SchemaName, r.TableName)))
        {
            var table = snapshot.FindTable(group.Key);
            if (table is null)
            {
                // La tabla no existe en el snapshot fijado: ReferentialIntegrityPreflight debería
                // haber bloqueado el run antes de llegar aquí (ADR-014 §C, completitud de alcance).
                // Se ignora en vez de lanzar para que Plan() sea seguro de invocar aun sin preflight previo.
                continue;
            }

            var maskedColumns = ResolveMaskedColumns(table, group);
            if (maskedColumns.Count == 0)
            {
                continue;
            }

            var keyColumns = SelectOrderingKey(table);
            var selectedColumns = BuildSelectedColumns(table, keyColumns, maskedColumns);
            var keyColumnNames = keyColumns.Select(c => c.Name).ToList();

            var readPlan = new TableReadPlan(table.Name, keyColumnNames, selectedColumns);
            var writePlan = new TableWritePlan(table.Name, keyColumnNames, maskedColumns, table.RowCountEstimate);

            ordered.Add((
                new TableExecutionPlan(table.Name, readPlan, writePlan),
                table.RowCountEstimate ?? long.MaxValue,
                table.Name.ToString()));
        }

        var tables = ordered
            .OrderBy(t => t.SortKey)
            .ThenBy(t => t.SortName, StringComparer.Ordinal)
            .Select(t => t.Plan)
            .ToList();

        var schemeVersions = policy.IdentityDomains.ToDictionary(d => d.Id, d => d.SchemeVersion);
        var keyVersions = policy.IdentityDomains.ToDictionary(d => d.Id, d => d.KeyReference.KeyVersion);

        return new MaskingRunPlan(tables, schemeVersions, keyVersions);
    }

    private static List<MaskedColumnPlan> ResolveMaskedColumns(TableDef table, IEnumerable<MaskingRule> rules)
    {
        var result = new List<MaskedColumnPlan>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rule in rules)
        {
            var column = table.Columns.FirstOrDefault(c => string.Equals(c.Name, rule.ColumnName, StringComparison.Ordinal));
            if (column is null || column.IsAutoIncrement || column.IsComputed || column.Type.Facets.IsEngineGenerated)
            {
                // Ídem: ReferentialIntegrityPreflight bloquea columnas inexistentes o auto-generadas
                // con regla (ADR-014 §C). Defensivo, no autoritativo.
                continue;
            }

            if (seen.Add(column.Name))
            {
                result.Add(new MaskedColumnPlan(column.Name, column.Type));
            }
        }

        return result;
    }

    /// <summary>
    /// PK si existe y ninguna de sus columnas es nullable; si no, el mejor índice único (menos
    /// columnas primero, desempate por nombre) cuyas columnas sean TODAS NOT NULL; si ninguno
    /// aplica, lista vacía (pasada única, ADR-014 §B: los predicados <c>&gt;</c> con NULL no definen
    /// un orden total, así que las claves únicas con columnas NULL se descartan).
    /// </summary>
    private static IReadOnlyList<ColumnDef> SelectOrderingKey(TableDef table)
    {
        if (table.PrimaryKey is { } pk && AllColumnsNotNull(table, pk))
        {
            return OrderedColumns(table, pk);
        }

        var candidate = table.UniqueConstraints
            .Where(idx => AllColumnsNotNull(table, idx))
            .OrderBy(idx => idx.Columns.Count)
            .ThenBy(idx => idx.Name, StringComparer.Ordinal)
            .FirstOrDefault();

        return candidate is null ? Array.Empty<ColumnDef>() : OrderedColumns(table, candidate);
    }

    private static bool AllColumnsNotNull(TableDef table, IndexDef index) =>
        index.Columns.All(ic => table.Columns.Any(c => string.Equals(c.Name, ic.ColumnName, StringComparison.Ordinal) && !c.IsNullable));

    private static IReadOnlyList<ColumnDef> OrderedColumns(TableDef table, IndexDef index) => index.Columns
        .OrderBy(ic => ic.Position)
        .Select(ic => table.Columns.First(c => string.Equals(c.Name, ic.ColumnName, StringComparison.Ordinal)))
        .ToList();

    private static IReadOnlyList<ColumnDef> BuildSelectedColumns(
        TableDef table, IReadOnlyList<ColumnDef> keyColumns, IReadOnlyList<MaskedColumnPlan> maskedColumns)
    {
        var selected = new List<ColumnDef>(keyColumns);
        var selectedNames = new HashSet<string>(keyColumns.Select(c => c.Name), StringComparer.Ordinal);

        foreach (var masked in maskedColumns)
        {
            if (selectedNames.Add(masked.ColumnName))
            {
                selected.Add(table.Columns.First(c => string.Equals(c.Name, masked.ColumnName, StringComparison.Ordinal)));
            }
        }

        return selected;
    }
}
