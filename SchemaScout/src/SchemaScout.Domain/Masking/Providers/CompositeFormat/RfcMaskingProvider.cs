using System.Globalization;
using SchemaScout.Domain.Masking.CheckDigits;
using SchemaScout.Domain.Masking.Crypto;

namespace SchemaScout.Domain.Masking.Providers.CompositeFormat;

/// <summary>
/// Enmascara un RFC (persona física de 13 o moral de 12) por subcampos + verificador
/// recalculado (§2.3, §4): 4/3 letras iniciales, fecha (FPE sobre fechas válidas), homoclave de
/// 2 alfanuméricos, y verificador módulo 11 DERIVADO de la carga útil ya enmascarada. La salida
/// es un RFC sintácticamente válido y con verificador correcto (§1.2).
///
/// Entradas cuyo verificador no valida (legacy sucio) NO entran al pipeline: se desvían a
/// tokenización con la misma forma, SIN recomputar verificador, preservando la partición
/// válido/inválido (§1.3).
/// </summary>
public sealed class RfcMaskingProvider : IMaskingProvider
{
    public const string FormatId = "RFC";
    private static readonly DeterministicTokenProvider Token = new();
    private static readonly DateOnly MinDate = new(1900, 1, 1);

    public MaskingMethod Method => MaskingMethod.CompositeFormat;

    public bool Supports(ValueDomainDescriptor domain) =>
        domain.Kind == ValueDomainKind.Composite && domain.CompositeFormatId == FormatId;

    public string Mask(string canonicalValue, in MaskingContext context)
    {
        if (canonicalValue.Length is not (12 or 13))
        {
            return Token.Mask(canonicalValue, context);
        }

        var isFisica = canonicalValue.Length == 13;
        var letterCount = isFisica ? 4 : 3;
        var letters = canonicalValue[..letterCount];
        var date = canonicalValue.Substring(letterCount, 6);
        var homoclave = canonicalValue.Substring(letterCount + 6, 2);

        var maxDate = DateOnly.FromDateTime(DateTime.UtcNow);
        var dateDomain = new ValidDateDomain(MinDate, maxDate);

        // Validación estructural + verificador. Si algo no cuadra, se preserva como inválido.
        if (!AllIn(letters, MexicanReferenceData.RfcNameLetters)
            || !AllIn(homoclave, MexicanReferenceData.RfcHomoclave)
            || !TryParseDate(dateDomain, date)
            || !CheckDigits.CheckDigits.IsValidRfc(canonicalValue))
        {
            return Token.Mask(canonicalValue, context);
        }

        var cipher = context.Key.Material.Ff1;
        var tweak = context.Tweak.Span;

        var letterDomain = new FixedAlphabetDomain(MexicanReferenceData.RfcNameLetters, letterCount);
        var homoDomain = new FixedAlphabetDomain(MexicanReferenceData.RfcHomoclave, 2);

        var maskedLetters = DomainFpe.Mask(letterDomain, letters, cipher, SubfieldTweak.Derive(tweak, "rfc.letters"));
        var maskedDate = DomainFpe.Mask(dateDomain, date, cipher, SubfieldTweak.Derive(tweak, "rfc.fecha"));
        var maskedHomo = DomainFpe.Mask(homoDomain, homoclave, cipher, SubfieldTweak.Derive(tweak, "rfc.homoclave"));

        var payload = maskedLetters + maskedDate + maskedHomo;
        var check = CheckDigits.CheckDigits.Rfc(payload);
        return payload + check;
    }

    private static bool AllIn(string value, string alphabet) => value.All(alphabet.Contains);

    private static bool TryParseDate(ValidDateDomain domain, string yyMMdd)
    {
        try
        {
            domain.Parse(yyMMdd);
            return true;
        }
        catch (FormatNotMaskableException)
        {
            return false;
        }
    }

    public MaskingCapabilities DescribeCapabilities() => new()
    {
        Method = Method,
        SupportedKinds = new[] { ValueDomainKind.Composite },
        MinimumDomainSize = 1,
        IsInjective = true
    };
}
