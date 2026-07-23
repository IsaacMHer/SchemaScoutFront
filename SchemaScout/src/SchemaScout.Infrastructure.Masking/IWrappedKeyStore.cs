using System.Collections.Concurrent;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Masking;

/// <summary>
/// Almacén de claves de dominio envueltas (tabla <c>crypto_key</c>). Abstrae la persistencia:
/// aquí una implementación en memoria; en producción, PostgreSQL. Nunca guarda claves en claro.
/// </summary>
public interface IWrappedKeyStore
{
    /// <summary>Devuelve la clave envuelta de la referencia, o <c>null</c> si no existe.</summary>
    WrappedDomainKey? Find(KeyReference reference);

    /// <summary>Persiste una clave de dominio recién envuelta (tabla <c>crypto_key</c>).</summary>
    Task StoreAsync(WrappedDomainKey key, CancellationToken cancellationToken = default);

    /// <summary>Crypto-shredding (§5.4): destruye la clave de forma irreversible; ya no se resuelve.</summary>
    Task DestroyAsync(KeyReference reference, CancellationToken cancellationToken = default);
}

/// <summary>Implementación en memoria, para tests y arranque. Thread-safe.</summary>
public sealed class InMemoryWrappedKeyStore : IWrappedKeyStore
{
    private readonly ConcurrentDictionary<KeyReference, WrappedDomainKey> _keys = new();

    public void Add(WrappedDomainKey key)
    {
        var reference = new KeyReference(key.IdentityDomainId, key.KeyVersion);
        _keys[reference] = key;
    }

    /// <summary>Crypto-shredding (§5.4): marca la clave como destruida de forma irreversible.</summary>
    public void Destroy(KeyReference reference)
    {
        if (_keys.TryGetValue(reference, out var existing))
        {
            _keys[reference] = existing with { IsDestroyed = true };
        }
    }

    public WrappedDomainKey? Find(KeyReference reference) =>
        _keys.TryGetValue(reference, out var key) ? key : null;

    public Task StoreAsync(WrappedDomainKey key, CancellationToken cancellationToken = default)
    {
        Add(key);
        return Task.CompletedTask;
    }

    public Task DestroyAsync(KeyReference reference, CancellationToken cancellationToken = default)
    {
        Destroy(reference);
        return Task.CompletedTask;
    }
}
