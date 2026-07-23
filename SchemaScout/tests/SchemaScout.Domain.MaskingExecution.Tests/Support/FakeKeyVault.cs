using System.Security.Cryptography;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.Crypto;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.MaskingExecution.Tests.Support;

/// <summary>
/// Vault en memoria: deriva una clave aleatoria la primera vez que ve una <see cref="KeyReference"/>
/// y la cachea (igual que <c>LocalKeyVault</c> real), sin tocar <c>IWrappedKeyStore</c>/master key —
/// suficiente para probar el motor sin infraestructura de persistencia de claves.
/// </summary>
internal sealed class FakeKeyVault : IKeyVault
{
    private readonly Dictionary<KeyReference, KeyHandle> _handles = [];
    private readonly List<DomainKeyMaterial> _materials = [];

    public KeyHandle Resolve(KeyReference reference)
    {
        if (_handles.TryGetValue(reference, out var existing))
        {
            return existing;
        }

        var rootKey = new byte[32];
        RandomNumberGenerator.Fill(rootKey);
        var material = DomainKeyMaterial.Derive(rootKey);
        _materials.Add(material);

        var handle = new KeyHandle(reference.IdentityDomainId, material);
        _handles[reference] = handle;
        return handle;
    }

    public void Dispose()
    {
        foreach (var material in _materials)
        {
            material.Dispose();
        }
    }
}

internal sealed class FakeKeyVaultFactory : IKeyVaultFactory
{
    public List<FakeKeyVault> Created { get; } = [];

    public IKeyVault Create()
    {
        var vault = new FakeKeyVault();
        Created.Add(vault);
        return vault;
    }
}
