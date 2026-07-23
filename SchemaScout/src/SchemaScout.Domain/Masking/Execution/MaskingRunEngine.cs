using SchemaScout.Domain.Model;
using SchemaScout.Domain.Orchestration;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>Límites de proceso del motor (ADR-014 §F). Tamaño de lote y paralelismo son los únicos knobs; el resto del pipeline es fijo por diseño.</summary>
public sealed record MaskingRunEngineOptions
{
    /// <summary>Filas por lote: equilibrio entre round-trips a la fuente, frecuencia de commit, tamaño del re-trabajo y latencia del primer checkpoint (ADR-014 §F).</summary>
    public int BatchSize { get; init; } = 5_000;

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    /// <summary>Filas de muestra para la fase 0 (dry-run, §9 arquitectura).</summary>
    public int DryRunSampleSize { get; init; } = 200;

    public RetryPolicy Retry { get; init; } = RetryPolicy.Default;

    public static MaskingRunEngineOptions Default { get; } = new();
}

/// <summary>Puerto driving: ejecuta el trabajo de un <see cref="MaskingRun"/> ya en cola (ADR-014).</summary>
public interface IMaskingRunRunner
{
    Task RunAsync(Guid runId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Motor de ejecución de enmascaramiento (ADR-014): por tabla, 1 lector → enmascarado paralelo por
/// núcleos → 1 escritor, con checkpoint DESPUÉS de cada commit de lote (§E) y reanudación desde
/// <c>last_key</c>. A diferencia de <c>FullAnalysisOrchestrator</c> (ADR-013), los reintentos ocurren
/// POR LOTE (lectura y escritura), no a nivel de todo el run: un run entero solo se reintenta vía el
/// comando explícito <see cref="MaskingRun.Resume"/>. El reporte de progreso aquí es secuencial (un
/// solo hilo procesa un lote a la vez) — no necesita el <c>LatestValueProgressPump</c> de ADR-013,
/// pensado para absorber reportes concurrentes desde pools paralelos de introspección/inferencia.
/// </summary>
public sealed class MaskingRunEngine(
    IMaskingRunStore store,
    IPolicyRepository policies,
    ISnapshotRepository snapshots,
    IDataSourceRepository dataSources,
    IMaskedTargetRepository targets,
    ITableDataReaderFactory readerFactory,
    IMaskedDataSinkFactory sinkFactory,
    IKeyVaultFactory keyVaultFactory,
    MaskingProviderCatalog providers,
    CanonicalValueEncoder encoder,
    IMaskingRunProgressPublisher publisher,
    IFailureClassifier classifier,
    TimeProvider clock,
    MaskingRunEngineOptions? options = null,
    Action<Guid, Exception>? onProgressReportingError = null) : IMaskingRunRunner
{
    private static readonly TimeSpan ProgressPersistInterval = TimeSpan.FromSeconds(3);
    private static readonly ValueDomainDescriptor FallbackTokenDomain = new() { Kind = ValueDomainKind.FreeText };

    private readonly MaskingRunEngineOptions _options = options ?? MaskingRunEngineOptions.Default;
    private readonly RetryExecutor _retry = new(classifier);

    public async Task RunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        var run = await store.GetAsync(runId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"El run {runId} no existe.");

        if (run.Status is MaskingRunStatus.Completed or MaskingRunStatus.Failed or MaskingRunStatus.Cancelled)
        {
            // Entrega duplicada de la cola (carrera con recuperación tras un reinicio) o el run ya
            // se resolvió por otra vía: no hay nada seguro que hacer salvo no tocarlo de nuevo.
            return;
        }

        if (run.CancellationRequested)
        {
            run.Cancel(clock.GetUtcNow());
            await store.SaveAsync(run, CancellationToken.None).ConfigureAwait(false);
            await PublishAsync(run, null, 0, 0, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        MaskingRunTableState? currentTableState = null;

        try
        {
            var policy = await policies.GetAsync(run.PolicyId, cancellationToken).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"La política {run.PolicyId} no existe.");
            var snapshot = await snapshots.GetAsync(run.SnapshotId, cancellationToken).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"El snapshot {run.SnapshotId} no existe.");
            var dataSource = await dataSources.GetAsync(policy.DataSourceId, cancellationToken).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"La fuente {policy.DataSourceId} no existe.");
            var target = await targets.GetAsync(run.TargetId, cancellationToken).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"El destino {run.TargetId} no existe.");

            if (run.Status == MaskingRunStatus.Queued)
            {
                run.Start(clock.GetUtcNow());
                await store.SaveAsync(run, cancellationToken).ConfigureAwait(false);
                await PublishAsync(run, null, 0, 0, cancellationToken).ConfigureAwait(false);
            }

            var plan = MaskingRunPlanner.Plan(snapshot, policy);
            var rules = BuildResolvedRules(policy);

            using var keyVault = keyVaultFactory.Create();
            var reader = await readerFactory.CreateAsync(new DataSourceRef(dataSource.Id, dataSource.Engine), cancellationToken)
                .ConfigureAwait(false);
            var sink = await sinkFactory
                .CreateAsync(run.SinkKind, new MaskedTargetRef(target.Id, target.Engine), run.SinkOptions, cancellationToken)
                .ConfigureAwait(false);

            var sinkContext = new SinkRunContext(
                run.Id,
                new DataSourceRef(dataSource.Id, dataSource.Engine),
                new MaskedTargetRef(target.Id, target.Engine),
                run.KeyVersionsByDomain,
                run.SinkOptions,
                plan.Tables.Select(t => t.WritePlan).ToList(),
                snapshot.ForeignKeys);

            var sinkPreflight = await sink.PreflightAsync(sinkContext, cancellationToken).ConfigureAwait(false);
            var blockingSinkIssues = sinkPreflight.Issues.Where(i => i.Severity == PreflightSeverity.Blocking).ToList();
            if (!sinkPreflight.IsViable || blockingSinkIssues.Count > 0)
            {
                throw new InvalidOperationException(
                    "El preflight del destino encontró issues bloqueantes: " + string.Join(" | ", blockingSinkIssues.Select(i => i.Detail)));
            }

            await RunDryRunAsync(plan, rules, reader, run.Id, cancellationToken).ConfigureAwait(false);

            var rowsTotal = run.RowsProcessed;
            var tablesTotal = plan.Tables.Count;
            var tablesDone = 0;
            var tableResults = new List<TableWriteResult>();
            var lastPersisted = DateTimeOffset.MinValue;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            foreach (var tablePlan in plan.Tables)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var tableState = await store.GetTableStateAsync(run.Id, tablePlan.Table, cancellationToken).ConfigureAwait(false)
                    ?? MaskingRunTableState.CreatePending(
                        run.Id, tablePlan.Table, tablePlan.ReadPlan.OrderingKeyColumns.Count > 0 ? tablePlan.ReadPlan.OrderingKeyColumns : null);

                if (tableState.Status == MaskingRunTableStatus.Done)
                {
                    tablesDone++;
                    continue;
                }

                currentTableState = tableState;
                tableState.Start(clock.GetUtcNow());
                await store.SaveTableStateAsync(tableState, cancellationToken).ConfigureAwait(false);

                await sink.OpenTableAsync(tablePlan.WritePlan, cancellationToken).ConfigureAwait(false);

                var columnIndex = BuildColumnIndex(tablePlan.ReadPlan);
                var after = tableState.LastKey;

                while (true)
                {
                    var batch = await _retry.ExecuteAsync(
                        (_, ct) => reader.ReadBatchAsync(tablePlan.ReadPlan, after, _options.BatchSize, ct),
                        _options.Retry, onRetry: null, cancellationToken).ConfigureAwait(false);

                    if (batch.Rows.Count > 0)
                    {
                        var (maskedRows, invalidCount) = await MaskBatchAsync(
                            batch, tablePlan, columnIndex, rules, keyVault, cancellationToken).ConfigureAwait(false);

                        await _retry.ExecuteAsync(
                            async (_, ct) =>
                            {
                                await sink.WriteBatchAsync(tablePlan.WritePlan, maskedRows, ct).ConfigureAwait(false);
                                return true;
                            },
                            _options.Retry, onRetry: null, cancellationToken).ConfigureAwait(false);

                        // Regla de oro (ADR-014 §E): el checkpoint se escribe DESPUÉS del commit del
                        // lote. CancellationToken.None a propósito: si la cancelación llega justo
                        // aquí, el trabajo YA comprometido en destino no debe perderse.
                        tableState.Checkpoint(batch.LastKey, batch.Rows.Count, invalidCount);
                        await store.SaveTableStateAsync(tableState, CancellationToken.None).ConfigureAwait(false);

                        rowsTotal += batch.Rows.Count;
                        run.SetRowsProcessed(rowsTotal);

                        var now = clock.GetUtcNow();
                        if (now - lastPersisted >= ProgressPersistInterval)
                        {
                            lastPersisted = now;
                            await TrySideEffectAsync(() => store.SaveAsync(run, CancellationToken.None), run.Id).ConfigureAwait(false);
                        }

                        var rowsPerSecond = stopwatch.Elapsed.TotalSeconds > 0 ? rowsTotal / stopwatch.Elapsed.TotalSeconds : 0;
                        await TrySideEffectAsync(
                            () => PublishAsync(run, tablePlan.Table, tablesDone, tablesTotal, CancellationToken.None, rowsTotal, rowsPerSecond, tableState.InvalidValues),
                            run.Id).ConfigureAwait(false);
                    }

                    after = batch.LastKey;
                    if (batch.EndOfTable)
                    {
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                }

                var tableResult = await sink.CloseTableAsync(tablePlan.WritePlan, cancellationToken).ConfigureAwait(false);
                tableResults.Add(tableResult);
                tableState.Complete(clock.GetUtcNow());
                await store.SaveTableStateAsync(tableState, cancellationToken).ConfigureAwait(false);
                currentTableState = null;
                tablesDone++;
            }

            await sink.CompleteAsync(new SinkCompletion(run.Id, tableResults, clock.GetUtcNow()), cancellationToken).ConfigureAwait(false);

            run.Complete(clock.GetUtcNow());
            await store.SaveAsync(run, CancellationToken.None).ConfigureAwait(false);
            await PublishAsync(run, null, tablesDone, tablesTotal, CancellationToken.None, rowsTotal).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            run.Cancel(clock.GetUtcNow());
            await store.SaveAsync(run, CancellationToken.None).ConfigureAwait(false);
            await PublishAsync(run, currentTableState?.Table, 0, 0, CancellationToken.None, run.RowsProcessed, invalidValues: currentTableState?.InvalidValues ?? 0)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (currentTableState is not null)
            {
                currentTableState.Fail(ex.Message, clock.GetUtcNow());
                await TrySideEffectAsync(() => store.SaveTableStateAsync(currentTableState, CancellationToken.None), runId).ConfigureAwait(false);
            }

            run.Fail(ex.Message, clock.GetUtcNow());
            await store.SaveAsync(run, CancellationToken.None).ConfigureAwait(false);
            await PublishAsync(run, currentTableState?.Table, 0, 0, CancellationToken.None, run.RowsProcessed, invalidValues: currentTableState?.InvalidValues ?? 0)
                .ConfigureAwait(false);
        }
    }

    private Task PublishAsync(
        MaskingRun run, QualifiedTableName? currentTable, int tablesDone, int tablesTotal, CancellationToken cancellationToken,
        long? rowsProcessed = null, double rowsPerSecond = 0, long invalidValues = 0) =>
        publisher.PublishAsync(new MaskingRunStatusUpdate(
            run.Id, run.Status, currentTable, tablesDone, tablesTotal, rowsProcessed ?? run.RowsProcessed, null,
            rowsPerSecond, invalidValues, run.ErrorDetail),
            cancellationToken);

    private async Task TrySideEffectAsync(Func<Task> action, Guid runId)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            onProgressReportingError?.Invoke(runId, ex);
        }
    }

    private static Dictionary<ColumnRef, ResolvedMaskingRule> BuildResolvedRules(MaskingPolicy policy)
    {
        var result = new Dictionary<ColumnRef, ResolvedMaskingRule>();

        foreach (var rule in policy.Rules)
        {
            var resolved = MaskingRuleResolver.Resolve(rule, policy);
            if (resolved.RequiresUnprovisionedKey)
            {
                // ReferentialIntegrityPreflight (corrido en MaskingRunSubmissionService.SubmitAsync)
                // ya debería haber bloqueado esto; si llega aquí de todas formas es más seguro fallar
                // alto y claro que enmascarar a medias.
                throw new InvalidOperationException(
                    $"La regla {rule.SchemaName}.{rule.TableName}.{rule.ColumnName} usa '{resolved.Method}' standalone sin clave " +
                    "provisionada; el preflight debió bloquear este run.");
            }

            result[new ColumnRef(rule.SchemaName, rule.TableName, rule.ColumnName)] = resolved;
        }

        return result;
    }

    private static Dictionary<string, int> BuildColumnIndex(TableReadPlan readPlan)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < readPlan.SelectedColumns.Count; i++)
        {
            index[readPlan.SelectedColumns[i].Name] = i;
        }

        return index;
    }

    private async Task<(IReadOnlyList<MaskedRow> Rows, long Invalid)> MaskBatchAsync(
        TableBatch batch, TableExecutionPlan tablePlan, IReadOnlyDictionary<string, int> columnIndex,
        IReadOnlyDictionary<ColumnRef, ResolvedMaskingRule> rules, IKeyVault keyVault, CancellationToken cancellationToken)
    {
        var results = new MaskedRow[batch.Rows.Count];
        long invalidTotal = 0;
        var keyColumnCount = tablePlan.WritePlan.KeyColumns.Count;
        var maskedColumns = tablePlan.WritePlan.MaskedColumns;
        var schema = tablePlan.Table.Schema;
        var tableName = tablePlan.Table.Name;

        await Parallel.ForEachAsync(
            Enumerable.Range(0, batch.Rows.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _options.MaxDegreeOfParallelism), CancellationToken = cancellationToken },
            (i, _) =>
            {
                var row = batch.Rows[i];
                var keyValues = new object?[keyColumnCount];
                for (var k = 0; k < keyColumnCount; k++)
                {
                    keyValues[k] = row[k];
                }

                var maskedValues = new object?[maskedColumns.Count];
                for (var m = 0; m < maskedColumns.Count; m++)
                {
                    var columnPlan = maskedColumns[m];
                    var rawValue = row[columnIndex[columnPlan.ColumnName]];
                    var columnRef = new ColumnRef(schema, tableName, columnPlan.ColumnName);
                    var resolved = rules[columnRef];

                    var (value, invalid) = MaskColumnValue(rawValue, columnPlan, resolved, keyVault);
                    maskedValues[m] = value;
                    if (invalid)
                    {
                        Interlocked.Increment(ref invalidTotal);
                    }
                }

                results[i] = new MaskedRow(new RowKey(keyValues), maskedValues);
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);

        return (results, invalidTotal);
    }

    /// <summary>NULL se preserva sin pasar por el proveedor (§9 arquitectura). Fallo de canonicalización → desvío a <c>DeterministicToken</c> contado (ADR-014 §D, masking-engine.md §4).</summary>
    private (object? Value, bool Invalid) MaskColumnValue(
        object? rawValue, MaskedColumnPlan columnPlan, ResolvedMaskingRule resolved, IKeyVault keyVault)
    {
        if (rawValue is null)
        {
            return (null, false);
        }

        var canon = encoder.ToCanonical(rawValue, columnPlan.ColumnType, resolved.Canonicalization);
        string maskedCanonical;
        var invalid = false;

        if (canon.Success)
        {
            var provider = providers.Resolve(resolved.Method, resolved.OutputDomain);
            maskedCanonical = provider.Mask(canon.Canonical!, BuildContext(resolved.KeyReference, resolved.OutputDomain, keyVault));
        }
        else
        {
            invalid = true;
            var rawText = Convert.ToString(rawValue, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;

            if (resolved.KeyReference is { } keyRef)
            {
                var tokenProvider = providers.Resolve(MaskingMethod.DeterministicToken, FallbackTokenDomain);
                maskedCanonical = tokenProvider.Mask(rawText, BuildContext(keyRef, FallbackTokenDomain, keyVault));
            }
            else
            {
                // Redact/Passthrough: ninguno de los dos necesita un canónico válido.
                var provider = providers.Resolve(resolved.Method, resolved.OutputDomain);
                maskedCanonical = provider.Mask(rawText, BuildContext(null, resolved.OutputDomain, keyVault));
            }
        }

        var value = columnPlan.ColumnType.CanonicalType == CanonicalDataType.Unsupported
            ? maskedCanonical
            : encoder.FromCanonical(maskedCanonical, columnPlan.ColumnType);

        return (value, invalid);
    }

    private static MaskingContext BuildContext(KeyReference? keyReference, ValueDomainDescriptor outputDomain, IKeyVault keyVault) =>
        MaskingContextFactory.Build(keyReference, outputDomain, keyVault);

    /// <summary>Fase 0 (§9 arquitectura, R3): muestra por columna enmascarada antes de procesar volumen. Informativo — un fallo de muestreo no aborta el run.</summary>
    private async Task RunDryRunAsync(
        MaskingRunPlan plan, IReadOnlyDictionary<ColumnRef, ResolvedMaskingRule> rules, ITableDataReader reader,
        Guid runId, CancellationToken cancellationToken)
    {
        foreach (var tablePlan in plan.Tables)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var columnIndex = BuildColumnIndex(tablePlan.ReadPlan);

            TableBatch sample;
            try
            {
                sample = await reader.ReadBatchAsync(tablePlan.ReadPlan, null, _options.DryRunSampleSize, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                continue;
            }

            long invalid = 0;
            foreach (var row in sample.Rows)
            {
                foreach (var columnPlan in tablePlan.WritePlan.MaskedColumns)
                {
                    var raw = row[columnIndex[columnPlan.ColumnName]];
                    if (raw is null)
                    {
                        continue;
                    }

                    var columnRef = new ColumnRef(tablePlan.Table.Schema, tablePlan.Table.Name, columnPlan.ColumnName);
                    if (!rules.TryGetValue(columnRef, out var resolved))
                    {
                        continue;
                    }

                    if (!encoder.ToCanonical(raw, columnPlan.ColumnType, resolved.Canonicalization).Success)
                    {
                        invalid++;
                    }
                }
            }

            await TrySideEffectAsync(() => publisher.PublishAsync(new MaskingRunStatusUpdate(
                runId, MaskingRunStatus.Running, tablePlan.Table, 0, plan.Tables.Count, 0, null, 0, invalid, "dry-run"),
                CancellationToken.None), runId).ConfigureAwait(false);
        }
    }
}
