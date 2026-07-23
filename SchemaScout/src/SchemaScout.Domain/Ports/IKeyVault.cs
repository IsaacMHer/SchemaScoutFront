using SchemaScout.Domain.Masking;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Puerto de resolución de claves (§6.3, ADR-008). El dominio solo conoce
/// <see cref="KeyReference"/> y <see cref="KeyHandle"/> opacos; la resolución real —desenvolver
/// la clave de dominio bajo la master, derivar subclaves— vive en el adaptador de
/// infraestructura. El vault es dueño del ciclo de vida del material derivado: al liberarlo
/// (fin del run), las subclaves se borran de memoria (<c>ZeroMemory</c>, §5.1).
/// </summary>
public interface IKeyVault : IDisposable
{
    /// <summary>
    /// Resuelve una referencia de clave a un handle utilizable. La misma referencia dentro de un
    /// vault devuelve un handle equivalente (mismo material) para no reexpandir el key schedule.
    /// </summary>
    /// <exception cref="KeyUnavailableException">
    /// La clave no existe, fue destruida (crypto-shredding) o la master no la desenvuelve.
    /// </exception>
    KeyHandle Resolve(KeyReference reference);
}

/// <summary>
/// Referencia no secreta a la clave de un dominio de identidad, con su versión (§5.3). Rotar la
/// clave de un dominio es emitir una <see cref="KeyVersion"/> nueva; un destino jamás mezcla
/// versiones de un mismo dominio.
/// </summary>
public sealed record KeyReference(Guid IdentityDomainId, int KeyVersion);
