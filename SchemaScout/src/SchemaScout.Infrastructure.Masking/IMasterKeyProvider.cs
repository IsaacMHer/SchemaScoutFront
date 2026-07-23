using System.Security.Cryptography;

namespace SchemaScout.Infrastructure.Masking;

/// <summary>
/// Provee la master key de la instalación, que vive FUERA del metadata store (§5.1, ADR-008).
/// El material solo se materializa dentro de <see cref="UseMasterKey{T}"/> y el llamador no lo
/// retiene: así el vault desenvuelve sin copiar la master a campos de larga vida.
/// </summary>
public interface IMasterKeyProvider
{
    /// <summary>Ejecuta <paramref name="action"/> con la master key (32 bytes) en un buffer efímero.</summary>
    T UseMasterKey<T>(MasterKeyFunc<T> action);
}

/// <summary>Delegado con acceso de solo lectura y efímero a la master key.</summary>
public delegate T MasterKeyFunc<out T>(ReadOnlySpan<byte> masterKey);

/// <summary>
/// Master key en memoria. Para desarrollo y tests; en producción, la master se protege en reposo
/// (DPAPI en Windows). Borra su copia con <see cref="CryptographicOperations.ZeroMemory"/>.
/// </summary>
public sealed class RawMasterKeyProvider : IMasterKeyProvider, IDisposable
{
    private readonly byte[] _masterKey;

    public RawMasterKeyProvider(ReadOnlySpan<byte> masterKey)
    {
        if (masterKey.Length != 32)
        {
            throw new ArgumentException("La master key debe ser de 32 bytes.", nameof(masterKey));
        }

        _masterKey = masterKey.ToArray();
    }

    /// <summary>Genera una master key aleatoria (RandomNumberGenerator, §7.1). Para bootstrap/tests.</summary>
    public static RawMasterKeyProvider CreateRandom()
    {
        Span<byte> key = stackalloc byte[32];
        RandomNumberGenerator.Fill(key);
        var provider = new RawMasterKeyProvider(key);
        CryptographicOperations.ZeroMemory(key);
        return provider;
    }

    public T UseMasterKey<T>(MasterKeyFunc<T> action) => action(_masterKey);

    public void Dispose() => CryptographicOperations.ZeroMemory(_masterKey);
}
