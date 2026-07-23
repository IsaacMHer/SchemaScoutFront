using System.Security.Cryptography;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.Crypto;
using SchemaScout.Domain.Masking.Providers;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Masking;
using SchemaScout.Masking.Tests.Support;
using Xunit;

namespace SchemaScout.Masking.Tests;

/// <summary>
/// Modelo de claves (§5): envoltura/desenvoltura bajo la master (AES-GCM + KCV), fidelidad del
/// round-trip, detección de master incorrecta y crypto-shredding.
/// </summary>
public sealed class KeyVaultTests
{
    private static readonly Guid DomainId = MaskingHarness.DomainId;

    [Fact]
    public void Unwrapped_key_reproduces_the_same_mask_as_the_original_domain_key()
    {
        using var master = new RawMasterKeyProvider(MaskingHarness.MasterKey);
        var store = new InMemoryWrappedKeyStore();
        store.Add(DomainKeyWrapper.Wrap(master, DomainId, 1, MaskingHarness.DomainKey));
        using var vault = new LocalKeyVault(master, store);
        var provider = new FpeNumericProvider();
        var domain = ValueDomainDescriptor.Numeric(10);
        var tweak = "SchemaScout/s1/dom/x"u8.ToArray();

        var viaVault = provider.Mask("5512345678",
            new MaskingContext(vault.Resolve(new KeyReference(DomainId, 1)), tweak, domain, 1));

        // Handle construido directamente desde la clave de dominio en claro (mismo material).
        using var direct = DomainKeyMaterial.Derive(MaskingHarness.DomainKey);
        var viaDirect = provider.Mask("5512345678",
            new MaskingContext(new KeyHandle(Guid.NewGuid(), direct), tweak, domain, 1));

        Assert.Equal(viaDirect, viaVault);
    }

    [Fact]
    public void Wrong_master_key_is_detected_and_surfaced_as_key_unavailable()
    {
        using var wrappingMaster = new RawMasterKeyProvider(MaskingHarness.MasterKey);
        var store = new InMemoryWrappedKeyStore();
        store.Add(DomainKeyWrapper.Wrap(wrappingMaster, DomainId, 1, MaskingHarness.DomainKey));

        var otherMasterBytes = new byte[32];
        RandomNumberGenerator.Fill(otherMasterBytes);
        using var wrongMaster = new RawMasterKeyProvider(otherMasterBytes);
        using var vault = new LocalKeyVault(wrongMaster, store);

        Assert.Throws<KeyUnavailableException>(() => vault.Resolve(new KeyReference(DomainId, 1)));
    }

    [Fact]
    public void Destroyed_key_cannot_be_resolved()
    {
        using var master = new RawMasterKeyProvider(MaskingHarness.MasterKey);
        var store = new InMemoryWrappedKeyStore();
        store.Add(DomainKeyWrapper.Wrap(master, DomainId, 1, MaskingHarness.DomainKey));
        store.Destroy(new KeyReference(DomainId, 1));
        using var vault = new LocalKeyVault(master, store);

        Assert.Throws<KeyUnavailableException>(() => vault.Resolve(new KeyReference(DomainId, 1)));
    }

    [Fact]
    public void Missing_key_cannot_be_resolved()
    {
        using var master = new RawMasterKeyProvider(MaskingHarness.MasterKey);
        using var vault = new LocalKeyVault(master, new InMemoryWrappedKeyStore());

        Assert.Throws<KeyUnavailableException>(() => vault.Resolve(new KeyReference(DomainId, 99)));
    }

    [Fact]
    public void Random_domain_key_round_trips_through_wrap_and_unwrap()
    {
        using var master = RawMasterKeyProvider.CreateRandom();
        var wrapped = DomainKeyWrapper.CreateAndWrap(master, DomainId, 1);

        Span<byte> unwrapped = stackalloc byte[32];
        DomainKeyWrapper.Unwrap(master, wrapped, unwrapped);

        // La envoltura autentica y el KCV valida: si llegamos aquí sin excepción, el round-trip es fiel.
        Assert.False(unwrapped.ToArray().All(b => b == 0));
    }
}
