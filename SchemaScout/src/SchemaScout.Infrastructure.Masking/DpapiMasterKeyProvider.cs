using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace SchemaScout.Infrastructure.Masking;

/// <summary>
/// Master key en reposo protegida con DPAPI (§7.1): el fichero guarda la master cifrada por
/// <see cref="ProtectedData"/> a nivel de máquina o usuario. Windows únicamente. La clave en
/// claro solo existe dentro de <see cref="UseMasterKey{T}"/> y se borra tras usarla.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiMasterKeyProvider : IMasterKeyProvider
{
    private readonly string _protectedFilePath;
    private readonly DataProtectionScope _scope;

    public DpapiMasterKeyProvider(string protectedFilePath, DataProtectionScope scope = DataProtectionScope.CurrentUser)
    {
        _protectedFilePath = protectedFilePath;
        _scope = scope;
    }

    /// <summary>
    /// Crea una master key aleatoria y la persiste protegida por DPAPI si el fichero no existe.
    /// Idempotente: si ya existe, no la regenera (regenerarla invalidaría todas las máscaras).
    /// </summary>
    public void EnsureInitialized()
    {
        if (File.Exists(_protectedFilePath))
        {
            return;
        }

        Span<byte> key = stackalloc byte[32];
        RandomNumberGenerator.Fill(key);
        var protectedBytes = ProtectedData.Protect(key.ToArray(), optionalEntropy: null, _scope);
        CryptographicOperations.ZeroMemory(key);

        var directory = Path.GetDirectoryName(_protectedFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(_protectedFilePath, protectedBytes);
    }

    public T UseMasterKey<T>(MasterKeyFunc<T> action)
    {
        var protectedBytes = File.ReadAllBytes(_protectedFilePath);
        var master = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, _scope);
        try
        {
            return action(master);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(master);
        }
    }
}
