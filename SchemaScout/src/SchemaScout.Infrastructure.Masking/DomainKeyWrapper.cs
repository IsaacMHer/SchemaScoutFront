using System.Security.Cryptography;

namespace SchemaScout.Infrastructure.Masking;

/// <summary>
/// Envuelve y desenvuelve claves de dominio bajo la master con AES-GCM (§5.1, §7.1). Toda
/// primitiva es de la BCL: <see cref="AesGcm"/> para la envoltura autenticada,
/// <see cref="RandomNumberGenerator"/> para claves y nonces, <see cref="Aes"/> para el KCV y
/// <see cref="CryptographicOperations.FixedTimeEquals"/> para comparar el KCV. No hay AAD porque
/// los metadatos de <see cref="WrappedDomainKey"/> no son secretos ni comprometen la envoltura;
/// el tag de 128 bits ya autentica el criptograma.
/// </summary>
public static class DomainKeyWrapper
{
    private const int KcvLength = 3;

    /// <summary>Genera una clave de dominio aleatoria de 256 bits y la envuelve bajo la master.</summary>
    public static WrappedDomainKey CreateAndWrap(
        IMasterKeyProvider masterKeyProvider,
        Guid identityDomainId,
        int keyVersion)
    {
        Span<byte> domainKey = stackalloc byte[32];
        RandomNumberGenerator.Fill(domainKey);
        try
        {
            return Wrap(masterKeyProvider, identityDomainId, keyVersion, domainKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(domainKey);
        }
    }

    /// <summary>Envuelve una clave de dominio ya generada (32 bytes) bajo la master.</summary>
    public static WrappedDomainKey Wrap(
        IMasterKeyProvider masterKeyProvider,
        Guid identityDomainId,
        int keyVersion,
        ReadOnlySpan<byte> domainKey)
    {
        if (domainKey.Length != 32)
        {
            throw new ArgumentException("La clave de dominio debe ser de 32 bytes.", nameof(domainKey));
        }

        var nonce = new byte[AesGcm.NonceByteSizes.MaxSize]; // 12 bytes.
        RandomNumberGenerator.Fill(nonce);
        var ciphertext = new byte[domainKey.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize]; // 16 bytes.
        var kcv = ComputeKcv(domainKey);

        var localDomainKey = domainKey.ToArray();
        try
        {
            masterKeyProvider.UseMasterKey<bool>(master =>
            {
                using var gcm = new AesGcm(master, tag.Length);
                gcm.Encrypt(nonce, localDomainKey, ciphertext, tag);
                return true;
            });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(localDomainKey);
        }

        return new WrappedDomainKey
        {
            IdentityDomainId = identityDomainId,
            KeyVersion = keyVersion,
            KeyId = Guid.NewGuid(),
            Nonce = nonce,
            Ciphertext = ciphertext,
            Tag = tag,
            KeyCheckValue = kcv
        };
    }

    /// <summary>
    /// Desenvuelve la clave de dominio en <paramref name="destination"/> (32 bytes). Verifica el
    /// KCV con <see cref="CryptographicOperations.FixedTimeEquals"/>: una master incorrecta se
    /// detecta al instante (además de la autenticación de AES-GCM).
    /// </summary>
    /// <exception cref="CryptographicException">La envoltura no autentica (master incorrecta o dato alterado).</exception>
    public static void Unwrap(IMasterKeyProvider masterKeyProvider, WrappedDomainKey wrapped, Span<byte> destination)
    {
        if (destination.Length != 32)
        {
            throw new ArgumentException("El destino debe ser de 32 bytes.", nameof(destination));
        }

        var plaintext = new byte[32];
        try
        {
            masterKeyProvider.UseMasterKey<bool>(master =>
            {
                using var gcm = new AesGcm(master, wrapped.Tag.Length);
                gcm.Decrypt(wrapped.Nonce, wrapped.Ciphertext, wrapped.Tag, plaintext);
                return true;
            });

            var kcv = ComputeKcv(plaintext);
            if (!CryptographicOperations.FixedTimeEquals(kcv, wrapped.KeyCheckValue))
            {
                throw new CryptographicException("El KCV no coincide: master incorrecta o clave alterada.");
            }

            plaintext.CopyTo(destination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>KCV = AES-ECB de un bloque fijo bajo la clave de dominio, truncado (ADR-008).</summary>
    private static byte[] ComputeKcv(ReadOnlySpan<byte> domainKey)
    {
        using var aes = Aes.Create();
        aes.Key = domainKey.ToArray();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;

        Span<byte> zeroBlock = stackalloc byte[16];
        Span<byte> encrypted = stackalloc byte[16];
        aes.EncryptEcb(zeroBlock, encrypted, PaddingMode.None);
        return encrypted[..KcvLength].ToArray();
    }
}
