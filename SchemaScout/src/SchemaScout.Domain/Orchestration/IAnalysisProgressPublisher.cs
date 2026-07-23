namespace SchemaScout.Domain.Orchestration;

/// <summary>Instantánea de progreso publicada para el frontend.</summary>
public sealed record AnalysisJobProgressUpdate(
    Guid JobId,
    AnalysisJobStatus Status,
    AnalysisJobPhase? Phase,
    double ProgressPercent,
    string? Message,
    int Attempt);

/// <summary>
/// Difusión en tiempo real del progreso de un job hacia el frontend (ADR-013: SignalR en el
/// adaptador de <c>SchemaScout.WebApi</c>). El dominio no conoce SignalR ni ningún transporte
/// concreto — solo publica el hecho de dominio.
/// </summary>
public interface IAnalysisProgressPublisher
{
    Task PublishAsync(AnalysisJobProgressUpdate update, CancellationToken cancellationToken = default);
}
