namespace SchemaScout.Domain.Masking.Execution;

/// <summary>
/// Registro en proceso de los <see cref="CancellationTokenSource"/> de los runs en ejecución
/// (ADR-014 §F, mismo patrón de <c>IAnalysisJobCancellationSignal</c> en ADR-013): lo que hace que
/// cancelar desde la UI aborte de verdad el lote en curso, no solo marque una bandera que alguien
/// revisa después.
/// </summary>
public interface IMaskingRunCancellationSignal
{
    CancellationTokenSource Register(Guid runId, CancellationToken linkedTo);

    void Unregister(Guid runId);

    /// <summary>Devuelve <c>false</c> si el run no se está ejecutando en este proceso.</summary>
    bool RequestCancellation(Guid runId);
}
