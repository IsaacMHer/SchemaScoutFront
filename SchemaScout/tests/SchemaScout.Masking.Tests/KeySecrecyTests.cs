using System.Text.Json;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.Crypto;
using SchemaScout.Infrastructure.Masking;
using SchemaScout.Masking.Tests.Support;
using Xunit;

namespace SchemaScout.Masking.Tests;

/// <summary>
/// Requisito: las claves nunca en logs, nunca en excepciones, nunca serializadas. Se comprueba
/// que el material de clave no aparece por ToString, por serialización JSON del material, del
/// handle, del contexto ni de la clave envuelta, y que un error de resolución no filtra bytes.
/// </summary>
public sealed class KeySecrecyTests
{
    private static readonly string DomainKeyHex = Convert.ToHexString(MaskingHarness.DomainKey);
    private static readonly string DomainKeyBase64 = Convert.ToBase64String(MaskingHarness.DomainKey);

    [Fact]
    public void DomainKeyMaterial_tostring_is_redacted()
    {
        using var material = DomainKeyMaterial.Derive(MaskingHarness.DomainKey);
        Assert.Equal("DomainKeyMaterial(redacted)", material.ToString());
        AssertNoKeyBytes(material.ToString());
    }

    [Fact]
    public void DomainKeyMaterial_serializes_to_nothing()
    {
        using var material = DomainKeyMaterial.Derive(MaskingHarness.DomainKey);
        var json = JsonSerializer.Serialize(material);

        Assert.Equal("{}", json); // no expone propiedad pública alguna
        AssertNoKeyBytes(json);
    }

    [Fact]
    public void KeyHandle_only_exposes_a_non_secret_id()
    {
        using var harness = new MaskingHarness();
        var handle = harness.Key;

        AssertNoKeyBytes(handle.ToString());
        Assert.Contains(handle.KeyId.ToString(), handle.ToString());
        AssertNoKeyBytes(JsonSerializer.Serialize(handle));
    }

    [Fact]
    public void MaskingContext_serialization_leaks_no_key_material()
    {
        using var harness = new MaskingHarness();
        var context = harness.Context(ValueDomainDescriptor.Numeric(10));

        AssertNoKeyBytes(JsonSerializer.Serialize(context));
    }

    [Fact]
    public void WrappedDomainKey_persists_ciphertext_not_plaintext()
    {
        using var master = new RawMasterKeyProvider(MaskingHarness.MasterKey);
        var wrapped = DomainKeyWrapper.Wrap(master, MaskingHarness.DomainId, 1, MaskingHarness.DomainKey);

        AssertNoKeyBytes(JsonSerializer.Serialize(wrapped));
    }

    [Fact]
    public void Key_resolution_failure_message_leaks_no_key_material()
    {
        using var master = new RawMasterKeyProvider(MaskingHarness.MasterKey);
        var store = new InMemoryWrappedKeyStore();
        store.Add(DomainKeyWrapper.Wrap(master, MaskingHarness.DomainId, 1, MaskingHarness.DomainKey));
        store.Destroy(new SchemaScout.Domain.Ports.KeyReference(MaskingHarness.DomainId, 1));
        using var vault = new LocalKeyVault(master, store);

        var ex = Assert.Throws<KeyUnavailableException>(
            () => vault.Resolve(new SchemaScout.Domain.Ports.KeyReference(MaskingHarness.DomainId, 1)));

        AssertNoKeyBytes(ex.ToString());
    }

    private static void AssertNoKeyBytes(string text)
    {
        Assert.DoesNotContain(DomainKeyHex, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(DomainKeyBase64, text, StringComparison.Ordinal);
    }
}
