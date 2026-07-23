using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Introspection;

/// <summary>
/// Secret store en memoria, para composición local y tests. La implementación de producción
/// lee del almacén protegido del host (ADR-008); ninguna de las dos deja que la cadena de
/// conexión cruce un contrato de dominio.
/// </summary>
public sealed class StaticSecretStore : ISecretStore
{
    private readonly Dictionary<Guid, ResolvedConnection> _connections = [];

    public StaticSecretStore Register(DataSourceRef dataSource, string connectionString)
    {
        _connections[dataSource.Id] = new ResolvedConnection(dataSource.Engine, connectionString);
        return this;
    }

    public Task<ResolvedConnection> ResolveAsync(DataSourceRef dataSource, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        return _connections.TryGetValue(dataSource.Id, out var resolved)
            ? Task.FromResult(resolved)
            : throw new KeyNotFoundException($"La fuente {dataSource.Id} no está registrada en el secret store.");
    }
}
