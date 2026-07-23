using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.DataSources;

/// <summary>Ciclo de vida de una fuente registrada (§4.1 arquitectura).</summary>
public enum DataSourceStatus
{
    Registered,
    Verified,
    Retired
}

/// <summary>Ubicación de red y base de una fuente. Nunca contiene credenciales.</summary>
public sealed record ConnectionDescriptor(string Host, int Port, string DatabaseName);

/// <summary>
/// Referencia opaca al secreto de conexión: el payload ya cifrado en reposo (Data Protection
/// API en el adaptador de infraestructura). El dominio nunca ve una cadena de conexión en claro.
/// </summary>
public sealed record SecretReference(string Protected);

/// <summary>
/// Agregado raíz de una fuente de datos del cliente (§4.1 arquitectura). Su ciclo de vida
/// (registrar, verificar, rotar, retirar) es independiente de los snapshots, que la referencian
/// por <see cref="Id"/>. Invariante central: solo pasa a <see cref="DataSourceStatus.Verified"/>
/// después de que <c>ISchemaIntrospector.ProbeAsync</c> confirmó una sesión de solo lectura;
/// nada se captura contra una fuente no verificada.
/// </summary>
public sealed class DataSource
{
    private DataSource(
        Guid id,
        string name,
        DatabaseEngine engine,
        ConnectionDescriptor connection,
        SecretReference secret,
        DataSourceStatus status,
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
    public DataSourceStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? VerifiedAt { get; private set; }

    /// <summary>Registra una fuente nueva. Arranca en <see cref="DataSourceStatus.Registered"/>: sin verificar, sin capturas posibles todavía.</summary>
    public static DataSource Register(
        Guid id,
        string name,
        DatabaseEngine engine,
        ConnectionDescriptor connection,
        SecretReference secret,
        DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(secret);

        return new DataSource(id, name, engine, connection, secret, DataSourceStatus.Registered, createdAt, null);
    }

    /// <summary>
    /// Marca la fuente como verificada. Precondición externa al tipo (igual que
    /// <c>RelationshipHypothesis.Confirm</c> con la revisión humana): el llamador solo invoca
    /// esto tras un <c>ProbeAsync</c> exitoso, que ya lanzó <c>ReadOnlyGuaranteeViolationException</c>
    /// si la garantía de solo lectura no se sostenía.
    /// </summary>
    /// <exception cref="DomainConflictException">La fuente está retirada.</exception>
    public void MarkVerified(DateTimeOffset verifiedAt)
    {
        RequireNotRetired();
        Status = DataSourceStatus.Verified;
        VerifiedAt = verifiedAt;
    }

    /// <summary>
    /// Rota el secreto de conexión (credencial nueva). Vuelve a <see cref="DataSourceStatus.Registered"/>:
    /// una credencial nueva no verificada no debe usarse para capturar hasta reprobarla.
    /// </summary>
    /// <exception cref="DomainConflictException">La fuente está retirada.</exception>
    public void RotateSecret(SecretReference newSecret)
    {
        ArgumentNullException.ThrowIfNull(newSecret);
        RequireNotRetired();
        Secret = newSecret;
        Status = DataSourceStatus.Registered;
        VerifiedAt = null;
    }

    /// <summary>Retira la fuente. Terminal: una fuente retirada no vuelve a registrarse ni verificarse.</summary>
    /// <exception cref="DomainConflictException">La fuente ya está retirada.</exception>
    public void Retire()
    {
        RequireNotRetired();
        Status = DataSourceStatus.Retired;
    }

    private void RequireNotRetired()
    {
        if (Status == DataSourceStatus.Retired)
        {
            throw new DomainConflictException($"La fuente {Id} está retirada: no admite más transiciones.");
        }
    }
}
