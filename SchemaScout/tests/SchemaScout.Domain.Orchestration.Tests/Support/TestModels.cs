using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Orchestration.Tests.Support;

internal static class TestModels
{
    public static SchemaSnapshot EmptySnapshot(Guid dataSourceId, DateTimeOffset capturedAt) =>
        SchemaSnapshot.Create(dataSourceId, "test-engine-1.0", capturedAt, [], [], []);

    public static DataSource RegisteredDataSource(Guid id, DatabaseEngine engine, DateTimeOffset now) =>
        DataSource.Register(id, $"fuente-{id:N}", engine, new ConnectionDescriptor("localhost", 5432, "db"), new SecretReference("***"), now);

    public static InferenceRun EmptyRun(Guid id, Guid dataSourceId, DateTimeOffset startedAt, DateTimeOffset completedAt) =>
        new(id, dataSourceId, startedAt, completedAt, InferenceOptions.Default, [], [],
            new InferenceRunStats(0, 0, 0, 0, 0, 0, 0));

    /// <summary>Backoff casi instantáneo: los tests de reintento no deben tardar segundos reales.</summary>
    public static RetryPolicy FastRetry(int maxAttempts = 3) => new()
    {
        MaxAttempts = maxAttempts,
        InitialDelay = TimeSpan.FromMilliseconds(1),
        BackoffMultiplier = 1.0,
        MaxDelay = TimeSpan.FromMilliseconds(1)
    };
}
