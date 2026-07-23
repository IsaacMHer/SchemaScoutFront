using SchemaScout.Domain.MaskedTargets;

namespace SchemaScout.Domain.Ports;

/// <summary>Puerto de persistencia del agregado <see cref="MaskedTarget"/> (ADR-014 §A), simétrico a <see cref="IDataSourceRepository"/>.</summary>
public interface IMaskedTargetRepository
{
    /// <exception cref="DomainConflictException">Ya existe un destino con el mismo nombre.</exception>
    Task AddAsync(MaskedTarget target, CancellationToken cancellationToken = default);

    Task SaveAsync(MaskedTarget target, CancellationToken cancellationToken = default);

    Task<MaskedTarget?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MaskedTarget>> ListAsync(MaskedTargetStatus? status = null, CancellationToken cancellationToken = default);
}
