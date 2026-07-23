using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Resuelve las credenciales de un destino de masking registrado (ADR-014 §A). Puerto DISTINTO de
/// <see cref="ISecretStore"/> a propósito: ambos resuelven "una cadena de conexión a partir de una
/// referencia opaca", pero uno recibe <see cref="DataSourceRef"/> y el otro <see cref="MaskedTargetRef"/>
/// — tipos que el compilador nunca deja confundir. Es la mitigación estructural #1 de ADR-014: cruzar
/// la conexión de la fuente con la del destino es un error de compilación, no una revisión de código.
/// </summary>
public interface IMaskedTargetSecretStore
{
    /// <exception cref="KeyNotFoundException">El destino no está registrado.</exception>
    Task<ResolvedTargetConnection> ResolveAsync(MaskedTargetRef target, CancellationToken cancellationToken = default);
}

/// <summary>Conexión de destino resuelta. La cadena nunca se registra en logs ni se propaga a mensajes de error.</summary>
public sealed record ResolvedTargetConnection(DatabaseEngine Engine, string ConnectionString);
