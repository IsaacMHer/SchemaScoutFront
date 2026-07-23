using SchemaScout.Domain.Masking.Crypto;

namespace SchemaScout.Domain.Masking;

/// <summary>
/// Referencia OPACA a la clave de un dominio de identidad, tal como viaja por el contrato de
/// dominio (§6.3, corrección 4d de la revisión v1). No transporta material de clave por su
/// superficie pública: solo un identificador para trazas. El material derivado va oculto en un
/// campo <c>internal</c> que solo los proveedores del propio ensamblado resuelven; ningún
/// contrato público, log o serialización lo alcanza.
/// </summary>
public readonly struct KeyHandle : IEquatable<KeyHandle>
{
    private readonly DomainKeyMaterial? _material;

    /// <summary>Construye un handle. Lo invoca el <c>IKeyVault</c> de infraestructura.</summary>
    /// <param name="keyId">Identificador no secreto de la clave (para trazas de auditoría).</param>
    /// <param name="material">Material derivado; nunca se expone públicamente.</param>
    public KeyHandle(Guid keyId, DomainKeyMaterial material)
    {
        KeyId = keyId;
        _material = material;
    }

    /// <summary>Identificador NO secreto de la clave. Seguro para logs de auditoría.</summary>
    public Guid KeyId { get; }

    internal DomainKeyMaterial Material =>
        _material ?? throw new KeyUnavailableException("El handle de clave no está resuelto.");

    /// <summary>Solo el identificador: nunca material de clave.</summary>
    public override string ToString() => $"KeyHandle({KeyId})";

    public bool Equals(KeyHandle other) => KeyId.Equals(other.KeyId) && ReferenceEquals(_material, other._material);

    public override bool Equals(object? obj) => obj is KeyHandle other && Equals(other);

    public override int GetHashCode() => KeyId.GetHashCode();

    public static bool operator ==(KeyHandle left, KeyHandle right) => left.Equals(right);

    public static bool operator !=(KeyHandle left, KeyHandle right) => !left.Equals(right);
}
