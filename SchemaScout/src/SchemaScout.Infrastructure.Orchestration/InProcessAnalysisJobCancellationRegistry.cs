using System.Collections.Concurrent;
using SchemaScout.Domain.Orchestration;

namespace SchemaScout.Infrastructure.Orchestration;

/// <summary>
/// Registro en proceso de <see cref="CancellationTokenSource"/> por job (ADR-013): lo que hace que
/// cancelar desde la UI aborte de verdad la consulta en curso, no solo marque una bandera que
/// alguien revisa después.
/// </summary>
public sealed class InProcessAnalysisJobCancellationRegistry : IAnalysisJobCancellationSignal
{
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _tokens = new();

    public CancellationTokenSource Register(Guid jobId, CancellationToken linkedTo)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(linkedTo);
        _tokens[jobId] = cts;
        return cts;
    }

    public void Unregister(Guid jobId)
    {
        if (_tokens.TryRemove(jobId, out var cts))
        {
            cts.Dispose();
        }
    }

    public bool RequestCancellation(Guid jobId)
    {
        if (!_tokens.TryGetValue(jobId, out var cts))
        {
            return false;
        }

        try
        {
            cts.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            // Carrera con Unregister: el job terminó justo antes de que llegara la cancelación.
            return false;
        }
    }
}
