using System.Data;
using System.Data.Common;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.MaskingExecution.Dialects;

namespace SchemaScout.Infrastructure.MaskingExecution;

/// <summary>
/// Sink modo <see cref="MaskedSinkKind.DirectUpdate"/> (ADR-014 §A, modo primario del MVP): UPDATE
/// por clave sobre la copia restaurada por el cliente. Mantiene UNA conexión abierta durante todo el
/// run (1 escritor por run, §F); un commit por lote (§E).
/// </summary>
public sealed class DirectUpdateMaskedDataSink(
    IMaskingDialect targetDialect,
    string targetConnectionString,
    ISecretStore sourceSecrets,
    IEnumerable<IMaskingDialect> dialects) : IMaskedDataSink, IAsyncDisposable
{
    private readonly Dictionary<QualifiedTableName, long> _rowsWrittenByTable = new();
    private DbConnection? _connection;
    private SinkRunContext? _context;
    private IReadOnlyList<QualifiedTableName> _disabledTables = Array.Empty<QualifiedTableName>();
    private bool _foreignKeysRevalidateOnEnable;

    public MaskedSinkKind Kind => MaskedSinkKind.DirectUpdate;

    public async Task<SinkPreflightReport> PreflightAsync(SinkRunContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        var issues = new List<PreflightIssue>();
        var connection = await EnsureConnectionAsync(cancellationToken).ConfigureAwait(false);

        // Mitigación #2 (ADR-014 §A): probar que destino ≠ fuente por fingerprint de instancia. Si
        // no se puede PROBAR que son bases distintas, el run no arranca.
        string? targetFingerprint = null;
        try
        {
            targetFingerprint = await targetDialect.GetInstanceFingerprintAsync(connection, cancellationToken).ConfigureAwait(false);

            var sourceResolved = await sourceSecrets.ResolveAsync(context.Source, cancellationToken).ConfigureAwait(false);
            var sourceDialect = ResolveDialect(context.Source.Engine);
            await using var sourceConnection = sourceDialect.CreateConnection(sourceResolved.ConnectionString);
            await sourceConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var sourceFingerprint = await sourceDialect.GetInstanceFingerprintAsync(sourceConnection, cancellationToken).ConfigureAwait(false);

            if (string.Equals(targetFingerprint, sourceFingerprint, StringComparison.Ordinal))
            {
                issues.Add(Blocking("target_equals_source",
                    "El destino tiene el mismo fingerprint de instancia que la fuente: no se puede probar que son bases distintas."));
            }
        }
        catch (Exception ex)
        {
            issues.Add(Blocking("fingerprint_unavailable", $"No se pudo comparar el fingerprint de destino y fuente: {ex.Message}"));
        }

        // Mitigación #3 (ADR-014 §A): marker en destino — un destino jamás mezcla key_versions de un
        // mismo dominio entre runs completados.
        await targetDialect.EnsureMarkerTableAsync(connection, cancellationToken).ConfigureAwait(false);
        var previousEntries = await targetDialect.ReadMarkerEntriesAsync(connection, cancellationToken).ConfigureAwait(false);

        foreach (var previous in previousEntries)
        {
            foreach (var (domainId, keyVersion) in context.KeyVersionsByDomain)
            {
                if (previous.KeyVersionsByDomain.TryGetValue(domainId, out var previousVersion) && previousVersion != keyVersion)
                {
                    issues.Add(Blocking("key_version_mismatch",
                        $"El destino ya contiene el run {previous.RunId} con key_version {previousVersion} para el dominio {domainId}; " +
                        $"este run usaría {keyVersion}. Un destino nunca mezcla versiones de clave de un mismo dominio."));
                }
            }
        }

        if (issues.Any(i => i.Severity == PreflightSeverity.Blocking))
        {
            return new SinkPreflightReport(false, issues);
        }

        // Mitigación #4 (ADR-014 §A): neutralización explícita de FKs — ningún orden topológico
        // funciona con constraints inmediatas. La cobertura simétrica del preflight de dominio
        // (ReferentialIntegrityPreflight) garantiza que context.Tables ya cubre ambos extremos de
        // cualquier FK relevante.
        _disabledTables = context.Tables.Select(t => t.Table).ToList();
        await targetDialect.DisableForeignKeysAsync(connection, _disabledTables, context.ForeignKeys, cancellationToken).ConfigureAwait(false);

        return new SinkPreflightReport(true, issues);
    }

    public async Task OpenTableAsync(TableWritePlan plan, CancellationToken cancellationToken = default) =>
        await EnsureConnectionAsync(cancellationToken).ConfigureAwait(false);

    public async Task WriteBatchAsync(TableWritePlan plan, IReadOnlyList<MaskedRow> rows, CancellationToken cancellationToken = default)
    {
        var connection = await EnsureConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        foreach (var row in rows)
        {
            using var command = targetDialect.CreateUpdateCommand(connection, plan, row);
            command.Transaction = transaction;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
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

        var connection = await EnsureConnectionAsync(cancellationToken).ConfigureAwait(false);
        _foreignKeysRevalidateOnEnable = await targetDialect
            .EnableForeignKeysAsync(connection, _disabledTables, _context.ForeignKeys, cancellationToken).ConfigureAwait(false);

        // Prueba empírica de cierre (ADR-014 §C): si el motor no revalida al rehabilitar (MySQL),
        // el conteo de huérfanos es OBLIGATORIO; en los demás corre igual como doble check.
        var relevantForeignKeys = _context.ForeignKeys
            .Where(fk => _disabledTables.Contains(fk.ChildTable) || _disabledTables.Contains(fk.ParentTable))
            .ToList();

        long totalOrphans = 0;
        foreach (var fk in relevantForeignKeys)
        {
            totalOrphans += await targetDialect.CountForeignKeyOrphansAsync(connection, fk, cancellationToken).ConfigureAwait(false);
        }

        if (totalOrphans > 0)
        {
            throw new InvalidOperationException(
                $"Verificación de integridad post-run encontró {totalOrphans} filas huérfanas entre {relevantForeignKeys.Count} FK(s) " +
                $"neutralizadas (revalidación automática: {_foreignKeysRevalidateOnEnable}). El run no cierra limpio.");
        }

        await targetDialect.WriteMarkerEntryAsync(
            connection, new MarkerEntry(completion.RunId, _context.KeyVersionsByDomain, completion.FinishedAt), cancellationToken)
            .ConfigureAwait(false);
    }

    private IMaskingDialect ResolveDialect(SchemaScout.Domain.TypeSystem.DatabaseEngine engine) =>
        dialects.FirstOrDefault(d => d.Engine == engine)
            ?? throw new NotSupportedException($"No hay IMaskingDialect registrado para {engine}.");

    private async Task<DbConnection> EnsureConnectionAsync(CancellationToken cancellationToken)
    {
        _connection ??= targetDialect.CreateConnection(targetConnectionString);

        if (_connection.State != ConnectionState.Open)
        {
            await _connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        return _connection;
    }

    private static PreflightIssue Blocking(string code, string detail) => new(PreflightSeverity.Blocking, code, detail, null);

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }
}
