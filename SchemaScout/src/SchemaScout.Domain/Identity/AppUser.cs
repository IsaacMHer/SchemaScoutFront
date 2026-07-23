namespace SchemaScout.Domain.Identity;

/// <summary>
/// Rol de un usuario (self-hosted, un solo tenant — sin conceptos de organización o tenant
/// separados). Admin y Analyst pueden mutar datos; ReadOnly nunca. Solo Admin gestiona usuarios
/// y credenciales de fuentes (rotar/retirar).
/// </summary>
public enum UserRole
{
    Admin,
    Analyst,
    ReadOnly
}

/// <summary>
/// Agregado raíz de un usuario de la aplicación. El hash de contraseña vive aquí ya calculado
/// (<c>IPasswordHasher</c> lo produce en el adaptador de infraestructura); este tipo nunca ve la
/// contraseña en claro.
/// </summary>
public sealed class AppUser
{
    private AppUser(Guid id, string username, string passwordHash, UserRole role, bool isActive, DateTimeOffset createdAt)
    {
        Id = id;
        Username = username;
        PasswordHash = passwordHash;
        Role = role;
        IsActive = isActive;
        CreatedAt = createdAt;
    }

    public Guid Id { get; }
    public string Username { get; }
    public string PasswordHash { get; private set; }
    public UserRole Role { get; private set; }
    public bool IsActive { get; private set; }
    public DateTimeOffset CreatedAt { get; }

    public static AppUser Create(Guid id, string username, string passwordHash, UserRole role, DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrWhiteSpace(passwordHash);
        return new AppUser(id, username, passwordHash, role, isActive: true, createdAt);
    }

    /// <summary>Reconstruye un usuario ya persistido. Uso exclusivo del repositorio.</summary>
    public static AppUser Rehydrate(Guid id, string username, string passwordHash, UserRole role, bool isActive, DateTimeOffset createdAt) =>
        new(id, username, passwordHash, role, isActive, createdAt);

    /// <exception cref="DomainConflictException">El usuario está desactivado.</exception>
    public void ChangeRole(UserRole role)
    {
        RequireActive();
        Role = role;
    }

    public void ChangePasswordHash(string newHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newHash);
        PasswordHash = newHash;
    }

    /// <summary>Desactiva el usuario: sigue existiendo (el audit log lo referencia por id) pero no puede autenticarse ni ser reasignado.</summary>
    public void Deactivate() => IsActive = false;

    public void Reactivate() => IsActive = true;

    private void RequireActive()
    {
        if (!IsActive)
        {
            throw new DomainConflictException($"El usuario {Id} está desactivado.");
        }
    }
}
