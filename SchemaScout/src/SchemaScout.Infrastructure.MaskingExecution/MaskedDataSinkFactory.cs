using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.MaskingExecution.Dialects;

namespace SchemaScout.Infrastructure.MaskingExecution;

/// <summary>Resuelve el <see cref="IMaskedDataSink"/> por modo (ADR-014 §A). Export queda diferido post-MVP (el contrato ya lo admite, la implementación no).</summary>
public sealed class MaskedDataSinkFactory(
    IMaskedTargetSecretStore targetSecrets, ISecretStore sourceSecrets, IEnumerable<IMaskingDialect> dialects) : IMaskedDataSinkFactory
{
    public async Task<IMaskedDataSink> CreateAsync(
        MaskedSinkKind kind, MaskedTargetRef target, IReadOnlyDictionary<string, string> options,
        CancellationToken cancellationToken = default)
    {
        switch (kind)
        {
            case MaskedSinkKind.DirectUpdate:
            {
                var dialect = ResolveDialect(target.Engine);
                var resolved = await targetSecrets.ResolveAsync(target, cancellationToken).ConfigureAwait(false);
                return new DirectUpdateMaskedDataSink(dialect, resolved.ConnectionString, sourceSecrets, dialects);
            }

            case MaskedSinkKind.SqlScript:
            {
                if (!options.TryGetValue(SqlScriptMaskedDataSink.OutputPathOptionKey, out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
                {
                    throw new InvalidOperationException(
                        $"El modo SqlScript exige la opción '{SqlScriptMaskedDataSink.OutputPathOptionKey}' con la ruta del script a generar.");
                }

                return new SqlScriptMaskedDataSink(target.Engine, outputPath);
            }

            case MaskedSinkKind.Export:
                throw new NotSupportedException("El modo Export se difiere post-MVP (ADR-014 §A): el contrato ya lo admite, la implementación no.");

            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    private IMaskingDialect ResolveDialect(SchemaScout.Domain.TypeSystem.DatabaseEngine engine) =>
        dialects.FirstOrDefault(d => d.Engine == engine)
            ?? throw new NotSupportedException($"No hay IMaskingDialect registrado para {engine}.");
}
