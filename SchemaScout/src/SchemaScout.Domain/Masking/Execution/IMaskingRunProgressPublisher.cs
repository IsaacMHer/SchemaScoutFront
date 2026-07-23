using SchemaScout.Domain.Model;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>Instantánea de progreso publicada para el frontend (ADR-014 §F): estado del run + el último <see cref="Ports.MaskingRunProgress"/> reportado por el motor.</summary>
public sealed record MaskingRunStatusUpdate(
    Guid RunId,
    MaskingRunStatus Status,
    QualifiedTableName? CurrentTable,
    int TablesDone,
    int TablesTotal,
    long RowsProcessed,
    long? RowsEstimatedTotal,
    double RowsPerSecond,
    long InvalidValues,
    string? Message);

/// <summary>Difusión en tiempo real del progreso de un run (ADR-014 §F: SignalR en el adaptador de <c>SchemaScout.WebApi</c>).</summary>
public interface IMaskingRunProgressPublisher
{
    Task PublishAsync(MaskingRunStatusUpdate update, CancellationToken cancellationToken = default);
}
