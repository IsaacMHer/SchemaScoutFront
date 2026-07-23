namespace SchemaScout.Domain.Ports;

/// <summary>
/// Resuelve el <see cref="ITableDataReader"/> correcto para el motor de una fuente (ADR-014 §B),
/// simétrico a <c>ISchemaIntrospectorResolver</c>. El adaptador concreto conoce el dialecto SQL
/// (keyset por motor) y resuelve la conexión internamente vía <see cref="ISecretStore"/>.
/// </summary>
public interface ITableDataReaderFactory
{
    /// <summary>Async porque resolver la conexión pasa por <see cref="ISecretStore"/>, un puerto asíncrono.</summary>
    Task<ITableDataReader> CreateAsync(DataSourceRef source, CancellationToken cancellationToken = default);
}
