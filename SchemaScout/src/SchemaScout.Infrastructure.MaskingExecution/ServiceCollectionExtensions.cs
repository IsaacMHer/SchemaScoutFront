using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.MaskingExecution.Dialects;

namespace SchemaScout.Infrastructure.MaskingExecution;

/// <summary>
/// Composición del adaptador de ejecución de masking (ADR-014) para el contenedor de DI del host.
/// El llamador debe registrar por su cuenta: <see cref="IMaskingRunStore"/>,
/// <see cref="IMaskedTargetRepository"/>, <see cref="IMaskedTargetSecretStore"/>,
/// <see cref="ISecretStore"/>, <see cref="IPolicyRepository"/>, <see cref="ISnapshotRepository"/>,
/// <see cref="IDataSourceRepository"/> (Infrastructure.Persistence); <c>MaskingProviderCatalog</c> +
/// los <c>IMaskingProvider</c> concretos, <c>CanonicalValueEncoder</c>, <see cref="IKeyVaultFactory"/>
/// (Infrastructure.Masking); <c>IFailureClassifier</c> (Infrastructure.Orchestration);
/// <see cref="IMaskingRunProgressPublisher"/> (el host, vía SignalR).
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSchemaScoutMaskingExecution(
        this IServiceCollection services, MaskingWorkerOptions? workerOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton<IMaskingDialect, MySqlMaskingDialect>();
        services.AddSingleton<IMaskingDialect, SqlServerMaskingDialect>();
        services.AddSingleton<IMaskingDialect, PostgreSqlMaskingDialect>();

        services.AddSingleton<ITableDataReaderFactory, AdoTableDataReaderFactory>();
        services.AddSingleton<IMaskedDataSinkFactory, MaskedDataSinkFactory>();

        services.AddSingleton<IMaskingRunQueue, ChannelMaskingRunQueue>();
        services.AddSingleton<IMaskingRunCancellationSignal, InProcessMaskingRunCancellationRegistry>();

        services.AddSingleton<IMaskingRunSubmissionService, MaskingRunSubmissionService>();
        services.AddSingleton<IMaskingRunRunner, MaskingRunEngine>();

        services.AddSingleton(workerOptions ?? new MaskingWorkerOptions());
        services.AddHostedService<MaskingRunWorker>();

        return services;
    }
}
