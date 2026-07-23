using SchemaScout.Domain.Masking;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Puerto de persistencia del agregado <see cref="MaskingPolicy"/> (§4.4, §6 arquitectura).
/// Por CQRS-lite (ADR-010) este es un puerto de escritura: se usa para editar una política
/// (agregar dominios/reglas, activar, reemplazar), no para explorarla — eso va por un read
/// model aparte. <see cref="SaveAsync"/> solo recibe el agregado de dominio: la generación y
/// envoltura de claves para los <see cref="IdentityDomain"/> nuevos es responsabilidad del
/// adaptador de infraestructura (vía <c>IWrappedKeyStore</c>/<c>DomainKeyWrapper</c>, en
/// <c>Infrastructure.Masking</c>), nunca de este contrato de dominio.
/// </summary>
public interface IPolicyRepository
{
    Task<Guid> AddAsync(MaskingPolicy policy, CancellationToken cancellationToken = default);

    /// <summary>
    /// Persiste el estado actual de una política ya existente: nuevos <see cref="IdentityDomain"/>
    /// reciben una clave de dominio nueva; los ya persistidos no se tocan (ninguna llamada rota
    /// una clave existente de forma implícita, ADR-002).
    /// </summary>
    Task SaveAsync(MaskingPolicy policy, CancellationToken cancellationToken = default);

    Task<MaskingPolicy?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>La versión Activa vigente para una fuente y nombre de política, si existe.</summary>
    Task<MaskingPolicy?> FindActiveAsync(Guid dataSourceId, string name, CancellationToken cancellationToken = default);
}
