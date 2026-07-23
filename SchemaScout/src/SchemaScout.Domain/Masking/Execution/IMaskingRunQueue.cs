namespace SchemaScout.Domain.Masking.Execution;

/// <summary>Ítem mínimo de la cola: el worker relee el estado completo del run desde <see cref="IMaskingRunStore"/> (mismo patrón que ADR-013).</summary>
public sealed record MaskingRunRequest(Guid RunId);

/// <summary>Cola en proceso de runs de enmascaramiento pendientes (ADR-014 §F, mismo patrón de ADR-013: <c>System.Threading.Channels</c>, sin broker externo).</summary>
public interface IMaskingRunQueue
{
    ValueTask EnqueueAsync(MaskingRunRequest request, CancellationToken cancellationToken = default);

    IAsyncEnumerable<MaskingRunRequest> ReadAllAsync(CancellationToken cancellationToken = default);
}
