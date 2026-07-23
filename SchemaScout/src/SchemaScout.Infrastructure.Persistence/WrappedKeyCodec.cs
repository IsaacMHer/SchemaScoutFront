namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Codifica/decodifica <c>crypto_key.encrypted_key</c>: un único blob — Nonce(12) || Ciphertext(32)
/// || Tag(16), 60 bytes — porque la tabla no tiene columnas separadas como
/// <c>WrappedDomainKey</c>. Compartido por <see cref="PostgresWrappedKeyStore"/> (lecturas y
/// escrituras fuera de una transacción ajena) y <see cref="PolicyRepository"/> (que inserta la
/// fila <c>crypto_key</c> en su propia transacción, para que un fallo posterior al insertar
/// <c>identity_domain</c> revierta también la clave — <c>IWrappedKeyStore.StoreAsync</c> abre su
/// propia conexión y no podría participar en esa transacción).
/// </summary>
internal static class WrappedKeyCodec
{
    public const int NonceLength = 12;
    public const int CiphertextLength = 32;
    public const int TagLength = 16;

    public static byte[] Combine(byte[] nonce, byte[] ciphertext, byte[] tag)
    {
        var combined = new byte[nonce.Length + ciphertext.Length + tag.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, nonce.Length);
        Buffer.BlockCopy(ciphertext, 0, combined, nonce.Length, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, combined, nonce.Length + ciphertext.Length, tag.Length);
        return combined;
    }

    public static (byte[] Nonce, byte[] Ciphertext, byte[] Tag) Split(byte[] encryptedKey)
    {
        if (encryptedKey.Length != NonceLength + CiphertextLength + TagLength)
        {
            throw new InvalidOperationException(
                $"encrypted_key tiene {encryptedKey.Length} bytes; se esperaban " +
                $"{NonceLength + CiphertextLength + TagLength} (nonce+ciphertext+tag). ¿Clave destruida o corrupta?");
        }

        var nonce = encryptedKey[..NonceLength];
        var ciphertext = encryptedKey[NonceLength..(NonceLength + CiphertextLength)];
        var tag = encryptedKey[(NonceLength + CiphertextLength)..];
        return (nonce, ciphertext, tag);
    }
}
