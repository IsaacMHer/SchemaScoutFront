using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.MaskedTargets;

/// <summary>Ciclo de vida de un destino de masking registrado (ADR-014 §A).</summary>
public enum MaskedTargetStatus
{
    Registered,
    Verified,
    Retired
}

/// <summary>
/// Agregado raíz de un destino de escritura de un run de enmascaramiento (ADR-014 §A). Tipo
/// DISTINTO de <see cref="Domain.DataSources.DataSource"/> a propósito, con su propio ciclo de vida
/// y su propio puerto de credenciales (<c>IMaskedTargetSecretStore</c>): cruzar la conexión de la
/// fuente con la del destino es un error de compilación, la misma defensa que ADR-006 aplica entre
/// fuente y metadata store. Reutiliza las formas de <see cref="ConnectionDescriptor"/> y
/// <see cref="SecretReference"/> porque son value objects neutrales (host/puerto/base, referencia
/// opaca al secreto); no implica ningún acoplamiento con el agregado <c>DataSource</c>.
/// </summary>
public sealed class MaskedTarget
{
    private MaskedTarget(
        Guid id,
        string name,
        DatabaseEngine engine,
        ConnectionDescriptor connection,
        SecretReference secret,
        MaskedTargetStatus status,
        DateTimeOffset createdAt,
        DateTimeOffset? verifiedAt)
    {
        Id = id;
        Name = name;
        Engine = engine;
        Connection = connection;
        Secret = secret;
        Status = status;
        CreatedAt = createdAt;
        VerifiedAt = verifiedAt;
    }

    public Guid Id { get; }
    public string Name { get; }
    public DatabaseEngine Engine { get; }
    public ConnectionDescriptor Connection { get; }
    public SecretReference Secret { get; private set; }
    public MaskedTargetStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? VerifiedAt { get; private set; }

    /// <summary>Registra un destino nuevo. Arranca en <see cref="MaskedTargetStatus.Registered"/>: sin verificar, ningún run puede escribir en él todavía.</summary>
    public static MaskedTarget Register(
        Guid id, string name, DatabaseEngine engine, ConnectionDescriptor connection, SecretReference secret, DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(secret);

        return new MaskedTarget(id, name, engine, connection, secret, MaskedTargetStatus.Registered, createdAt, null);
    }

    /// <summary>
    /// Marca el destino como verificado. Precondición externa al tipo: el llamador solo invoca esto
    /// tras un <c>PreflightAsync</c> exitoso del sink (fingerprint distinto de la fuente, permisos de
    /// escritura confirmados) — nunca antes de esa prueba empírica (ADR-014 §A, mitigación 2).
    /// </summary>
    /// <exception cref="DomainConflictException">El destino está retirado.</exception>
    public void MarkVerified(DateTimeOffset verifiedAt)
    {
        RequireNotRetired();
        Status = MaskedTargetStatus.Verified;
        VerifiedAt = verifiedAt;
    }

    /// <exception cref="DomainConflictException">El destino está retirado.</exception>
    public void RotateSecret(SecretReference newSecret)
    {
        ArgumentNullException.ThrowIfNull(newSecret);
        RequireNotRetired();
        Secret = newSecret;
        Status = MaskedTargetStatus.Registered;
        VerifiedAt = null;
    }

    /// <exception cref="DomainConflictException">El destino ya está retirado.</exception>
    public void Retire()
    {
        RequireNotRetired();
        Status = MaskedTargetStatus.Retired;
    }

    private void RequireNotRetired()
    {
        if (Status == MaskedTargetStatus.Retired)
        {
            throw new DomainConflictException($"El destino {Id} está retirado: no admite más transiciones.");
        }
    }
}
