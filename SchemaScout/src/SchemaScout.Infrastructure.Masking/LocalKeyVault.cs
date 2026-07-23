using System.Collections.Concurrent;
using System.Security.Cryptography;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.Crypto;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Masking;

/// <summary>
/// Adaptador de <see cref="IKeyVault"/> (§6.3, ADR-008). Es el ÚNICO lugar donde una clave de
/// dominio existe en claro, y solo transitoriamente: resuelve una <see cref="KeyReference"/>
/// desenvolviéndola bajo la master, deriva el material de subclaves y devuelve un
/// <see cref="KeyHandle"/> opaco. El material se cachea por referencia (para no reexpandir el key
/// schedule de AES en cada valor) y se destruye —<c>ZeroMemory</c> de cada subclave— al liberar
/// el vault al cierre del run (§5.1). La clave de dominio en claro se borra inmediatamente tras
/// derivar; nunca se retiene.
/// </summary>
public sealed class LocalKeyVault : IKeyVault
{
    private readonly IMasterKeyProvider _masterKeyProvider;
    private readonly IWrappedKeyStore _keyStore;
    private readonly ConcurrentDictionary<KeyReference, KeyHandle> _resolved = new();
    // El vault conserva el material que crea (vía Derive) para poder borrarlo al cierre: el
    // KeyHandle mantiene el material oculto tras un campo internal que la infraestructura no ve.
    private readonly ConcurrentBag<DomainKeyMaterial> _materials = new();
    private bool _disposed;

    public LocalKeyVault(IMasterKeyProvider masterKeyProvider, IWrappedKeyStore keyStore)
    {
        _masterKeyProvider = masterKeyProvider;
        _keyStore = keyStore;
    }

    public KeyHandle Resolve(KeyReference reference)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return _resolved.GetOrAdd(reference, ResolveUncached);
    }

    private KeyHandle ResolveUncached(KeyReference reference)
    {
        var wrapped = _keyStore.Find(reference)
            ?? throw new KeyUnavailableException(
                $"No hay clave para el dominio {reference.IdentityDomainId} versión {reference.KeyVersion}.");

        if (wrapped.IsDestroyed)
        {
            throw new KeyUnavailableException(
                $"La clave del dominio {reference.IdentityDomainId} fue destruida (crypto-shredding).");
        }

        Span<byte> domainKey = stackalloc byte[32];
        try
        {
            DomainKeyWrapper.Unwrap(_masterKeyProvider, wrapped, domainKey);
            var material = DomainKeyMaterial.Derive(domainKey);
            _materials.Add(material);
            return new KeyHandle(wrapped.KeyId, material);
        }
        catch (CryptographicException ex)
        {
            // El mensaje jamás incluye material de clave.
            throw new KeyUnavailableException("No se pudo desenvolver la clave de dominio.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(domainKey);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var material in _materials)
        {
            material.Dispose();
        }

        _resolved.Clear();
    }
}
