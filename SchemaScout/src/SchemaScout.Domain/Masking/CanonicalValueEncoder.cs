using System.Globalization;
using System.Numerics;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Masking;

public enum CanonicalizationFailure
{
    /// <summary>El valor crudo no se interpreta como el tipo declarado (fecha corrupta en VARCHAR).</summary>
    Unparseable,

    /// <summary>Se interpreta pero queda fuera del dominio declarado (valor no listado en un ENUM).</summary>
    OutOfDeclaredDomain
}

/// <summary>Resultado de canonicalizar. Sin excepciones en el hot path: el dato legacy sucio es el caso normal.</summary>
public readonly record struct CanonicalizationResult
{
    private CanonicalizationResult(bool success, string? canonical, CanonicalizationFailure? failure)
    {
        Success = success;
        Canonical = canonical;
        Failure = failure;
    }

    public bool Success { get; }
    public string? Canonical { get; }
    public CanonicalizationFailure? Failure { get; }

    public static CanonicalizationResult Ok(string canonical)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        return new CanonicalizationResult(true, canonical, null);
    }

    public static CanonicalizationResult Fail(CanonicalizationFailure failure) => new(false, null, failure);
}

/// <summary>
/// Servicio de dominio PURO (§4.6 arquitectura): valor crudo ↔ representación canónica. Es la
/// mitad del contrato de determinismo (R2/R11) junto con los <see cref="IMaskingProvider"/>: mismo
/// valor lógico en representaciones heterogéneas → mismo canónico → misma máscara. Dos entradas, dos
/// responsabilidades: el <see cref="TypeDescriptor"/> de la columna gobierna el PARSEO (MONEY con
/// símbolo, fixed_scale, literal de ENUM, collation, unsigned) y las <see cref="CanonicalizationRules"/>
/// persistidas del dominio gobiernan la NORMALIZACIÓN semántica (trim, case folding, forma numérica).
/// El encoder APLICA reglas decididas al activar la política; no decide nada. NULL nunca entra aquí
/// (se preserva aguas arriba, §6.3).
/// </summary>
public sealed class CanonicalValueEncoder
{
    /// <summary>
    /// Valor crudo del driver → canónico listo para <see cref="IMaskingProvider.Mask"/>. Formas por
    /// familia: enteros/decimales sin separadores ni símbolo y sin ceros a la izquierda, respetando
    /// escala fija; texto con trim/case-fold según reglas; fechas 'yyyy-MM-dd'; booleanos '0'/'1';
    /// ENUM por literal de miembro (no su índice); UUID forma 'd' minúscula; binario hex minúscula.
    /// </summary>
    public CanonicalizationResult ToCanonical(object rawValue, TypeDescriptor columnType, CanonicalizationRules rules)
    {
        ArgumentNullException.ThrowIfNull(rawValue);
        ArgumentNullException.ThrowIfNull(columnType);
        ArgumentNullException.ThrowIfNull(rules);

        string? canonical;
        try
        {
            canonical = columnType.CanonicalType switch
            {
                CanonicalDataType.Integer => CanonicalizeInteger(rawValue),
                CanonicalDataType.Decimal => CanonicalizeDecimal(rawValue, columnType.Facets.FixedScale),
                CanonicalDataType.Float => CanonicalizeFloat(rawValue),
                CanonicalDataType.Boolean => CanonicalizeBoolean(rawValue),
                CanonicalDataType.Text => CanonicalizeText(rawValue),
                CanonicalDataType.Binary => CanonicalizeBinary(rawValue),
                CanonicalDataType.Uuid => CanonicalizeUuid(rawValue),
                CanonicalDataType.Date => CanonicalizeDate(rawValue),
                CanonicalDataType.Time => CanonicalizeTime(rawValue),
                CanonicalDataType.DateTime => CanonicalizeDateTime(rawValue),
                CanonicalDataType.DateTimeOffset => CanonicalizeDateTimeOffset(rawValue),
                CanonicalDataType.Enumeration or CanonicalDataType.Set => CanonicalizeEnum(rawValue, columnType),
                _ => throw new NotSupportedException(
                    $"CanonicalValueEncoder no canonicaliza '{columnType.CanonicalType}' directamente: la columna necesita una regla explícita (Redact/DeterministicToken) que nunca debería llegar al encoder con este tipo.")
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException or ArgumentException)
        {
            return CanonicalizationResult.Fail(CanonicalizationFailure.Unparseable);
        }

        if (canonical is null)
        {
            return CanonicalizationResult.Fail(CanonicalizationFailure.OutOfDeclaredDomain);
        }

        return CanonicalizationResult.Ok(ApplyRules(canonical, columnType.CanonicalType, rules));
    }

    /// <summary>
    /// Canónico enmascarado → valor tipado asignable a la columna destino (cadena numérica →
    /// entero, ISO → <see cref="DateOnly"/>, literal de ENUM, redondeo a <c>fixed_scale</c>). Por
    /// construcción no falla: el <c>OutputDomain</c> se derivó de las facetas de la propia columna y
    /// <c>Supports()</c> lo validó al activar la política.
    /// CONSECUENCIA DOCUMENTADA (§D): la vuelta escribe la FORMA CANÓNICA, no la representación
    /// original ('0042' enmascara y vuelve como '7301'): se preserva la igualdad, no el formato
    /// incidental del origen (R2).
    /// </summary>
    /// <exception cref="FormatNotMaskableException">Defensa de invariante; no debe ocurrir en un run cuya política pasó Supports() y dry-run.</exception>
    public object FromCanonical(string maskedCanonical, TypeDescriptor columnType)
    {
        ArgumentNullException.ThrowIfNull(maskedCanonical);
        ArgumentNullException.ThrowIfNull(columnType);

        try
        {
            return columnType.CanonicalType switch
            {
                CanonicalDataType.Integer => FromCanonicalInteger(maskedCanonical),
                CanonicalDataType.Decimal => FromCanonicalDecimal(maskedCanonical, columnType.Facets.FixedScale),
                CanonicalDataType.Float => double.Parse(maskedCanonical, CultureInfo.InvariantCulture),
                CanonicalDataType.Boolean => maskedCanonical == "1",
                CanonicalDataType.Text => maskedCanonical,
                CanonicalDataType.Binary => Convert.FromHexString(maskedCanonical),
                CanonicalDataType.Uuid => Guid.Parse(maskedCanonical),
                CanonicalDataType.Date => DateOnly.ParseExact(maskedCanonical, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                CanonicalDataType.Time => TimeOnly.Parse(maskedCanonical, CultureInfo.InvariantCulture),
                CanonicalDataType.DateTime => DateTime.Parse(maskedCanonical, CultureInfo.InvariantCulture, DateTimeStyles.None),
                CanonicalDataType.DateTimeOffset => DateTimeOffset.Parse(maskedCanonical, CultureInfo.InvariantCulture, DateTimeStyles.None),
                CanonicalDataType.Enumeration or CanonicalDataType.Set => maskedCanonical,
                _ => throw new FormatNotMaskableException(
                    $"No hay conversión de vuelta para '{columnType.CanonicalType}'.")
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new FormatNotMaskableException(
                $"El valor canónico enmascarado no se pudo convertir de vuelta a '{columnType.CanonicalType}'.");
        }
    }

    private static string ApplyRules(string canonical, CanonicalDataType type, CanonicalizationRules rules)
    {
        var value = canonical;

        if (rules.Trim)
        {
            value = value.Trim();
        }

        if (rules.CaseFold)
        {
            value = value.ToUpperInvariant();
        }

        // La normalización numérica de columnas de TEXTO (INT vs VARCHAR con ceros a la izquierda,
        // §8 architecture.md) solo se intenta cuando el valor, tras trim/case-fold, sigue pareciendo
        // un número: un nombre o dirección con dígitos no se reinterpreta como cantidad.
        if (rules.NumericNormalization && type == CanonicalDataType.Text
            && BigInteger.TryParse(value, NumberStyles.Integer | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var asInteger))
        {
            value = asInteger.ToString(CultureInfo.InvariantCulture);
        }

        return value;
    }

    private static string CanonicalizeInteger(object raw)
    {
        var text = ToInvariantString(raw);
        if (!BigInteger.TryParse(
                text, NumberStyles.Integer | NumberStyles.AllowThousands | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var value))
        {
            throw new FormatException($"'{text}' no es un entero válido.");
        }

        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static object FromCanonicalInteger(string canonical)
    {
        var value = BigInteger.Parse(canonical, CultureInfo.InvariantCulture);
        if (value >= long.MinValue && value <= long.MaxValue)
        {
            return (long)value;
        }

        // Enteros que exceden Int64 (numeric(38,0) sin escala, poco frecuentes): se conservan como
        // texto — el driver de destino debe mapear la columna a un tipo que acepte texto/decimal.
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static string CanonicalizeDecimal(object raw, int? fixedScale)
    {
        var text = ToInvariantString(raw).Replace("$", string.Empty, StringComparison.Ordinal).Replace(",", string.Empty, StringComparison.Ordinal);
        if (!decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            throw new FormatException($"'{text}' no es un decimal válido.");
        }

        if (fixedScale is { } scale)
        {
            return Math.Round(value, scale, MidpointRounding.AwayFromZero).ToString("F" + scale, CultureInfo.InvariantCulture);
        }

        // Trolley de normalización de escala del BCL: dividir por 1 con la máxima precisión de
        // decimal reduce el resultado a su escala mínima (elimina ceros finales incidentales:
        // 10.50m y 10.5m producen la misma cadena canónica).
        var normalized = value / 1.000000000000000000000000000m;
        return normalized.ToString(CultureInfo.InvariantCulture);
    }

    private static object FromCanonicalDecimal(string canonical, int? fixedScale)
    {
        var value = decimal.Parse(canonical, CultureInfo.InvariantCulture);
        return fixedScale is { } scale ? Math.Round(value, scale, MidpointRounding.AwayFromZero) : value;
    }

    private static string CanonicalizeFloat(object raw) =>
        double.Parse(ToInvariantString(raw), NumberStyles.Float, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);

    private static string CanonicalizeBoolean(object raw) => raw switch
    {
        bool b => b ? "1" : "0",
        string s when bool.TryParse(s, out var parsed) => parsed ? "1" : "0",
        string s when s.Trim() is "1" or "0" => s.Trim(),
        sbyte or byte or short or ushort or int or uint or long or ulong =>
            Convert.ToInt64(raw, CultureInfo.InvariantCulture) != 0 ? "1" : "0",
        _ => throw new FormatException($"'{raw}' no es un booleano reconocible.")
    };

    private static string CanonicalizeText(object raw) => raw as string ?? ToInvariantString(raw);

    private static string CanonicalizeBinary(object raw) => raw switch
    {
        byte[] bytes => Convert.ToHexString(bytes).ToLowerInvariant(),
        string s => Convert.ToHexString(Convert.FromHexString(StripHexPrefix(s))).ToLowerInvariant(),
        _ => throw new FormatException("El valor binario no es un byte[] ni una cadena hexadecimal.")
    };

    private static string StripHexPrefix(string s) => s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s[2..] : s;

    private static string CanonicalizeUuid(object raw) => raw switch
    {
        Guid g => g.ToString("d"),
        string s => Guid.Parse(s).ToString("d"),
        _ => throw new FormatException("El valor no es un UUID reconocible.")
    };

    private static string CanonicalizeDate(object raw) => raw switch
    {
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime dt => DateOnly.FromDateTime(dt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        string s => DateOnly.Parse(s, CultureInfo.InvariantCulture).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => throw new FormatException("El valor no es una fecha reconocible.")
    };

    private static string CanonicalizeTime(object raw) => raw switch
    {
        TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        TimeSpan ts => TimeOnly.FromTimeSpan(ts).ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        string s => TimeOnly.Parse(s, CultureInfo.InvariantCulture).ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        _ => throw new FormatException("El valor no es una hora reconocible.")
    };

    private static string CanonicalizeDateTime(object raw) => raw switch
    {
        DateTime dt => dt.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        string s => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.None).ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        _ => throw new FormatException("El valor no es una fecha/hora reconocible.")
    };

    private static string CanonicalizeDateTimeOffset(object raw) => raw switch
    {
        DateTimeOffset dto => dto.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        string s => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.None).ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        _ => throw new FormatException("El valor no es una fecha/hora con offset reconocible.")
    };

    /// <summary>Devuelve null (→ <see cref="CanonicalizationFailure.OutOfDeclaredDomain"/>) si el literal no pertenece a los miembros declarados del tipo.</summary>
    private static string? CanonicalizeEnum(object raw, TypeDescriptor columnType)
    {
        var literal = raw as string ?? ToInvariantString(raw);
        var members = columnType.Facets.EnumMembers;
        return members.Count == 0 || members.Contains(literal, StringComparer.Ordinal) ? literal : null;
    }

    private static string ToInvariantString(object raw) =>
        Convert.ToString(raw, CultureInfo.InvariantCulture)
            ?? throw new FormatException("El valor no se pudo convertir a texto.");
}
