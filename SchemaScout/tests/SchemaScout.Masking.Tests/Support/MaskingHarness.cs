using System.Text;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Masking;

namespace SchemaScout.Masking.Tests.Support;

/// <summary>
/// Andamiaje de tests: monta un <see cref="LocalKeyVault"/> real con una master y una clave de
/// dominio FIJAS (para reproducibilidad) y produce <see cref="MaskingContext"/> listos. Usa el
/// camino de producción completo (envoltura AES-GCM, KCV, HKDF), no atajos.
/// </summary>
public sealed class MaskingHarness : IDisposable
{
    // Material FIJO: los tests de determinismo cross-instancia dependen de que la máscara sea
    // función solo de la clave, no del proceso.
    public static readonly byte[] MasterKey = Enumerable.Range(0, 32).Select(i => (byte)(i + 1)).ToArray();
    public static readonly byte[] DomainKey = Enumerable.Range(0, 32).Select(i => (byte)(0xA0 ^ i)).ToArray();
    public static readonly Guid DomainId = new("11111111-2222-3333-4444-555555555555");

    private readonly RawMasterKeyProvider _master;
    private readonly LocalKeyVault _vault;
    private readonly KeyReference _reference;

    public MaskingHarness(int keyVersion = 1)
    {
        _master = new RawMasterKeyProvider(MasterKey);
        var store = new InMemoryWrappedKeyStore();
        store.Add(DomainKeyWrapper.Wrap(_master, DomainId, keyVersion, DomainKey));
        _vault = new LocalKeyVault(_master, store);
        _reference = new KeyReference(DomainId, keyVersion);
    }

    public KeyHandle Key => _vault.Resolve(_reference);

    /// <summary>Construye un contexto con el tweak canónico del dominio (§3.5).</summary>
    public MaskingContext Context(ValueDomainDescriptor domain, string tweakLabel = "dom/default", int scheme = 1)
    {
        var tweak = Encoding.UTF8.GetBytes($"SchemaScout/s{scheme}/{tweakLabel}");
        return new MaskingContext(Key, tweak, domain, scheme);
    }

    public void Dispose()
    {
        _vault.Dispose();
        _master.Dispose();
    }
}
