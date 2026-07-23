using SchemaScout.Domain.Model;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Puerto de introspección de esquemas. Una implementación por motor. Todas DEBEN abrir la
/// sesión en modo de solo lectura y no ejecutar jamás una sentencia que no sea consulta de
/// metadatos o estadísticas (ADR-006). El adaptador resuelve credenciales a partir del
/// DataSourceRef vía ISecretStore: ninguna cadena de conexión cruza este contrato.
/// </summary>
public interface ISchemaIntrospector
{
    DatabaseEngine Engine { get; }

    /// <summary>
    /// Verifica conectividad y garantías de solo lectura, y devuelve las capacidades del motor
    /// en vocabulario de dominio. No captura esquema.
    /// </summary>
    /// <exception cref="ReadOnlyGuaranteeViolationException">
    /// La credencial tiene permisos de escritura o la sesión no pudo fijarse como de solo lectura.
    /// </exception>
    Task<EngineCapabilities> ProbeAsync(
        DataSourceRef dataSource,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Captura la fotografía del esquema. Los catálogos esenciales (tablas y columnas) son
    /// obligatorios: si no se pueden leer, el método lanza. Los catálogos de enriquecimiento
    /// (índices, FKs, estadísticas de filas, comentarios) degradan con gracia y su ausencia se
    /// reporta en <see cref="SchemaSnapshot.Gaps"/>; el snapshot resultante es consistente,
    /// solo menos rico.
    /// </summary>
    /// <exception cref="CatalogUnavailableException">Un catálogo esencial no es legible.</exception>
    /// <exception cref="SnapshotConsistencyException">La lectura del catálogo fue incoherente.</exception>
    Task<SchemaSnapshot> CaptureSnapshotAsync(
        DataSourceRef dataSource,
        IntrospectionOptions options,
        IProgress<IntrospectionProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Referencia a una fuente registrada. El adaptador resuelve el secreto por su id.</summary>
public sealed record DataSourceRef(Guid Id, DatabaseEngine Engine);

public sealed record IntrospectionOptions
{
    /// <summary>Esquemas a incluir; vacío significa todos los de usuario (los del sistema se excluyen siempre).</summary>
    public IReadOnlyList<string> IncludedSchemas { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> ExcludedSchemas { get; init; } = Array.Empty<string>();

    public bool IncludeViews { get; init; } = true;

    /// <summary>Lee estimaciones de filas del catálogo. Nunca ejecuta COUNT(*) (riesgo R4).</summary>
    public bool CollectRowCountEstimates { get; init; } = true;

    public bool CollectComments { get; init; } = true;

    /// <summary>Timeout por consulta de catálogo.</summary>
    public TimeSpan QueryTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public static IntrospectionOptions Default { get; } = new();
}

public sealed record IntrospectionProgress(string Stage, int Completed, int Total);

/// <summary>Capacidades del motor en vocabulario de dominio, nunca en términos de un motor concreto.</summary>
public sealed record EngineCapabilities(
    string EngineVersionDescription,
    bool CanSampleWithoutFullScan,
    bool ExposesCatalogCardinality,
    bool ExposesStableObjectIds,
    ReadOnlyGuaranteeLevel ReadOnlyGuarantee);

/// <summary>Fuerza con la que se puede sostener la garantía de solo lectura en este motor.</summary>
public enum ReadOnlyGuaranteeLevel
{
    /// <summary>La sesión se fijó como de solo lectura y la credencial carece de permisos de escritura.</summary>
    SessionEnforced,

    /// <summary>La credencial carece de permisos de escritura, pero la sesión no se puede fijar desde SQL.</summary>
    PrivilegeVerified
}

public sealed class ReadOnlyGuaranteeViolationException(string message) : Exception(message);

/// <summary>Un catálogo esencial (tablas o columnas) no es legible con esta credencial.</summary>
public sealed class CatalogUnavailableException(string catalog, string reason)
    : Exception($"No se pudo leer el catálogo esencial '{catalog}': {reason}")
{
    public string Catalog { get; } = catalog;
}
