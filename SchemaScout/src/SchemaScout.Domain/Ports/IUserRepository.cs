using SchemaScout.Domain.Identity;

namespace SchemaScout.Domain.Ports;

/// <summary>Puerto de persistencia del agregado <see cref="AppUser"/>.</summary>
public interface IUserRepository
{
    /// <exception cref="DomainConflictException">Ya existe un usuario con el mismo username.</exception>
    Task AddAsync(AppUser user, CancellationToken cancellationToken = default);

    Task SaveAsync(AppUser user, CancellationToken cancellationToken = default);

    Task<AppUser?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<AppUser?> FindByUsernameAsync(string username, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AppUser>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Para el bootstrap de primer arranque: true si ya existe al menos un usuario.</summary>
    Task<bool> AnyAsync(CancellationToken cancellationToken = default);
}
