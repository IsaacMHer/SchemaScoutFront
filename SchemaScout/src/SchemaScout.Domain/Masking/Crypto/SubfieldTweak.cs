using System.Text;

namespace SchemaScout.Domain.Masking.Crypto;

/// <summary>
/// Deriva el tweak de un subcampo a partir del tweak del dominio (§3.5):
/// <c>tweak_subcampo = tweak_dominio ∥ UTF8("/sub/{etiqueta}")</c>. Las permutaciones de los
/// subcampos de un CompositeFormat son independientes entre sí, pero cada una es consistente en
/// todas las columnas del dominio. La forma legible-auditable no cuesta nada: FF1 admite tweak
/// de longitud arbitraria.
/// </summary>
public static class SubfieldTweak
{
    public static byte[] Derive(ReadOnlySpan<byte> domainTweak, string label)
    {
        var suffix = Encoding.UTF8.GetBytes("/sub/" + label);
        var result = new byte[domainTweak.Length + suffix.Length];
        domainTweak.CopyTo(result);
        suffix.CopyTo(result.AsSpan(domainTweak.Length));
        return result;
    }
}
