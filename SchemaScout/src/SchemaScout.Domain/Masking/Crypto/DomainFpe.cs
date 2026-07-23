namespace SchemaScout.Domain.Masking.Crypto;

/// <summary>
/// Compone rank/unrank (aritmética exacta) con <see cref="IntegerFpe"/> (FF1 radix 2 +
/// cycle-walking) para enmascarar cualquier <see cref="IFiniteDomain"/> preservando el dominio
/// EXACTO: la salida siempre es un miembro válido del mismo dominio. Es biyectiva y determinista.
/// </summary>
public static class DomainFpe
{
    public static string Mask(IFiniteDomain domain, string canonicalValue, Ff1Cipher cipher, ReadOnlySpan<byte> tweak)
    {
        var index = domain.Rank(canonicalValue);
        var enciphered = IntegerFpe.Encrypt(cipher, domain.Size, index, tweak);
        return domain.Unrank(enciphered);
    }
}
