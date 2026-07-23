using SchemaScout.Domain.Model;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Ports;

/// <summary>Tecnología de destino de un run de enmascaramiento (ADR-014 §A).</summary>
public enum MaskedSinkKind
{
    /// <summary>UPDATE por clave sobre una copia restaurada por el cliente (modo primario del MVP).</summary>
    DirectUpdate,

    /// <summary>Scripts SQL de UPDATE que el cliente aplica (cero escritura del producto).</summary>
    SqlScript,

    /// <summary>Volcado completo a base nueva / archivos (post-MVP; el contrato ya lo admite).</summary>
    Export
}

/// <summary>
/// Referencia al destino de escritura de un run. Tipo DISTINTO de <see cref="DataSourceRef"/> a
/// propósito: cruzar la conexión de la fuente con la del destino es un error de compilación (misma
/// defensa que ADR-006 entre fuente y metadata store). El adaptador resuelve credenciales vía
/// <see cref="IMaskedTargetSecretStore"/>; ninguna cadena de conexión cruza este contrato.
/// </summary>
public sealed record MaskedTargetRef(Guid Id, DatabaseEngine Engine);

/// <summary>Clave posicional de una fila, en el orden de las columnas de localización. Serializable: ES el checkpoint.</summary>
public sealed record RowKey(IReadOnlyList<object?> Values);

/// <summary>Columna con regla dentro del plan de escritura, con el tipo que gobierna la vuelta del encoder.</summary>
public sealed record MaskedColumnPlan(string ColumnName, TypeDescriptor ColumnType);

/// <summary>
/// Plan de escritura de una tabla: cómo localizar filas y qué columnas se sobrescriben.
/// <c>KeyColumns</c>: columnas de localización (PK o clave única elegida, ADR-014 §B), en orden.
/// <c>MaskedColumns</c>: columnas enmascaradas; el orden alinea <see cref="MaskedRow.Values"/>.
/// </summary>
public sealed record TableWritePlan(
    QualifiedTableName Table,
    IReadOnlyList<string> KeyColumns,
    IReadOnlyList<MaskedColumnPlan> MaskedColumns,
    long? EstimatedRows);

/// <summary>
/// Una fila ya enmascarada. <see cref="Key"/> lleva los valores ORIGINALES de las columnas de
/// localización (el destino todavía tiene los valores sin enmascarar: son el WHERE del UPDATE); si
/// la propia clave se enmascara, su valor enmascarado viaja en <see cref="Values"/>. <see cref="Values"/>
/// son los valores tipados para la columna destino (salida de <c>CanonicalValueEncoder.FromCanonical</c>),
/// alineados con <see cref="TableWritePlan.MaskedColumns"/>. NULL se preserva como NULL.
/// </summary>
public sealed record MaskedRow(RowKey Key, IReadOnlyList<object?> Values);

public enum PreflightSeverity { Blocking, Warning }

public sealed record PreflightIssue(
    PreflightSeverity Severity,
    string Code,
    string Detail,
    QualifiedTableName? Table);

/// <summary>Verificaciones previas del destino. <see cref="IsViable"/> = ningún issue Blocking.</summary>
public sealed record SinkPreflightReport(bool IsViable, IReadOnlyList<PreflightIssue> Issues)
{
    public static SinkPreflightReport Viable(IReadOnlyList<PreflightIssue>? warnings = null) =>
        new(true, warnings ?? Array.Empty<PreflightIssue>());
}

/// <summary>
/// Contexto de apertura del sink: identidades fijadas al arrancar el run (pinning, ADR-014 §E).
/// <c>KeyVersionsByDomain</c>: mapa dominio → key_version fijado al arrancar el run (masking-engine.md §5.3/§8.4).
/// <c>Tables</c>/<c>ForeignKeys</c>: alcance completo del run (todas las tablas del plan y las FKs
/// declaradas del snapshot) — EXTENSIÓN sobre el contrato original de ADR-014 descubierta al
/// implementar: la neutralización de FKs/triggers (mitigación #4 de §A) necesita visibilidad de
/// TODO el run antes de escribir la primera tabla (ninguna orden de <c>OpenTableAsync</c> por tabla
/// alcanza para eso — es justamente lo que dice §A sobre que ningún orden topológico funciona), así
/// que <see cref="IMaskedDataSink.PreflightAsync"/> es quien debe tener este alcance completo para
/// poder neutralizar de una vez por todas antes de la primera escritura.
/// </summary>
public sealed record SinkRunContext(
    Guid RunId,
    DataSourceRef Source,
    MaskedTargetRef Target,
    IReadOnlyDictionary<Guid, int> KeyVersionsByDomain,
    IReadOnlyDictionary<string, string> Options,
    IReadOnlyList<TableWritePlan> Tables,
    IReadOnlyList<DeclaredForeignKey> ForeignKeys);

public sealed record TableWriteResult(long RowsWritten, string? Checksum);

public sealed record SinkCompletion(
    Guid RunId,
    IReadOnlyList<TableWriteResult> Tables,
    DateTimeOffset FinishedAt);

/// <summary>
/// Puerto de destino de datos enmascarados (ADR-014 §A, §9 architecture.md). Una implementación por
/// <see cref="MaskedSinkKind"/>; el motor es agnóstico al modo. CONTRATO DE IDEMPOTENCIA (§E):
/// <see cref="WriteBatchAsync"/> puede invocarse dos veces con el mismo lote (caída entre commit y
/// checkpoint) y el destino converge — toda escritura es asignación absoluta derivada de la fuente,
/// jamás función del estado previo del destino. Ninguna implementación lee del destino para
/// enmascarar.
/// </summary>
public interface IMaskedDataSink
{
    MaskedSinkKind Kind { get; }

    /// <summary>
    /// Verifica ANTES de procesar filas: destino ≠ fuente (fingerprint de instancia), permisos,
    /// marker de runs previos (un destino nunca mezcla key_versions de un dominio), espacio. Con el
    /// alcance completo de <see cref="SinkRunContext.Tables"/>/<see cref="SinkRunContext.ForeignKeys"/>
    /// también NEUTRALIZA FKs/triggers para TODO el run de una sola vez (ningún orden de
    /// <see cref="OpenTableAsync"/> por tabla alcanza — §A: ningún orden topológico funciona con
    /// constraints inmediatas). No escribe filas enmascaradas.
    /// </summary>
    Task<SinkPreflightReport> PreflightAsync(SinkRunContext context, CancellationToken cancellationToken = default);

    /// <summary>Prepara una tabla (sección de script, statement preparado). No escribe datos.</summary>
    Task OpenTableAsync(TableWritePlan plan, CancellationToken cancellationToken = default);

    /// <summary>
    /// Escribe un lote completo. UNIDAD DE COMMIT del destino: el lote entero queda o ninguna fila.
    /// El motor solo hace checkpoint DESPUÉS de que este método retorna (ADR-014 §E).
    /// </summary>
    Task WriteBatchAsync(TableWritePlan plan, IReadOnlyList<MaskedRow> rows, CancellationToken cancellationToken = default);

    /// <summary>Cierra la tabla y devuelve conteos efectivos. La rehabilitación de FKs/triggers es global, en <see cref="CompleteAsync"/>.</summary>
    Task<TableWriteResult> CloseTableAsync(TableWritePlan plan, CancellationToken cancellationToken = default);

    /// <summary>Sello final del run: rehabilita FKs/triggers (con validación cuando el motor la ofrece; conteo de huérfanos si no, ADR-014 §C), marker en destino, trailer de script, resumen.</summary>
    Task CompleteAsync(SinkCompletion completion, CancellationToken cancellationToken = default);
}
