using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>
/// Método, dominio de salida, reglas de canonicalización y referencia de clave EFECTIVOS de una
/// <see cref="MaskingRule"/> dentro de un run — hereda de su <see cref="IdentityDomain"/> o, si es
/// standalone, se resuelve por su cuenta. <c>RequiresUnprovisionedKey</c> es <c>true</c> cuando la
/// regla es standalone con un método que necesita una clave determinista, y el modelo actual de
/// <c>MaskingPolicy</c> no provisiona claves para reglas standalone (solo para
/// <see cref="IdentityDomain"/>); en ese caso <c>KeyReference</c> es <c>null</c> y la regla SIEMPRE
/// es un issue Blocking de preflight (ver <see cref="MaskingRuleResolver"/>).
/// </summary>
public sealed record ResolvedMaskingRule(
    MaskingRule Rule,
    MaskingMethod Method,
    ValueDomainDescriptor OutputDomain,
    CanonicalizationRules Canonicalization,
    IdentityDomain? IdentityDomain,
    KeyReference? KeyReference,
    bool RequiresUnprovisionedKey);

/// <summary>
/// Resuelve una <see cref="MaskingRule"/> a su método/dominio/clave efectivos (ADR-014 §C/§D).
///
/// LIMITACIÓN CONOCIDA, documentada aquí a propósito: el modelo actual de <c>MaskingPolicy</c> solo
/// provisiona una clave (fila <c>crypto_key</c>) para <see cref="IdentityDomain"/> — nunca para una
/// <see cref="MaskingRule"/> standalone (<c>PolicyRepository.InsertIdentityDomainAsync</c>, en
/// Infrastructure.Persistence, es el ÚNICO sitio que envuelve una clave nueva). Pero
/// <c>BoundedPerturbation</c>, <c>DateShift</c> y <c>CompositeFormat</c> — que sí necesitan una clave
/// determinista — están EXCLUIDOS de los métodos permitidos de <see cref="IdentityDomain"/> y por
/// tanto solo pueden declararse standalone. El resultado neto: hoy no existe una ruta para
/// provisionar su clave. En vez de inventar plumbing
/// criptográfico no revisado dentro del motor de ejecución (capa equivocada: <c>IWrappedKeyStore</c>/
/// <c>IMasterKeyProvider</c> son de infraestructura, el dominio no debe tocarlos), este resolver
/// marca la regla como <see cref="ResolvedMaskingRule.RequiresUnprovisionedKey"/> y el preflight la
/// bloquea con un mensaje explícito. Arreglarlo de raíz es una decisión de diseño aparte sobre
/// <c>MaskingPolicy</c> (p. ej. admitir estos métodos como <see cref="IdentityDomain"/> de una sola
/// columna, o darle a <c>MaskingRule.Standalone</c> su propio key slot) — no algo para improvisar aquí.
///
/// <c>Redact</c> y <c>Passthrough</c> no necesitan clave real: ningún proveedor de esos métodos toca
/// <c>MaskingContext.Key</c>, así que se resuelven con un dominio de salida trivial y sin referencia
/// de clave.
/// </summary>
public static class MaskingRuleResolver
{
    private static readonly ValueDomainDescriptor PlaceholderDomain = new() { Kind = ValueDomainKind.FreeText };

    public static ResolvedMaskingRule Resolve(MaskingRule rule, MaskingPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(policy);

        if (rule.IdentityDomainId is { } domainId)
        {
            var domain = policy.IdentityDomains.FirstOrDefault(d => d.Id == domainId)
                ?? throw new InvalidOperationException(
                    $"La regla {rule.SchemaName}.{rule.TableName}.{rule.ColumnName} referencia un IdentityDomain inexistente en la política {policy.Id}.");

            return new ResolvedMaskingRule(
                rule, domain.Method, domain.Format, domain.Canonicalization, domain, domain.KeyReference, RequiresUnprovisionedKey: false);
        }

        var method = rule.Method
            ?? throw new InvalidOperationException($"La regla standalone {rule.SchemaName}.{rule.TableName}.{rule.ColumnName} no tiene método.");

        if (method is MaskingMethod.Redact or MaskingMethod.Passthrough)
        {
            return new ResolvedMaskingRule(rule, method, PlaceholderDomain, CanonicalizationRules.None, null, null, RequiresUnprovisionedKey: false);
        }

        // Cualquier otro método standalone necesita determinismo con clave: ver limitación en el
        // comentario de tipo. Se conserva PlaceholderDomain (no se intenta derivar un dominio real:
        // la regla nunca llegará a enmascararse) para que el preflight pueda seguir describiendo el
        // método sin arriesgar otra excepción antes de reportar el issue.
        return new ResolvedMaskingRule(rule, method, PlaceholderDomain, CanonicalizationRules.None, null, null, RequiresUnprovisionedKey: true);
    }
}
