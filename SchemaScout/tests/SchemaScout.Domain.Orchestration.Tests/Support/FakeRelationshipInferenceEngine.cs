using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Orchestration.Tests.Support;

/// <summary>Misma idea que <see cref="FakeSchemaIntrospector"/> para la fase de inferencia.</summary>
internal sealed class FakeRelationshipInferenceEngine : IRelationshipInferenceEngine
{
    private readonly Queue<Func<CancellationToken, Task<InferenceRun>>> _behaviors = [];
    private Func<CancellationToken, Task<InferenceRun>>? _lastBehavior;

    public int CallCount { get; private set; }

    public void Enqueue(Func<CancellationToken, Task<InferenceRun>> behavior) => _behaviors.Enqueue(behavior);

    public void EnqueueSuccess(InferenceRun run) => Enqueue(_ => Task.FromResult(run));

    public void EnqueueFailure(Exception exception) => Enqueue(_ => Task.FromException<InferenceRun>(exception));

    public async Task<InferenceRun> InferAsync(
        SchemaSnapshot snapshot,
        InferenceOptions options,
        IProgress<InferenceProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        progress?.Report(new InferenceProgress(InferenceProgress.StageScoring, 1, 1));

        var behavior = _behaviors.Count > 0 ? _behaviors.Dequeue() : _lastBehavior
            ?? throw new InvalidOperationException("FakeRelationshipInferenceEngine sin comportamientos encolados.");
        _lastBehavior = behavior;

        return await behavior(cancellationToken).ConfigureAwait(false);
    }

    public Task<RelationshipHypothesis> ReevaluateAsync(
        RelationshipHypothesis hypothesis, SchemaSnapshot snapshot, SamplingBudget budget, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
