using SchemaScout.Domain.Model;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Lector streaming de tablas de la fuente (réplica, solo lectura, ADR-006). Paginación keyset:
/// cada lote se busca por índice (<c>WHERE clave &gt; @after</c>), nunca <c>OFFSET</c>. El lote es la
/// unidad de checkpoint, reintento y cancelación del pipeline (ADR-014 §B/§E).
/// </summary>
public interface ITableDataReader
{
    /// <summary>
    /// Lee el siguiente lote. <paramref name="after"/> es la última clave comprometida (null =
    /// principio). Devuelve filas en orden de clave, la última clave leída y si la tabla se agotó.
    /// En tablas sin clave elegible (<see cref="TableReadPlan.OrderingKeyColumns"/> vacío) devuelve
    /// la pasada única completa de la tabla en un solo lote: <see cref="TableBatch.EndOfTable"/> es
    /// siempre <c>true</c> y <see cref="TableBatch.LastKey"/> siempre <c>null</c> — su unidad de
    /// reanudación es la tabla entera (ADR-014 §B).
    /// </summary>
    Task<TableBatch> ReadBatchAsync(
        TableReadPlan plan,
        RowKey? after,
        int maxRows,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// <c>OrderingKeyColumns</c>: clave de ordenación elegida (PK, o mejor índice único no nulo). Vacío
/// = pasada única. <c>SelectedColumns</c>: proyección (clave + columnas con regla); nunca
/// auto-generadas ni computadas (ADR-014 §C).
/// </summary>
public sealed record TableReadPlan(
    QualifiedTableName Table,
    IReadOnlyList<string> OrderingKeyColumns,
    IReadOnlyList<ColumnDef> SelectedColumns);

/// <summary><c>Rows</c>: filas con valores alineados a <see cref="TableReadPlan.SelectedColumns"/>; los NULL llegan como null.</summary>
public sealed record TableBatch(
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    RowKey? LastKey,
    bool EndOfTable);
