using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>Estado de una tabla dentro de un run (mirror de <c>masking_run_table.status</c>, ADR-014 §E).</summary>
public enum MaskingRunTableStatus
{
    Pending,
    Running,
    Done,
    Failed,
    Skipped
}

/// <summary>
/// Checkpoint de una tabla dentro de un <see cref="MaskingRun"/> (ADR-014 §E). Es la unidad de
/// reanudación: el motor lista las tablas del plan en orden, salta las <see cref="MaskingRunTableStatus.Done"/>
/// y retoma la que estaba <see cref="MaskingRunTableStatus.Running"/> desde <see cref="LastKey"/>.
/// REGLA DE ORO: <see cref="Checkpoint"/> se llama DESPUÉS de que el lote ya se comprometió en el
/// destino (<c>IMaskedDataSink.WriteBatchAsync</c> retornó) — jamás antes, o se perdería trabajo
/// comprometido si el proceso muere entre el commit y el checkpoint.
/// </summary>
public sealed class MaskingRunTableState
{
    private MaskingRunTableState(
        Guid runId,
        QualifiedTableName table,
        MaskingRunTableStatus status,
        IReadOnlyList<string>? orderingKeyColumns,
        RowKey? lastKey,
        long rowsProcessed,
        long invalidValues,
        DateTimeOffset? startedAt,
        DateTimeOffset? finishedAt,
        string? errorDetail)
    {
        RunId = runId;
        Table = table;
        Status = status;
        OrderingKeyColumns = orderingKeyColumns;
        LastKey = lastKey;
        RowsProcessed = rowsProcessed;
        InvalidValues = invalidValues;
        StartedAt = startedAt;
        FinishedAt = finishedAt;
        ErrorDetail = errorDetail;
    }

    public Guid RunId { get; }
    public QualifiedTableName Table { get; }
    public MaskingRunTableStatus Status { get; private set; }

    /// <summary>Columnas de la clave de paginación elegida; <c>null</c> = pasada única (sin clave elegible, §B).</summary>
    public IReadOnlyList<string>? OrderingKeyColumns { get; }

    /// <summary>Última clave COMPROMETIDA en destino; <c>null</c> antes del primer lote o en pasada única.</summary>
    public RowKey? LastKey { get; private set; }

    public long RowsProcessed { get; private set; }

    /// <summary>Desvíos a token por invalidez de canonicalización (§4 masking-engine), contados por columna a nivel agregado de la tabla.</summary>
    public long InvalidValues { get; private set; }

    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string? ErrorDetail { get; private set; }

    public static MaskingRunTableState CreatePending(Guid runId, QualifiedTableName table, IReadOnlyList<string>? orderingKeyColumns) =>
        new(runId, table, MaskingRunTableStatus.Pending, orderingKeyColumns, lastKey: null, rowsProcessed: 0, invalidValues: 0,
            startedAt: null, finishedAt: null, errorDetail: null);

    public static MaskingRunTableState Rehydrate(
        Guid runId, QualifiedTableName table, MaskingRunTableStatus status, IReadOnlyList<string>? orderingKeyColumns,
        RowKey? lastKey, long rowsProcessed, long invalidValues, DateTimeOffset? startedAt, DateTimeOffset? finishedAt,
        string? errorDetail) =>
        new(runId, table, status, orderingKeyColumns, lastKey, rowsProcessed, invalidValues, startedAt, finishedAt, errorDetail);

    public void Start(DateTimeOffset now)
    {
        if (Status is MaskingRunTableStatus.Done)
        {
            throw new DomainConflictException($"La tabla {Table} del run {RunId} ya está Done.");
        }

        Status = MaskingRunTableStatus.Running;
        StartedAt ??= now;
        ErrorDetail = null;
    }

    /// <summary>Checkpoint tras un commit de lote exitoso (regla de oro, ver comentario de tipo). Absorbe filas/inválidos como delta del lote.</summary>
    public void Checkpoint(RowKey? lastKey, long rowsInBatch, long invalidInBatch)
    {
        if (Status != MaskingRunTableStatus.Running)
        {
            throw new DomainConflictException($"La tabla {Table} del run {RunId} no está Running (está {Status}).");
        }

        LastKey = lastKey;
        RowsProcessed += rowsInBatch;
        InvalidValues += invalidInBatch;
    }

    public void Complete(DateTimeOffset now)
    {
        Status = MaskingRunTableStatus.Done;
        FinishedAt = now;
    }

    public void Fail(string error, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        Status = MaskingRunTableStatus.Failed;
        ErrorDetail = error;
        FinishedAt = now;
    }
}
