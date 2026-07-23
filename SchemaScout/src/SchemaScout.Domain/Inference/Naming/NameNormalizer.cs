using System.Globalization;
using System.Text;

namespace SchemaScout.Domain.Inference.Naming;

/// <summary>
/// Configuración de normalización específica del engagement (§1.5, §7): el diccionario de
/// abreviaturas es dato, no código, porque es mantenimiento eterno y específico del cliente.
/// </summary>
public sealed record NamingConfiguration
{
    /// <summary>Prefijos de convención de clave a strippear (id, cve, cod, fk, ...).</summary>
    public IReadOnlyList<string> KeyPrefixes { get; init; } =
        ["id", "cve", "cod", "cd", "nu", "num", "fk", "tbl", "tb", "c", "n"];

    /// <summary>Sufijos de convención de clave (_id, _cve, _key).</summary>
    public IReadOnlyList<string> KeySuffixes { get; init; } = ["id", "cve", "key"];

    /// <summary>Diccionario bilingüe de abreviaturas → expansión canónica.</summary>
    public IReadOnlyDictionary<string, string> Abbreviations { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["cte"] = "cliente",
            ["cli"] = "cliente",
            ["prov"] = "proveedor",
            ["art"] = "articulo",
            ["fact"] = "factura",
            ["ped"] = "pedido",
            ["dir"] = "direccion",
            ["emp"] = "empleado",
            ["suc"] = "sucursal",
            ["prod"] = "producto",
            ["cat"] = "catalogo",
            ["usr"] = "usuario",
            ["mov"] = "movimiento"
        };

    /// <summary>
    /// Tokens genéricos (§1.5.6): una hija cuyo nombre normalizado queda solo en estos nunca
    /// recibe LLR de nombre positivo — "id" a secas se parece a todos los padres por igual.
    /// </summary>
    public IReadOnlySet<string> GenericTokens { get; init; } =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "codigo", "clave", "numero", "num", "status", "estado",
            "tipo", "fecha", "activo", "valor", "dato", "registro"
        };

    public static NamingConfiguration Default { get; } = new();
}

/// <summary>Resultado de normalizar un identificador: tokens canónicos + rasgos detectados.</summary>
public sealed record NormalizedName(
    IReadOnlyList<string> Tokens,
    bool HadKeyMarker)
{
    public bool IsGenericOnly(IReadOnlySet<string> generic) =>
        Tokens.Count > 0 && Tokens.All(generic.Contains);

    public string Display => Tokens.Count == 0 ? "∅" : string.Join(" ", Tokens);
}

/// <summary>
/// Pipeline de normalización léxica (§1.5): tokeniza convenciones de casing y dígitos, strippea
/// prefijos/sufijos de clave recordando el marcador, expande abreviaturas, singulariza es/en y
/// pliega acentos. La métrica va después, sobre estos tokens.
/// </summary>
public sealed class NameNormalizer(NamingConfiguration configuration)
{
    private readonly NamingConfiguration _config = configuration;

    public NameNormalizer() : this(NamingConfiguration.Default)
    {
    }

    public NamingConfiguration Configuration => _config;

    public NormalizedName Normalize(string identifier)
    {
        var rawTokens = Tokenize(identifier);
        var hadKeyMarker = false;

        // Strip de prefijos/sufijos de convención, recordando que hubo marcador de clave.
        if (rawTokens.Count > 1)
        {
            if (_config.KeyPrefixes.Contains(rawTokens[0], StringComparer.Ordinal))
            {
                hadKeyMarker = true;
                rawTokens.RemoveAt(0);
            }
        }

        if (rawTokens.Count > 1)
        {
            var last = rawTokens[^1];
            if (_config.KeySuffixes.Contains(last, StringComparer.Ordinal))
            {
                hadKeyMarker = true;
                rawTokens.RemoveAt(rawTokens.Count - 1);
            }
        }

        var canonical = new List<string>(rawTokens.Count);
        foreach (var token in rawTokens)
        {
            var expanded = _config.Abbreviations.TryGetValue(token, out var full) ? full : token;
            canonical.Add(Singularize(expanded));
        }

        return new NormalizedName(canonical, hadKeyMarker);
    }

    private List<string> Tokenize(string identifier)
    {
        var folded = FoldAccents(identifier);
        var tokens = new List<string>();
        var current = new StringBuilder();

        void Flush()
        {
            if (current.Length > 0)
            {
                tokens.Add(current.ToString().ToLowerInvariant());
                current.Clear();
            }
        }

        for (var i = 0; i < folded.Length; i++)
        {
            var c = folded[i];
            if (c is '_' or ' ' or '-' or '.')
            {
                Flush();
                continue;
            }

            if (!char.IsLetterOrDigit(c))
            {
                Flush();
                continue;
            }

            // Frontera camelCase / PascalCase: minúscula→mayúscula.
            if (current.Length > 0 && char.IsUpper(c) && !char.IsUpper(folded[i - 1]))
            {
                Flush();
            }

            // Frontera letra↔dígito.
            if (current.Length > 0 && char.IsDigit(c) != char.IsDigit(folded[i - 1]))
            {
                Flush();
            }

            current.Append(c);
        }

        Flush();
        return tokens;
    }

    private static string Singularize(string token)
    {
        if (token.Length <= 3)
        {
            return token;
        }

        // Inglés: addresses → address; cities → city (aprox.).
        if (token.EndsWith("ses", StringComparison.Ordinal) || token.EndsWith("xes", StringComparison.Ordinal))
        {
            return token[..^2];
        }

        if (token.EndsWith("ies", StringComparison.Ordinal))
        {
            return token[..^3] + "y";
        }

        // Español: "-es" es ambiguo. Singulares que terminan en consonante pluralizan con "-es"
        // (direcciones → direccion, proveedores → proveedor); los que terminan en "-e" solo añaden
        // "s" (clientes → cliente). Sin lexicón, discriminamos por la consonante previa a "es".
        if (token.EndsWith("es", StringComparison.Ordinal) && token.Length > 4)
        {
            var beforeEs = token[^3];
            return "nrldzj".Contains(beforeEs) ? token[..^2] : token[..^1];
        }

        if (token.EndsWith("s", StringComparison.Ordinal))
        {
            return token[..^1];
        }

        return token;
    }

    private static string FoldAccents(string input)
    {
        var decomposed = input.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}
