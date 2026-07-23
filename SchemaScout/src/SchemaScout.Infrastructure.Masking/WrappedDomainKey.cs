namespace SchemaScout.Infrastructure.Masking;

/// <summary>
/// Clave de dominio de 256 bits ALEATORIA, envuelta con AES-GCM bajo la master (§5.1). Es lo que
/// se persiste en la tabla <c>crypto_key</c>. Nunca contiene la clave en claro: solo el
/// criptograma, el nonce de 96 bits, el tag de 128 bits y un key-check-value (KCV) para detectar
/// una master incorrecta en milisegundos (ADR-008). El campo <see cref="IsDestroyed"/> soporta
/// el crypto-shredding (§5.4): una clave destruida no se puede resolver jamás.
/// </summary>
public sealed record WrappedDomainKey
{
    public required Guid IdentityDomainId { get; init; }

    public required int KeyVersion { get; init; }

    /// <summary>Identificador NO secreto de la clave, para trazas de auditoría.</summary>
    public required Guid KeyId { get; init; }

    /// <summary>Nonce AES-GCM de 96 bits (12 bytes), aleatorio por envoltura.</summary>
    public required byte[] Nonce { get; init; }

    /// <summary>Criptograma de la clave de dominio (32 bytes).</summary>
    public required byte[] Ciphertext { get; init; }

    /// <summary>Tag de autenticación de 128 bits (16 bytes).</summary>
    public required byte[] Tag { get; init; }

    /// <summary>Key-check-value truncado (3 bytes) de la clave de dominio en claro.</summary>
    public required byte[] KeyCheckValue { get; init; }

    /// <summary>Crypto-shredding (§5.4): la clave se marca destruida y ya no se resuelve.</summary>
    public bool IsDestroyed { get; init; }
}
