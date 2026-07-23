using SchemaScout.Domain.DataSources;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Puerto de persistencia del agregado <see cref="DataSource"/> (§4.1, §6 arquitectura). Cubre
/// tanto el registro de la fuente como el de su conexión: en este dominio no existe un concepto
/// de "proyecto" separado de la fuente registrada.
/// </summary>
public interface IDataSourceRepository
{
    /// <summary>Persiste una fuente nueva.</summary>
    /// <exception cref="DomainConflictException">Ya existe una fuente con el mismo nombre.</exception>
    Task AddAsync(DataSource dataSource, CancellationToken cancellationToken = default);

    /// <summary>Persiste el estado actual de una fuente ya existente (transición de status, rotación de secreto).</summary>
    Task SaveAsync(DataSource dataSource, CancellationToken cancellationToken = default);

    Task<DataSource?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<DataSource?> FindByNameAsync(string name, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DataSource>> ListAsync(DataSourceStatus? status = null, CancellationToken cancellationToken = default);
}
