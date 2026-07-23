namespace SchemaScout.Domain.Orchestration;

/// <summary>
/// Ítem mínimo de la cola: el worker relee el estado completo del job desde
/// <see cref="IAnalysisJobRepository"/>, la cola solo transporta el id (ADR-013).
/// </summary>
public sealed record AnalysisJobRequest(Guid JobId);

/// <summary>
/// Cola en proceso de jobs de análisis pendientes. La implementación de infraestructura la resuelve
/// con <c>System.Threading.Channels</c> (ADR-013): sin broker externo, cero infraestructura extra.
/// El precio es que la cola no sobrevive un reinicio — por eso existe
/// <see cref="IAnalysisJobRepository.ListInterruptedAsync"/>, para reconstruirla desde PostgreSQL
/// al arrancar.
/// </summary>
public interface IAnalysisJobQueue
{
    ValueTask EnqueueAsync(AnalysisJobRequest request, CancellationToken cancellationToken = default);

    IAsyncEnumerable<AnalysisJobRequest> ReadAllAsync(CancellationToken cancellationToken = default);
}
