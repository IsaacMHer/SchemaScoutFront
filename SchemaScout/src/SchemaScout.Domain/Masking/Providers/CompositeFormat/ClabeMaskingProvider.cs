using SchemaScout.Domain.Masking.Crypto;

namespace SchemaScout.Domain.Masking.Providers.CompositeFormat;

/// <summary>
/// Enmascara una CLABE (18 dígitos) por subcampos + verificador recalculado (§2.2, §4): código
/// de banco por permutación de catálogo (el banco enmascarado debe ser un banco REAL o el
/// validador del destino lo rechaza), plaza+cuenta (14 dígitos) por FPE, y dígito de control
/// ponderado 3-7-1 DERIVADO de la carga útil enmascarada.
///
/// CLABEs cuyo control no valida, o cuyo banco no está en el catálogo, se desvían a tokenización
/// con forma de 18 dígitos, sin recomputar control (partición válido/inválido, §1.3).
/// </summary>
public sealed class ClabeMaskingProvider : IMaskingProvider
{
    public const string FormatId = "CLABE";
    private static readonly DeterministicTokenProvider Token = new();

    private static readonly IReadOnlyDictionary<string, int> BankIndex = BuildBankIndex();

    public MaskingMethod Method => MaskingMethod.CompositeFormat;

    public bool Supports(ValueDomainDescriptor domain) =>
        domain.Kind == ValueDomainKind.Composite && domain.CompositeFormatId == FormatId;

    public string Mask(string canonicalValue, in MaskingContext context)
    {
        if (canonicalValue.Length != 18
            || !canonicalValue.All(char.IsAsciiDigit)
            || !BankIndex.TryGetValue(canonicalValue[..3], out var bankPosition)
            || !CheckDigits.CheckDigits.IsValidClabe(canonicalValue))
        {
            return Token.Mask(canonicalValue, context);
        }

        var body = canonicalValue.Substring(3, 14); // plaza(3) + cuenta(11)
        var tweak = context.Tweak.Span;

        // Banco: permutación de catálogo con la subclave de permutación y tweak de subcampo.
        var bankPermutation = DeterministicPermutation.Build(
            MexicanReferenceData.BankCodes.Count,
            context.Key.Material.Subkey(SubkeyPurpose.Permutation),
            SubfieldTweak.Derive(tweak, "clabe.bank"));
        var maskedBank = MexicanReferenceData.BankCodes[bankPermutation.MapForward(bankPosition)];

        // Plaza + cuenta: FPE numérico de 14 dígitos (10¹⁴ ≥ 10⁶).
        var bodyDomain = new NumericStringDomain(14);
        var maskedBody = DomainFpe.Mask(bodyDomain, body, context.Key.Material.Ff1, SubfieldTweak.Derive(tweak, "clabe.body"));

        var payload = maskedBank + maskedBody;
        var check = CheckDigits.CheckDigits.Clabe(payload);
        return payload + check;
    }

    private static Dictionary<string, int> BuildBankIndex()
    {
        var map = new Dictionary<string, int>(MexicanReferenceData.BankCodes.Count);
        for (var i = 0; i < MexicanReferenceData.BankCodes.Count; i++)
        {
            map[MexicanReferenceData.BankCodes[i]] = i;
        }

        return map;
    }

    public MaskingCapabilities DescribeCapabilities() => new()
    {
        Method = Method,
        SupportedKinds = new[] { ValueDomainKind.Composite },
        MinimumDomainSize = 1,
        IsInjective = true
    };
}
