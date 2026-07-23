using SchemaScout.Domain.Model;

namespace SchemaScout.Domain.Ports;

/// <summary>Progreso de un run de enmascaramiento (ADR-014 §F), reportado vía <see cref="IProgress{T}"/> desde el motor.</summary>
public sealed record MaskingRunProgress(
    Guid RunId,
    QualifiedTableName? CurrentTable,
    int TablesDone,
    int TablesTotal,
    long RowsProcessed,
    long? RowsEstimatedTotal,
    double RowsPerSecond,
    long InvalidValues);
