using System.Collections.Concurrent;
using SchemaScout.Domain.Masking.Execution;

namespace SchemaScout.Infrastructure.MaskingExecution;

/// <summary>Registro en proceso de <see cref="CancellationTokenSource"/> por run (ADR-014 §F, mismo patrón de ADR-013).</summary>
public sealed class InProcessMaskingRunCancellationRegistry : IMaskingRunCancellationSignal
{
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _tokens = new();

    public CancellationTokenSource Register(Guid runId, CancellationToken linkedTo)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(linkedTo);
        _tokens[runId] = cts;
        return cts;
    }

    public void Unregister(Guid runId)
    {
        if (_tokens.TryRemove(runId, out var cts))
        {
            cts.Dispose();
        }
    }

    public bool RequestCancellation(Guid runId)
    {
        if (!_tokens.TryGetValue(runId, out var cts))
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
            return false;
        }
    }
}
