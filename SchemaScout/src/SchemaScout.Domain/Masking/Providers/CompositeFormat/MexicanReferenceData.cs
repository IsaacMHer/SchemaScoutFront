namespace SchemaScout.Domain.Masking.Providers.CompositeFormat;

/// <summary>
/// Alfabetos y catálogos de referencia para los identificadores mexicanos. Son constantes del
/// dominio (no configuración): parte del contrato de determinismo. Los catálogos se mantienen en
/// orden estable; reordenarlos cambiaría las permutaciones y, por tanto, las máscaras.
/// </summary>
internal static class MexicanReferenceData
{
    /// <summary>Letras admisibles en las iniciales del RFC (A–Z, Ñ, &amp;).</summary>
    public const string RfcNameLetters = "ABCDEFGHIJKLMNÑOPQRSTUVWXYZ&";

    /// <summary>Alfabeto de la homoclave del RFC (alfanumérico).</summary>
    public const string RfcHomoclave = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>Alfabeto de letras de la CURP (A–Z, Ñ).</summary>
    public const string CurpLetters = "ABCDEFGHIJKLMNÑOPQRSTUVWXYZ";

    public const string Vowels = "AEIOU";

    /// <summary>Consonantes internas de la CURP (incluye Ñ).</summary>
    public const string Consonants = "BCDFGHJKLMNÑPQRSTVWXYZ";

    public const string Digits = "0123456789";

    /// <summary>Alfabeto de la posición 17 de la CURP para nacidos a partir de 2000.</summary>
    public const string HomonymyLetters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>Códigos de entidad federativa de la CURP (32 + NE para nacidos en el extranjero).</summary>
    public static readonly IReadOnlyList<string> CurpStates = new[]
    {
        "AS", "BC", "BS", "CC", "CL", "CM", "CS", "CH", "DF", "DG",
        "GT", "GR", "HG", "JC", "MC", "MN", "MS", "NT", "NL", "OC",
        "PL", "QT", "QR", "SP", "SL", "SR", "TC", "TS", "TL", "VZ",
        "YN", "ZS", "NE"
    };

    /// <summary>Códigos de banco de 3 dígitos (subconjunto del catálogo Banxico), orden estable.</summary>
    public static readonly IReadOnlyList<string> BankCodes = new[]
    {
        "002", "006", "009", "012", "014", "019", "021", "030", "036", "042",
        "044", "058", "059", "062", "072", "127", "137", "138", "140", "147",
        "148", "150", "156", "166", "600", "601", "602", "605", "606", "608",
        "613", "614", "615", "616", "617", "618", "619", "620", "621", "630",
        "646", "652", "656", "659", "670"
    };

    private const string HashSalt = "SchemaScout/refdata/v1";

    /// <summary>Hash estable de un catálogo, para el <c>CatalogHash</c> del descriptor (§3.6).</summary>
    public static string HashCatalog(IReadOnlyList<string> members)
    {
        var joined = HashSalt + "|" + string.Join("|", members);
        var bytes = System.Text.Encoding.UTF8.GetBytes(joined);
        var hash = System.Security.Cryptography.SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
