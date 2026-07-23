using System.Text;

namespace SchemaScout.Domain.Masking;

/// <summary>
/// Construye el tweak público de un dominio de identidad (masking-engine.md §3.5):
/// <c>UTF8("SchemaScout/s{scheme_version}/dom/{identity_domain_uuid}")</c>. Separa dominios sin
/// gestionar clave adicional — es público, su secreto no aporta seguridad, su estabilidad sí aporta
/// corrección. El tweak efectivo queda implícitamente registrado vía <c>scheme_version</c> + UUID en
/// cada <see cref="Execution.MaskingRun"/>.
/// </summary>
public static class DomainTweak
{
    public static byte[] Build(Guid identityDomainId, int schemeVersion) =>
        Encoding.UTF8.GetBytes($"SchemaScout/s{schemeVersion}/dom/{identityDomainId:D}");
}
