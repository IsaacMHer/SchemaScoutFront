using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>Adaptador de <see cref="IPasswordHasher"/> sobre BCrypt (work factor por defecto de la librería, 11).</summary>
public sealed class PasswordHasher : IPasswordHasher
{
    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        return BCrypt.Net.BCrypt.EnhancedHashPassword(password);
    }

    public bool Verify(string password, string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        return BCrypt.Net.BCrypt.EnhancedVerify(password, hash);
    }
}
