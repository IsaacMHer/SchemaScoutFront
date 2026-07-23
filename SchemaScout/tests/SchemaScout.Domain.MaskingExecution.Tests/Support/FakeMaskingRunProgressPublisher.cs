using SchemaScout.Domain.Masking.Execution;

namespace SchemaScout.Domain.MaskingExecution.Tests.Support;

internal sealed class FakeMaskingRunProgressPublisher : IMaskingRunProgressPublisher
{
    public List<MaskingRunStatusUpdate> Updates { get; } = [];

    public Task PublishAsync(MaskingRunStatusUpdate update, CancellationToken cancellationToken = default)
    {
        Updates.Add(update);
        return Task.CompletedTask;
    }
}
