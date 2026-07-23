using System.Threading.Channels;
using SchemaScout.Domain.Orchestration;

namespace SchemaScout.Infrastructure.Orchestration;

/// <summary>
/// Cola en proceso sobre <see cref="Channel{T}"/> (ADR-013): sin broker externo, cero
/// infraestructura extra. Capacidad acotada con <see cref="BoundedChannelFullMode.Wait"/> — un
/// backlog de cientos de análisis de ~20 min cada uno sería, de por sí, una señal de que hace falta
/// más capacidad de cómputo, no una cola más grande, así que someter un job nuevo simplemente espera
/// en vez de crecer sin límite.
/// </summary>
public sealed class ChannelAnalysisJobQueue : IAnalysisJobQueue
{
    private readonly Channel<AnalysisJobRequest> _channel = Channel.CreateBounded<AnalysisJobRequest>(
        new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });

    public ValueTask EnqueueAsync(AnalysisJobRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _channel.Writer.WriteAsync(request, cancellationToken);
    }

    public IAsyncEnumerable<AnalysisJobRequest> ReadAllAsync(CancellationToken cancellationToken = default) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}
