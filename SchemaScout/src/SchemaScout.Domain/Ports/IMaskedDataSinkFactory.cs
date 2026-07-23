namespace SchemaScout.Domain.Ports;

/// <summary>
/// Resuelve el <see cref="IMaskedDataSink"/> correcto para un modo de destino y un motor (ADR-014
/// §A). El adaptador concreto resuelve la conexión de destino internamente vía
/// <see cref="IMaskedTargetSecretStore"/> — nunca vía <see cref="ISecretStore"/> (mitigación
/// estructural #1: cruzar fuente y destino es un error de compilación).
/// </summary>
public interface IMaskedDataSinkFactory
{
    /// <summary>
    /// Async porque resolver la conexión pasa por <see cref="IMaskedTargetSecretStore"/>, un puerto
    /// asíncrono. <paramref name="options"/> es <c>MaskingRun.SinkOptions</c> — p. ej. la ruta de
    /// salida del modo <see cref="MaskedSinkKind.SqlScript"/> — necesario antes del primer
    /// <see cref="IMaskedDataSink.PreflightAsync"/>, no solo dentro de él.
    /// </summary>
    Task<IMaskedDataSink> CreateAsync(
        MaskedSinkKind kind, MaskedTargetRef target, IReadOnlyDictionary<string, string> options,
        CancellationToken cancellationToken = default);
}
