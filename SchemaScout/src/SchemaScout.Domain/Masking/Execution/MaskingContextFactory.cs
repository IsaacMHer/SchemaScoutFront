using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>
/// Construye el <see cref="MaskingContext"/> efectivo para una regla ya resuelta (ADR-014 §C/§D):
/// sin clave para Redact/Passthrough (<see cref="ResolvedMaskingRule.RequiresUnprovisionedKey"/> ya
/// descartó standalone con métodos que sí la necesitan), o handle+tweak derivado del dominio de
/// identidad en cualquier otro caso. Único lugar donde esto se arma: un run real
/// (<c>MaskingRunEngine</c>) y el preview de políticas (WebApi) DEBEN producir el mismo resultado
/// para el mismo valor canónico — reusar esta función es lo que lo garantiza, no una promesa.
/// </summary>
public static class MaskingContextFactory
{
    public static MaskingContext Build(KeyReference? keyReference, ValueDomainDescriptor outputDomain, IKeyVault keyVault)
    {
        if (keyReference is not { } keyRef)
        {
            return new MaskingContext(default, ReadOnlyMemory<byte>.Empty, outputDomain, 1);
        }

        var handle = keyVault.Resolve(keyRef);
        var tweak = DomainTweak.Build(keyRef.IdentityDomainId, keyRef.KeyVersion);
        return new MaskingContext(handle, tweak, outputDomain, keyRef.KeyVersion);
    }
}
