using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SchemaScout.Domain.Orchestration;

namespace SchemaScout.Infrastructure.Orchestration;

/// <summary>Composición del adaptador de orquestación (ADR-013) para el contenedor de DI del host.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra la cola en proceso, el registro de cancelación, el clasificador de fallos
    /// consciente de los tres drivers, el orquestador de dominio y <see cref="AnalysisJobWorker"/>
    /// como <see cref="IHostedService"/>. El llamador debe registrar por su cuenta
    /// <see cref="IAnalysisJobRepository"/> (Infrastructure.Persistence), <c>ISchemaIntrospectorResolver</c>
    /// más los puertos que <see cref="FullAnalysisOrchestrator"/> necesita (Infrastructure.Introspection /
    /// Infrastructure.Persistence) y <see cref="IAnalysisProgressPublisher"/> (el host, vía SignalR).
    /// </summary>
    public static IServiceCollection AddSchemaScoutOrchestration(
        this IServiceCollection services, AnalysisWorkerOptions? workerOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IAnalysisJobQueue, ChannelAnalysisJobQueue>();
        services.AddSingleton<IAnalysisJobCancellationSignal, InProcessAnalysisJobCancellationRegistry>();
        services.AddSingleton<IFailureClassifier>(_ => new VendorAwareFailureClassifier(new HeuristicFailureClassifier()));

        services.AddSingleton<IAnalysisJobSubmissionService, AnalysisJobSubmissionService>();
        services.AddSingleton<IFullAnalysisRunner, FullAnalysisOrchestrator>();

        services.AddSingleton(workerOptions ?? new AnalysisWorkerOptions());
        services.AddHostedService<AnalysisJobWorker>();

        return services;
    }
}
