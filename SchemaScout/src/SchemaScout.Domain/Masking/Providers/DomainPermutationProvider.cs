using System.Collections.Concurrent;
using System.Text;
using SchemaScout.Domain.Masking.Crypto;

namespace SchemaScout.Domain.Masking.Providers;

/// <summary>
/// Permutación con clave de un catálogo finito (&lt; 10⁶): miembros de ENUM, entidades
/// federativas, códigos de banco, códigos postales (§3.6). Garantiza que el valor enmascarado es
/// un miembro válido del catálogo (a diferencia de FPE de dígitos, que produciría códigos
/// inexistentes). Biyectivo sobre el catálogo. La permutación se materializa una vez por
/// (clave, tweak, catálogo) y se cachea; las consultas son O(1).
///
/// Límite honesto (§6.2): en catálogos pequeños con distribución sesgada y pública, la
/// permutación con clave garantiza validez estructural del destino, no confidencialidad del valor.
/// </summary>
public sealed class DomainPermutationProvider : IMaskingProvider
{
    // Caché de permutaciones materializadas. La clave es NO secreta (identidad de clave + tweak +
    // catálogo); el valor es la permutación, que es justamente la salida ya pública del masking.
    private readonly ConcurrentDictionary<string, PermutationEntry> _cache = new();

    public MaskingMethod Method => MaskingMethod.DomainPermutation;

    public bool Supports(ValueDomainDescriptor domain) =>
        domain.Kind == ValueDomainKind.Catalog && domain.Catalog.Count > 0;

    public string Mask(string canonicalValue, in MaskingContext context)
    {
        var domain = context.OutputDomain;
        if (!Supports(domain))
        {
            throw new FormatNotMaskableException("El dominio no es un catálogo finito no vacío.");
        }

        var entry = GetOrBuild(domain, context);
        if (!entry.Index.TryGetValue(canonicalValue, out var position))
        {
            throw new FormatNotMaskableException("El valor no pertenece al catálogo declarado.");
        }

        return entry.Members[entry.Permutation.MapForward(position)];
    }

    private PermutationEntry GetOrBuild(ValueDomainDescriptor domain, in MaskingContext context)
    {
        var cacheKey = BuildCacheKey(context.Key.KeyId, context.Tweak.Span, domain);
        var localContext = context;
        return _cache.GetOrAdd(cacheKey, _ => Build(domain, localContext));
    }

    private static PermutationEntry Build(ValueDomainDescriptor domain, in MaskingContext context)
    {
        var members = domain.Catalog;
        var index = new Dictionary<string, int>(members.Count);
        for (var i = 0; i < members.Count; i++)
        {
            if (!index.TryAdd(members[i], i))
            {
                throw new FormatNotMaskableException("El catálogo tiene miembros repetidos.");
            }
        }

        var permutation = DeterministicPermutation.Build(
            members.Count,
            context.Key.Material.Subkey(SubkeyPurpose.Permutation),
            context.Tweak.Span);

        return new PermutationEntry(members, index, permutation);
    }

    private static string BuildCacheKey(Guid keyId, ReadOnlySpan<byte> tweak, ValueDomainDescriptor domain)
    {
        var sb = new StringBuilder();
        sb.Append(keyId.ToString("N"));
        sb.Append('|');
        sb.Append(Convert.ToHexString(tweak));
        sb.Append('|');
        sb.Append(domain.CatalogId ?? "?");
        sb.Append('|');
        sb.Append(domain.CatalogHash ?? "?");
        return sb.ToString();
    }

    public MaskingCapabilities DescribeCapabilities() => new()
    {
        Method = Method,
        SupportedKinds = new[] { ValueDomainKind.Catalog },
        MinimumDomainSize = 1,
        IsInjective = true
    };

    private sealed record PermutationEntry(
        IReadOnlyList<string> Members,
        Dictionary<string, int> Index,
        DeterministicPermutation Permutation);
}
