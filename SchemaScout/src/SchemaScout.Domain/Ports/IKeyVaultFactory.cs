namespace SchemaScout.Domain.Ports;

/// <summary>
/// Crea un <see cref="IKeyVault"/> nuevo (ADR-014 §E). El vault cachea material de clave derivado y
/// lo destruye (<c>ZeroMemory</c>) al <c>Dispose</c> (§5.1 masking-engine.md), así que su ciclo de
/// vida debe ser exactamente el de un run — nunca compartido entre runs ni registrado como
/// singleton/scoped de larga vida en el contenedor de DI.
/// </summary>
public interface IKeyVaultFactory
{
    IKeyVault Create();
}
