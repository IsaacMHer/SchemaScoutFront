using System.Data;
using System.Data.Common;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.MaskingExecution.Dialects;

namespace SchemaScout.Infrastructure.MaskingExecution;

/// <summary>
/// Lector keyset genérico sobre ADO.NET (ADR-014 §B): un dialecto por motor decide el SQL, esta
/// clase solo materializa filas y calcula la siguiente clave. Mantiene UNA conexión abierta durante
/// todo el run (1 lector por run, §F).
/// </summary>
public sealed class AdoTableDataReader(IMaskingDialect dialect, string connectionString) : ITableDataReader, IAsyncDisposable
{
    private DbConnection? _connection;

    public async Task<TableBatch> ReadBatchAsync(
        TableReadPlan plan, RowKey? after, int maxRows, CancellationToken cancellationToken = default)
    {
        var connection = await EnsureConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = dialect.CreateSelectCommand(connection, plan, after, maxRows);

        var selectedColumns = plan.SelectedColumns;
        var keyIndexes = plan.OrderingKeyColumns
            .Select(name => IndexOf(selectedColumns, name))
            .ToList();

        var rows = new List<IReadOnlyList<object?>>();

        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var values = new object?[selectedColumns.Count];
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }

                rows.Add(values);
            }
        }

        if (plan.OrderingKeyColumns.Count == 0)
        {
            // Sin clave elegible: pasada única completa (ADR-014 §B).
            return new TableBatch(rows, null, EndOfTable: true);
        }

        var lastKey = rows.Count > 0 ? new RowKey(keyIndexes.Select(i => rows[^1][i]).ToList()) : after;
        return new TableBatch(rows, lastKey, EndOfTable: rows.Count < maxRows);
    }

    private static int IndexOf(IReadOnlyList<ColumnDef> columns, string name)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (string.Equals(columns[i].Name, name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        throw new InvalidOperationException($"La columna de clave '{name}' no está en la proyección seleccionada.");
    }

    private async Task<DbConnection> EnsureConnectionAsync(CancellationToken cancellationToken)
    {
        _connection ??= dialect.CreateConnection(connectionString);

        if (_connection.State != ConnectionState.Open)
        {
            await _connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        return _connection;
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>Resuelve el <see cref="ITableDataReader"/> por motor (ADR-014 §B), simétrico a <c>ISchemaIntrospectorResolver</c>.</summary>
public sealed class AdoTableDataReaderFactory(ISecretStore secrets, IEnumerable<IMaskingDialect> dialects) : ITableDataReaderFactory
{
    public async Task<ITableDataReader> CreateAsync(DataSourceRef source, CancellationToken cancellationToken = default)
    {
        var dialect = dialects.FirstOrDefault(d => d.Engine == source.Engine)
            ?? throw new NotSupportedException($"No hay IMaskingDialect registrado para {source.Engine}.");

        var resolved = await secrets.ResolveAsync(source, cancellationToken).ConfigureAwait(false);
        return new AdoTableDataReader(dialect, resolved.ConnectionString);
    }
}
