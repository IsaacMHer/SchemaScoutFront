using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Orchestration.Tests.Support;

/// <summary>
/// Cada llamada a <see cref="CaptureSnapshotAsync"/> desencola el siguiente comportamiento de
/// <see cref="Behaviors"/> (permite simular "falla transitoria, luego éxito"); si la cola se vacía,
/// repite el último. Reporta un tick de progreso antes de resolver, para ejercer
/// <see cref="LatestValueProgressPump{T}"/> igual que lo haría un introspector real.
/// </summary>
internal sealed class FakeSchemaIntrospector(DatabaseEngine engine) : ISchemaIntrospector
{
    private readonly Queue<Func<CancellationToken, Task<SchemaSnapshot>>> _behaviors = [];
    private Func<CancellationToken, Task<SchemaSnapshot>>? _lastBehavior;

    public int CallCount { get; private set; }

    public DatabaseEngine Engine { get; } = engine;

    public void Enqueue(Func<CancellationToken, Task<SchemaSnapshot>> behavior) => _behaviors.Enqueue(behavior);

    public void EnqueueSuccess(SchemaSnapshot snapshot) => Enqueue(_ => Task.FromResult(snapshot));

    public void EnqueueFailure(Exception exception) => Enqueue(_ => Task.FromException<SchemaSnapshot>(exception));

    public Task<EngineCapabilities> ProbeAsync(DataSourceRef dataSource, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public async Task<SchemaSnapshot> CaptureSnapshotAsync(
        DataSourceRef dataSource,
        IntrospectionOptions options,
        IProgress<IntrospectionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        progress?.Report(new IntrospectionProgress("tablas", 1, 1));

        var behavior = _behaviors.Count > 0 ? _behaviors.Dequeue() : _lastBehavior
            ?? throw new InvalidOperationException("FakeSchemaIntrospector sin comportamientos encolados.");
        _lastBehavior = behavior;

        return await behavior(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Resuelve siempre al único introspector fake configurado.</summary>
internal sealed class FakeSchemaIntrospectorResolver(FakeSchemaIntrospector introspector) : ISchemaIntrospectorResolver
{
    public ISchemaIntrospector Resolve(DatabaseEngine engine) => introspector;
}
