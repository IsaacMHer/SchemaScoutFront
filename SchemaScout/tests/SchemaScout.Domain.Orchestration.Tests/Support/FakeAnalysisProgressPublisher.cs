using System.Collections.Concurrent;

namespace SchemaScout.Domain.Orchestration.Tests.Support;

internal sealed class FakeAnalysisProgressPublisher : IAnalysisProgressPublisher
{
    public ConcurrentQueue<AnalysisJobProgressUpdate> Updates { get; } = [];

    public Task PublishAsync(AnalysisJobProgressUpdate update, CancellationToken cancellationToken = default)
    {
        Updates.Enqueue(update);
        return Task.CompletedTask;
    }
}
