using System.Security.Cryptography;

namespace SchemaScout.Domain.Masking.Crypto;

/// <summary>
/// Material de clave YA DERIVADO de una clave de dominio, listo para los proveedores. Encapsula
/// las subclaves por algoritmo (HKDF, §5.1) y el key schedule de FF1, expandido una vez. Es la
/// ÚNICA clase con bytes de clave en claro y su superficie está deliberadamente cerrada:
///
/// <list type="bullet">
///   <item>Los accesos a bytes/cifrador son <c>internal</c>: solo los proveedores del propio
///     ensamblado de dominio los ven; ningún adaptador ni test externo puede leerlos.</item>
///   <item><see cref="ToString"/> está redactado: nunca imprime material (requisito: claves
///     jamás en logs).</item>
///   <item>No expone propiedad pública alguna: <c>System.Text.Json</c> serializa <c>{}</c>
///     (requisito: claves jamás serializadas).</item>
///   <item><see cref="Dispose"/> hace <see cref="CryptographicOperations.ZeroMemory"/> de cada
///     subclave (requisito §5.1: las subclaves se destruyen al cerrar el run).</item>
/// </list>
///
/// La construye el adaptador de infraestructura tras desenvolver la clave de dominio bajo la
/// master; nunca el dominio ni un contrato público con bytes crudos.
/// </summary>
public sealed class DomainKeyMaterial : IDisposable
{
    private readonly byte[] _ff1Key;
    private readonly byte[] _hmacTokenKey;
    private readonly byte[] _dictKey;
    private readonly byte[] _perturbKey;
    private readonly byte[] _permKey;
    private readonly byte[] _dateShiftKey;
    private readonly Ff1Cipher _ff1;
    private bool _disposed;

    private DomainKeyMaterial(
        byte[] ff1Key,
        byte[] hmacTokenKey,
        byte[] dictKey,
        byte[] perturbKey,
        byte[] permKey,
        byte[] dateShiftKey)
    {
        _ff1Key = ff1Key;
        _hmacTokenKey = hmacTokenKey;
        _dictKey = dictKey;
        _perturbKey = perturbKey;
        _permKey = permKey;
        _dateShiftKey = dateShiftKey;
        _ff1 = new Ff1Cipher(ff1Key);
    }

    /// <summary>
    /// Deriva todas las subclaves de una clave de dominio de 32 bytes con HKDF-SHA256 (RFC 5869,
    /// §7.1). La clave raíz no se retiene: solo el material derivado. Es determinista: la misma
    /// clave de dominio produce siempre las mismas subclaves y, por tanto, las mismas máscaras.
    /// </summary>
    public static DomainKeyMaterial Derive(ReadOnlySpan<byte> domainRootKey)
    {
        if (domainRootKey.Length != 32)
        {
            throw new ArgumentException("La clave de dominio debe ser de 32 bytes (256 bits).", nameof(domainRootKey));
        }

        return new DomainKeyMaterial(
            DeriveSubkey(domainRootKey, SubkeyPurpose.Ff1),
            DeriveSubkey(domainRootKey, SubkeyPurpose.HmacToken),
            DeriveSubkey(domainRootKey, SubkeyPurpose.Dictionary),
            DeriveSubkey(domainRootKey, SubkeyPurpose.Perturbation),
            DeriveSubkey(domainRootKey, SubkeyPurpose.Permutation),
            DeriveSubkey(domainRootKey, SubkeyPurpose.DateShift));
    }

    private static byte[] DeriveSubkey(ReadOnlySpan<byte> rootKey, SubkeyPurpose purpose)
    {
        var subkey = new byte[32];
        HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            rootKey,
            subkey,
            salt: ReadOnlySpan<byte>.Empty,
            SubkeyPurposeLabels.Label(purpose));
        return subkey;
    }

    internal Ff1Cipher Ff1
    {
        get
        {
            ThrowIfDisposed();
            return _ff1;
        }
    }

    internal ReadOnlySpan<byte> Subkey(SubkeyPurpose purpose)
    {
        ThrowIfDisposed();
        return purpose switch
        {
            SubkeyPurpose.HmacToken => _hmacTokenKey,
            SubkeyPurpose.Dictionary => _dictKey,
            SubkeyPurpose.Perturbation => _perturbKey,
            SubkeyPurpose.Permutation => _permKey,
            SubkeyPurpose.DateShift => _dateShiftKey,
            SubkeyPurpose.Ff1 => _ff1Key,
            _ => throw new ArgumentOutOfRangeException(nameof(purpose))
        };
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(DomainKeyMaterial));
        }
    }

    /// <summary>Redactado a propósito: el material de clave jamás aparece en logs ni en errores.</summary>
    public override string ToString() => "DomainKeyMaterial(redacted)";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ff1.Dispose();
        CryptographicOperations.ZeroMemory(_ff1Key);
        CryptographicOperations.ZeroMemory(_hmacTokenKey);
        CryptographicOperations.ZeroMemory(_dictKey);
        CryptographicOperations.ZeroMemory(_perturbKey);
        CryptographicOperations.ZeroMemory(_permKey);
        CryptographicOperations.ZeroMemory(_dateShiftKey);
    }
}
