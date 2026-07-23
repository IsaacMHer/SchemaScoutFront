using SchemaScout.Domain.Model;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Puerto de persistencia del agregado <see cref="SchemaSnapshot"/> (§4.2, §6 arquitectura).
/// <see cref="GetAsync"/> rehidrata el agregado completo: por CQRS-lite (ADR-010) esto está
/// reservado a los casos de uso que realmente necesitan el agregado en memoria — captura e
/// inferencia (§4.2 v2: "el agregado solo se materializa en memoria durante la captura y la
/// inferencia") — nunca a los de exploración, que van por un read model directo aparte.
/// </summary>
public interface ISnapshotRepository
{
    /// <summary>
    /// Persiste una fotografía completa e inmutable. Inserta en una única transacción: un
    /// snapshot parcial nunca queda visible (coherente con <c>schema_snapshot.status</c>).
    /// </summary>
    Task<Guid> SaveAsync(SchemaSnapshot snapshot, CancellationToken cancellationToken = default);

    Task<SchemaSnapshot?> GetAsync(Guid snapshotId, CancellationToken cancellationToken = default);

    /// <summary>El id del snapshot completo más reciente de una fuente, o <c>null</c> si no tiene ninguno.</summary>
    Task<Guid?> GetLatestIdAsync(Guid dataSourceId, CancellationToken cancellationToken = default);
}
