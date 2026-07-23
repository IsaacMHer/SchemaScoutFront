namespace SchemaScout.Domain.Orchestration;

/// <summary>
/// Ejecuta una operación con reintentos de backoff exponencial, pero SOLO cuando
/// <see cref="IFailureClassifier"/> clasifica el fallo como <see cref="FailureKind.Transient"/>
/// (ADR-013). Un fallo de permisos o cualquier otro error se propaga en el primer intento: no hay
/// forma de que reintentar arregle una credencial sin privilegios, y esperar minutos antes de
/// reportarlo solo empeora la experiencia. La cancelación real del <see cref="CancellationToken"/>
/// tampoco se reintenta nunca.
/// </summary>
public sealed class RetryExecutor(IFailureClassifier classifier)
{
    /// <param name="operation">Recibe el número de intento (1-based) y el token de cancelación.</param>
    /// <param name="policy">Tope de intentos y forma del backoff.</param>
    /// <param name="onRetry">
    /// Notificación awaited antes de esperar el backoff (intento que falló, demora antes del
    /// siguiente, excepción). Es async — no fire-and-forget — para que el llamador pueda dejar el
    /// estado durable al día (job.RecordRetry + persistencia) antes de que el siguiente intento arranque.
    /// </param>
    /// <param name="cancellationToken">Cancela tanto la operación como la espera del backoff.</param>
    public async Task<T> ExecuteAsync<T>(
        Func<int, CancellationToken, Task<T>> operation,
        RetryPolicy policy,
        Func<int, TimeSpan, Exception, Task>? onRetry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(policy);

        var attempt = 1;
        var delay = policy.InitialDelay;

        while (true)
        {
            try
            {
                return await operation(attempt, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < policy.MaxAttempts && classifier.Classify(ex) == FailureKind.Transient)
            {
                if (onRetry is not null)
                {
                    await onRetry(attempt, delay, ex).ConfigureAwait(false);
                }

                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                attempt++;
                delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * policy.BackoffMultiplier, policy.MaxDelay.TotalMilliseconds));
            }
        }
    }
}
