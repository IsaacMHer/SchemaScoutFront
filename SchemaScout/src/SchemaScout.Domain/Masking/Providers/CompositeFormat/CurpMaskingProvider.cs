using SchemaScout.Domain.Masking.Crypto;

namespace SchemaScout.Domain.Masking.Providers.CompositeFormat;

/// <summary>
/// Enmascara una CURP (18 caracteres) por subcampos con alfabetos por posición + verificador
/// recalculado (§2.3, §4):
/// <list type="bullet">
///   <item>Posiciones 1–4: letras con restricción por posición (pos. 2 ∈ vocales), FPE de radix
///     mixto.</item>
///   <item>Fecha (5–10): FPE sobre fechas válidas PRESERVANDO EL SIGLO, porque la posición 17
///     depende del siglo (dígito antes de 2000, letra después). Preservar siglo filtra una
///     cohorte de edad gruesa; se documenta (§6.3).</item>
///   <item>Sexo (11): Passthrough. El dominio de 2 elementos hace degenerada la permutación con
///     clave; nunca se pretende que esté "cifrado" (§2.3).</item>
///   <item>Estado (12–13): DomainPermutation sobre el catálogo de 32 entidades + NE.</item>
///   <item>Consonantes internas (14–16): FPE sobre alfabeto de consonantes.</item>
///   <item>Posición 17: FPE sobre su dominio (dígitos o letras según siglo, intacto).</item>
///   <item>Posición 18: verificador recalculado.</item>
/// </list>
/// CURPs cuyo verificador no valida se desvían a tokenización preservando la forma (§1.3).
/// </summary>
public sealed class CurpMaskingProvider : IMaskingProvider
{
    public const string FormatId = "CURP";
    private static readonly DeterministicTokenProvider Token = new();

    private static readonly IReadOnlyDictionary<string, int> StateIndex = BuildStateIndex();

    public MaskingMethod Method => MaskingMethod.CompositeFormat;

    public bool Supports(ValueDomainDescriptor domain) =>
        domain.Kind == ValueDomainKind.Composite && domain.CompositeFormatId == FormatId;

    public string Mask(string canonicalValue, in MaskingContext context)
    {
        if (!IsWellFormed(canonicalValue, out var dateDomain, out var homonymyAlphabet)
            || !CheckDigits.CheckDigits.IsValidCurp(canonicalValue))
        {
            return Token.Mask(canonicalValue, context);
        }

        var cipher = context.Key.Material.Ff1;
        var tweak = context.Tweak.Span;

        var letters = canonicalValue[..4];
        var date = canonicalValue.Substring(4, 6);
        var sex = canonicalValue.Substring(10, 1);
        var state = canonicalValue.Substring(11, 2);
        var consonants = canonicalValue.Substring(13, 3);
        var homonymy = canonicalValue.Substring(16, 1);

        var letterDomain = new PerPositionAlphabetDomain(new[]
        {
            MexicanReferenceData.CurpLetters,
            MexicanReferenceData.Vowels,
            MexicanReferenceData.CurpLetters,
            MexicanReferenceData.CurpLetters
        });
        var consonantDomain = new PerPositionAlphabetDomain(new[]
        {
            MexicanReferenceData.Consonants,
            MexicanReferenceData.Consonants,
            MexicanReferenceData.Consonants
        });
        var homonymyDomain = new FixedAlphabetDomain(homonymyAlphabet, 1);

        var maskedLetters = DomainFpe.Mask(letterDomain, letters, cipher, SubfieldTweak.Derive(tweak, "curp.letras"));
        var maskedDate = DomainFpe.Mask(dateDomain, date, cipher, SubfieldTweak.Derive(tweak, "curp.fecha"));
        // Sexo: passthrough documentado (cuasi-identificador preservado).
        var maskedSex = sex;
        var maskedState = MaskState(state, context);
        var maskedConsonants = DomainFpe.Mask(consonantDomain, consonants, cipher, SubfieldTweak.Derive(tweak, "curp.consonantes"));
        var maskedHomonymy = DomainFpe.Mask(homonymyDomain, homonymy, cipher, SubfieldTweak.Derive(tweak, "curp.homonimia"));

        var payload = maskedLetters + maskedDate + maskedSex + maskedState + maskedConsonants + maskedHomonymy;
        var check = CheckDigits.CheckDigits.Curp(payload);
        return payload + check;
    }

    private static string MaskState(string state, in MaskingContext context)
    {
        var permutation = DeterministicPermutation.Build(
            MexicanReferenceData.CurpStates.Count,
            context.Key.Material.Subkey(SubkeyPurpose.Permutation),
            SubfieldTweak.Derive(context.Tweak.Span, "curp.estado"));
        return MexicanReferenceData.CurpStates[permutation.MapForward(StateIndex[state])];
    }

    /// <summary>
    /// Valida la estructura y calcula, del carácter de homonimia, el siglo (dígito ⇒ 1900–1999,
    /// letra ⇒ 2000–hoy) que fija el dominio de fecha y el alfabeto de la posición 17.
    /// </summary>
    private static bool IsWellFormed(string curp, out ValidDateDomain dateDomain, out string homonymyAlphabet)
    {
        dateDomain = null!;
        homonymyAlphabet = string.Empty;

        if (curp.Length != 18)
        {
            return false;
        }

        var letters = curp[..4];
        var date = curp.Substring(4, 6);
        var sex = curp[10];
        var state = curp.Substring(11, 2);
        var consonants = curp.Substring(13, 3);
        var homonymy = curp[16];

        if (!MexicanReferenceData.CurpLetters.Contains(letters[0])
            || !MexicanReferenceData.Vowels.Contains(letters[1])
            || !MexicanReferenceData.CurpLetters.Contains(letters[2])
            || !MexicanReferenceData.CurpLetters.Contains(letters[3])
            || (sex != 'H' && sex != 'M')
            || !StateIndex.ContainsKey(state)
            || !consonants.All(MexicanReferenceData.Consonants.Contains))
        {
            return false;
        }

        // El siglo lo determina la clase del carácter de homonimia (§2.3).
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (char.IsDigit(homonymy))
        {
            dateDomain = new ValidDateDomain(new DateOnly(1900, 1, 1), new DateOnly(1999, 12, 31));
            homonymyAlphabet = MexicanReferenceData.Digits;
        }
        else if (MexicanReferenceData.HomonymyLetters.Contains(homonymy))
        {
            dateDomain = new ValidDateDomain(new DateOnly(2000, 1, 1), today);
            homonymyAlphabet = MexicanReferenceData.HomonymyLetters;
        }
        else
        {
            return false;
        }

        try
        {
            dateDomain.Parse(date);
            return true;
        }
        catch (FormatNotMaskableException)
        {
            return false;
        }
    }

    private static Dictionary<string, int> BuildStateIndex()
    {
        var map = new Dictionary<string, int>(MexicanReferenceData.CurpStates.Count);
        for (var i = 0; i < MexicanReferenceData.CurpStates.Count; i++)
        {
            map[MexicanReferenceData.CurpStates[i]] = i;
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
