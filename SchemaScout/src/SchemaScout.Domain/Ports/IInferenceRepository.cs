using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Model;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Puerto de persistencia del agregado <see cref="InferenceRun"/> (§4.3, §6 arquitectura).
/// <see cref="GetAsync"/> rehidrata el run completo para <c>ReviewHypothesis</c> (confirmar o
/// rechazar una hipótesis es una transición sin retorno protegida por invariante, §5: exactamente
/// el tipo de caso de uso que CQRS-lite reserva para cargar el agregado).
/// </summary>
public interface IInferenceRepository
{
    /// <summary>
    /// Persiste el run. <paramref name="snapshotId"/> es explícito porque <see cref="InferenceRun"/>
    /// solo conoce <see cref="InferenceRun.SnapshotDataSourceId"/> (la fuente, no el snapshot
    /// concreto) — <see cref="SchemaSnapshot"/> no tiene identidad propia hasta que
    /// <c>ISnapshotRepository.SaveAsync</c> la persiste (ADR-010: el agregado vive en memoria sin
    /// id durante captura e inferencia) — así que solo el llamador, que acaba de cargar ese
    /// snapshot por id, sabe cuál es.
    /// </summary>
    Task<Guid> SaveAsync(Guid snapshotId, InferenceRun run, CancellationToken cancellationToken = default);

    Task<InferenceRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Aplica la transición de revisión humana (ADR-007) directamente sobre la fila persistida.
    /// El llamador ya invocó <c>Confirm()</c>/<c>Reject()</c> sobre la hipótesis en memoria; esto
    /// solo refleja el resultado, con la metadata de auditoría que el agregado de dominio no
    /// necesita cargar para operar (<c>reviewed_by</c>, <c>reviewed_at</c>, <c>review_note</c>).
    /// </summary>
    Task UpdateHypothesisStatusAsync(
        Guid hypothesisId,
        HypothesisState newState,
        string reviewedBy,
        string? reviewNote = null,
        CancellationToken cancellationToken = default);
}
