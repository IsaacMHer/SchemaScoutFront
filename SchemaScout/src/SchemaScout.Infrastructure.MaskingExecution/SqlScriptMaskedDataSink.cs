using System.Globalization;
using System.Text;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.MaskingExecution;

/// <summary>
/// Sink modo <see cref="MaskedSinkKind.SqlScript"/> (ADR-014 §A): mismo pipeline, escritor distinto
/// — genera un script de <c>UPDATE</c>s (con los mismos wrappers de neutralización de FKs) que el
/// cliente aplica por su cuenta. Cero acceso de escritura del producto: nunca abre una conexión al
/// destino. Los valores se escriben como literales (no parametrizados): es un artefacto para
/// aplicarse una vez, no una consulta preparada reutilizable.
/// </summary>
public sealed class SqlScriptMaskedDataSink(DatabaseEngine engine, string outputPath) : IMaskedDataSink, IAsyncDisposable
{
    /// <summary>Clave de <see cref="SinkRunContext.Options"/> con la ruta del archivo de script a generar.</summary>
    public const string OutputPathOptionKey = "outputPath";

    private readonly Dictionary<QualifiedTableName, long> _rowsWrittenByTable = new();
    private StreamWriter? _writer;
    private SinkRunContext? _context;

    public MaskedSinkKind Kind => MaskedSinkKind.SqlScript;

    public async Task<SinkPreflightReport> PreflightAsync(SinkRunContext context, CancellationToken cancellationToken = default)
    {
        _context = context;
        var issues = new List<PreflightIssue>();

        try
        {
            var writer = await EnsureWriterAsync(cancellationToken).ConfigureAwait(false);
            await writer.WriteLineAsync($"-- SchemaScout run {context.RunId} — generado {DateTimeOffset.UtcNow:O}").ConfigureAwait(false);
            await writer.WriteLineAsync("-- Aplique este script completo en una sola transacción sobre la copia restaurada.").ConfigureAwait(false);
            await WriteForeignKeyToggleAsync(writer, disable: true, context).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            issues.Add(new PreflightIssue(PreflightSeverity.Blocking, "output_path_unwritable",
                $"No se pudo abrir '{outputPath}' para escritura: {ex.Message}", null));
            return new SinkPreflightReport(false, issues);
        }

        issues.Add(new PreflightIssue(PreflightSeverity.Warning, "manual_application_required",
            "El modo SqlScript no verifica automáticamente la aplicación del script: la integridad referencial se confirma al aplicarlo, no antes.", null));

        return new SinkPreflightReport(true, issues);
    }

    public async Task OpenTableAsync(TableWritePlan plan, CancellationToken cancellationToken = default)
    {
        var writer = await EnsureWriterAsync(cancellationToken).ConfigureAwait(false);
        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync($"-- Tabla: {plan.Table}").ConfigureAwait(false);
    }

    public async Task WriteBatchAsync(TableWritePlan plan, IReadOnlyList<MaskedRow> rows, CancellationToken cancellationToken = default)
    {
        var writer = await EnsureWriterAsync(cancellationToken).ConfigureAwait(false);

        foreach (var row in rows)
        {
            await writer.WriteLineAsync(BuildUpdateStatement(plan, row)).ConfigureAwait(false);
        }

        _rowsWrittenByTable[plan.Table] = _rowsWrittenByTable.GetValueOrDefault(plan.Table) + rows.Count;
    }

    public Task<TableWriteResult> CloseTableAsync(TableWritePlan plan, CancellationToken cancellationToken = default) =>
        Task.FromResult(new TableWriteResult(_rowsWrittenByTable.GetValueOrDefault(plan.Table), Checksum: null));

    public async Task CompleteAsync(SinkCompletion completion, CancellationToken cancellationToken = default)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("CompleteAsync llamado antes de PreflightAsync.");
        }

        var writer = await EnsureWriterAsync(cancellationToken).ConfigureAwait(false);
        await writer.WriteLineAsync().ConfigureAwait(false);
        await WriteForeignKeyToggleAsync(writer, disable: false, _context).ConfigureAwait(false);
        await writer.WriteLineAsync("-- Fin del script. Verifique huérfanos con un anti-join antes de dar por buena la corrida.").ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteForeignKeyToggleAsync(StreamWriter writer, bool disable, SinkRunContext context)
    {
        var tables = context.Tables.Select(t => t.Table).ToList();

        switch (engine)
        {
            case DatabaseEngine.MySql:
                await writer.WriteLineAsync($"SET FOREIGN_KEY_CHECKS={(disable ? 0 : 1)};").ConfigureAwait(false);
                break;

            case DatabaseEngine.SqlServer:
                foreach (var table in tables)
                {
                    var action = disable ? "NOCHECK CONSTRAINT ALL" : "WITH CHECK CHECK CONSTRAINT ALL";
                    await writer.WriteLineAsync($"ALTER TABLE {QuoteSqlServer(table)} {action};").ConfigureAwait(false);
                }

                break;

            case DatabaseEngine.PostgreSql:
                var relevant = context.ForeignKeys.Where(fk => tables.Contains(fk.ChildTable) || tables.Contains(fk.ParentTable)).ToList();
                foreach (var fk in relevant)
                {
                    if (disable)
                    {
                        await writer.WriteLineAsync($"ALTER TABLE {QuotePostgres(fk.ChildTable)} DROP CONSTRAINT {QuoteIdentifierPostgres(fk.ConstraintName)};")
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        var childColumns = string.Join(", ", fk.Columns.OrderBy(c => c.Position).Select(c => QuoteIdentifierPostgres(c.ChildColumn)));
                        var parentColumns = string.Join(", ", fk.Columns.OrderBy(c => c.Position).Select(c => QuoteIdentifierPostgres(c.ParentColumn)));
                        await writer.WriteLineAsync(
                            $"ALTER TABLE {QuotePostgres(fk.ChildTable)} ADD CONSTRAINT {QuoteIdentifierPostgres(fk.ConstraintName)} " +
                            $"FOREIGN KEY ({childColumns}) REFERENCES {QuotePostgres(fk.ParentTable)} ({parentColumns});").ConfigureAwait(false);
                    }
                }

                break;
        }
    }

    private string BuildUpdateStatement(TableWritePlan plan, MaskedRow row)
    {
        var setClauses = plan.MaskedColumns
            .Select((column, i) => $"{QuoteIdentifier(column.ColumnName)} = {FormatLiteral(row.Values[i])}");
        var whereClauses = plan.KeyColumns
            .Select((name, i) => $"{QuoteIdentifier(name)} = {FormatLiteral(row.Key.Values[i])}");

        var table = engine == DatabaseEngine.PostgreSql ? QuotePostgres(plan.Table)
            : engine == DatabaseEngine.SqlServer ? QuoteSqlServer(plan.Table)
            : QuoteMySql(plan.Table);

        return $"UPDATE {table} SET {string.Join(", ", setClauses)} WHERE {string.Join(" AND ", whereClauses)};";
    }

    private string QuoteIdentifier(string identifier) => engine switch
    {
        DatabaseEngine.PostgreSql => QuoteIdentifierPostgres(identifier),
        DatabaseEngine.SqlServer => $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]",
        _ => $"`{identifier.Replace("`", "``", StringComparison.Ordinal)}`"
    };

    private static string QuoteIdentifierPostgres(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static string QuotePostgres(QualifiedTableName table) => $"{QuoteIdentifierPostgres(table.Schema)}.{QuoteIdentifierPostgres(table.Name)}";

    private static string QuoteSqlServer(QualifiedTableName table) =>
        $"[{table.Schema.Replace("]", "]]", StringComparison.Ordinal)}].[{table.Name.Replace("]", "]]", StringComparison.Ordinal)}]";

    private static string QuoteMySql(QualifiedTableName table) =>
        $"`{table.Schema.Replace("`", "``", StringComparison.Ordinal)}`.`{table.Name.Replace("`", "``", StringComparison.Ordinal)}`";

    private static string FormatLiteral(object? value) => value switch
    {
        null => "NULL",
        bool b => b ? "1" : "0",
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        DateTime dt => $"'{dt:yyyy-MM-dd HH:mm:ss.fffffff}'",
        DateTimeOffset dto => $"'{dto:yyyy-MM-dd HH:mm:ss.fffffffzzz}'",
        DateOnly d => $"'{d:yyyy-MM-dd}'",
        TimeOnly t => $"'{t:HH:mm:ss.fffffff}'",
        Guid g => $"'{g:D}'",
        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal =>
            Convert.ToString(value, CultureInfo.InvariantCulture)!,
        string s => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'",
        _ => "'" + Convert.ToString(value, CultureInfo.InvariantCulture)!.Replace("'", "''", StringComparison.Ordinal) + "'"
    };

    private async Task<StreamWriter> EnsureWriterAsync(CancellationToken cancellationToken)
    {
        if (_writer is not null)
        {
            return _writer;
        }

        await Task.CompletedTask.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        _writer = new StreamWriter(outputPath, append: false, Encoding.UTF8);
        return _writer;
    }

    public async ValueTask DisposeAsync()
    {
        if (_writer is not null)
        {
            await _writer.DisposeAsync().ConfigureAwait(false);
        }
    }
}
