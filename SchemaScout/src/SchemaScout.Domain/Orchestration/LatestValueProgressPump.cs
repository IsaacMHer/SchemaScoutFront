using System.Threading.Channels;

namespace SchemaScout.Domain.Orchestration;

/// <summary>
/// Adapta una fuente síncrona y potencialmente concurrente de <see cref="IProgress{T}.Report"/>
/// (los pipelines de introspección e inferencia reportan desde pools paralelos) a un consumidor
/// asíncrono secuencial, sin bloquear jamás al hilo que reporta. El canal tiene capacidad 1 con
/// <see cref="BoundedChannelFullMode.DropOldest"/>: ráfagas de progreso colapsan al último valor,
/// que es justo lo que quiere una barra de progreso — nunca hace falta que el consumidor vea todos
/// los ticks, solo el más reciente.
/// </summary>
public sealed class LatestValueProgressPump<T> : IProgress<T>, IAsyncDisposable
{
    private readonly Channel<T> _channel = Channel.CreateBounded<T>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false
    });

    private readonly Task _pump;

    /// <param name="onNext">Consumidor secuencial del último valor reportado.</param>
    /// <param name="onError">Recibe errores de <paramref name="onNext"/> sin interrumpir el bombeo: un fallo al publicar progreso nunca debe abortar el job.</param>
    /// <param name="cancellationToken">Detiene el bombeo cuando se cancela; no afecta el drenado final en <see cref="DisposeAsync"/>.</param>
    public LatestValueProgressPump(Func<T, CancellationToken, Task> onNext, Action<Exception> onError, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onNext);
        ArgumentNullException.ThrowIfNull(onError);

        _pump = Task.Run(async () =>
        {
            try
            {
                await foreach (var value in _channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    try
                    {
                        await onNext(value, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        onError(ex);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // El job se canceló o el host se está deteniendo: no queda a quién reportarle progreso.
            }
        }, CancellationToken.None);
    }

    public void Report(T value) => _channel.Writer.TryWrite(value);

    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        await _pump.ConfigureAwait(false);
    }
}
