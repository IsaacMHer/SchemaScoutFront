using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.MaskingExecution.Tests.Support;

/// <summary>
/// Lector en memoria con paginación keyset real sobre UNA columna de orden (suficiente para los
/// escenarios de test: PK simple). Simula el contrato exacto de <see cref="ITableDataReader"/>:
/// EndOfTable cuando la página vino más corta que <c>maxRows</c>, pasada única completa cuando no
/// hay clave elegible.
/// </summary>
internal sealed class FakeTableDataReader : ITableDataReader
{
    private readonly Dictionary<QualifiedTableName, List<Dictionary<string, object?>>> _rowsByTable = [];

    public List<(QualifiedTableName Table, int MaxRows)> Calls { get; } = [];

    public void Seed(QualifiedTableName table, IEnumerable<Dictionary<string, object?>> rows) =>
        _rowsByTable[table] = rows.ToList();

    public Task<TableBatch> ReadBatchAsync(TableReadPlan plan, RowKey? after, int maxRows, CancellationToken cancellationToken = default)
    {
        Calls.Add((plan.Table, maxRows));
        var allRows = _rowsByTable.GetValueOrDefault(plan.Table) ?? [];

        if (plan.OrderingKeyColumns.Count == 0)
        {
            var everything = allRows.Select(r => Project(plan, r)).ToList();
            return Task.FromResult(new TableBatch(everything, null, EndOfTable: true));
        }

        var keyColumn = plan.OrderingKeyColumns[0];
        var ordered = allRows.OrderBy(r => (IComparable)r[keyColumn]!).ToList();

        IEnumerable<Dictionary<string, object?>> filtered = ordered;
        if (after is not null)
        {
            var afterValue = (IComparable)after.Values[0]!;
            filtered = ordered.Where(r => ((IComparable)r[keyColumn]!).CompareTo(afterValue) > 0);
        }

        var page = filtered.Take(maxRows).ToList();
        var rows = page.Select(r => Project(plan, r)).ToList();
        var lastKey = page.Count > 0 ? new RowKey([page[^1][keyColumn]]) : after;

        return Task.FromResult(new TableBatch(rows, lastKey, EndOfTable: page.Count < maxRows));
    }

    private static IReadOnlyList<object?> Project(TableReadPlan plan, Dictionary<string, object?> row) =>
        plan.SelectedColumns.Select(c => row.GetValueOrDefault(c.Name)).ToList();
}
