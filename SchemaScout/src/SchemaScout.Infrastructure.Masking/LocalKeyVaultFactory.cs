using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Masking;

/// <summary>
/// Adaptador de <see cref="IKeyVaultFactory"/>: crea un <see cref="LocalKeyVault"/> nuevo por
/// llamada (ADR-014 §E). Nunca se registra el vault en sí como singleton — solo la fábrica —
/// porque el vault cachea material derivado que debe destruirse (<c>ZeroMemory</c>) al cierre de
/// cada run, no compartirse entre runs.
/// </summary>
public sealed class LocalKeyVaultFactory(IMasterKeyProvider masterKeyProvider, IWrappedKeyStore keyStore) : IKeyVaultFactory
{
    public IKeyVault Create() => new LocalKeyVault(masterKeyProvider, keyStore);
}
