using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Resuelve las credenciales de una fuente registrada. Vive fuera del dominio: los puertos
/// solo manejan <see cref="DataSourceRef"/> (ADR-006, corrección 4a de la revisión v1).
/// </summary>
public interface ISecretStore
{
    /// <summary>Devuelve la cadena de conexión de la fuente, ya resuelta contra el almacén local.</summary>
    /// <exception cref="KeyNotFoundException">La fuente no está registrada.</exception>
    Task<ResolvedConnection> ResolveAsync(DataSourceRef dataSource, CancellationToken cancellationToken = default);
}

/// <summary>
/// Conexión resuelta. La cadena nunca se registra en logs ni se propaga a mensajes de error.
/// </summary>
public sealed record ResolvedConnection(DatabaseEngine Engine, string ConnectionString);
