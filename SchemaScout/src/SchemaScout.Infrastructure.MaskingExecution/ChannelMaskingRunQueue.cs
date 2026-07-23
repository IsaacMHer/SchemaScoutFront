using System.Threading.Channels;
using SchemaScout.Domain.Masking.Execution;

namespace SchemaScout.Infrastructure.MaskingExecution;

/// <summary>Cola en proceso sobre <see cref="Channel{T}"/> (ADR-014 §F, mismo patrón de ADR-013): sin broker externo, cero infraestructura extra.</summary>
public sealed class ChannelMaskingRunQueue : IMaskingRunQueue
{
    private readonly Channel<MaskingRunRequest> _channel = Channel.CreateBounded<MaskingRunRequest>(
        new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });

    public ValueTask EnqueueAsync(MaskingRunRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _channel.Writer.WriteAsync(request, cancellationToken);
    }

    public IAsyncEnumerable<MaskingRunRequest> ReadAllAsync(CancellationToken cancellationToken = default) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}
