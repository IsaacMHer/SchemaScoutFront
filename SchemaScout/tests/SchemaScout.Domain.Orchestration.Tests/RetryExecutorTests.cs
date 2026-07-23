using SchemaScout.Domain.Orchestration.Tests.Support;
using Xunit;

namespace SchemaScout.Domain.Orchestration.Tests;

public sealed class RetryExecutorTests
{
    [Fact]
    public async Task Retries_transient_failures_until_success_within_the_attempt_cap()
    {
        var executor = new RetryExecutor(new TestFailureClassifier());
        var calls = 0;

        var result = await executor.ExecuteAsync(
            (attempt, _) =>
            {
                calls++;
                return calls < 3 ? Task.FromException<int>(new TransientTestException("red caída")) : Task.FromResult(42);
            },
            TestModels.FastRetry(maxAttempts: 5),
            onRetry: null,
            CancellationToken.None);

        Assert.Equal(42, result);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Permission_failures_are_never_retried()
    {
        var executor = new RetryExecutor(new TestFailureClassifier());
        var calls = 0;

        await Assert.ThrowsAsync<PermissionTestException>(() => executor.ExecuteAsync<int>(
            (_, _) =>
            {
                calls++;
                return Task.FromException<int>(new PermissionTestException("sin privilegios"));
            },
            TestModels.FastRetry(maxAttempts: 5),
            onRetry: null,
            CancellationToken.None));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Unclassified_failures_are_never_retried_either()
    {
        var executor = new RetryExecutor(new TestFailureClassifier());
        var calls = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync<int>(
            (_, _) =>
            {
                calls++;
                return Task.FromException<int>(new InvalidOperationException("bug"));
            },
            TestModels.FastRetry(maxAttempts: 5),
            onRetry: null,
            CancellationToken.None));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Gives_up_after_the_attempt_cap_and_surfaces_the_last_transient_exception()
    {
        var executor = new RetryExecutor(new TestFailureClassifier());
        var calls = 0;

        await Assert.ThrowsAsync<TransientTestException>(() => executor.ExecuteAsync<int>(
            (_, _) =>
            {
                calls++;
                return Task.FromException<int>(new TransientTestException($"intento {calls}"));
            },
            TestModels.FastRetry(maxAttempts: 3),
            onRetry: null,
            CancellationToken.None));

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Real_cancellation_propagates_immediately_without_retrying()
    {
        var executor = new RetryExecutor(new TestFailureClassifier());
        using var cts = new CancellationTokenSource();
        var calls = 0;

        await Assert.ThrowsAsync<OperationCanceledException>(() => executor.ExecuteAsync<int>(
            (_, ct) =>
            {
                calls++;
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(0);
            },
            TestModels.FastRetry(maxAttempts: 5),
            onRetry: null,
            cts.Token));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task OnRetry_reports_the_attempt_that_failed_and_the_upcoming_delay()
    {
        var executor = new RetryExecutor(new TestFailureClassifier());
        var seen = new List<(int Attempt, TimeSpan Delay)>();
        var calls = 0;

        await executor.ExecuteAsync(
            (_, _) =>
            {
                calls++;
                return calls < 3 ? Task.FromException<int>(new TransientTestException("red caída")) : Task.FromResult(1);
            },
            TestModels.FastRetry(maxAttempts: 5),
            onRetry: (attempt, delay, _) =>
            {
                seen.Add((attempt, delay));
                return Task.CompletedTask;
            },
            CancellationToken.None);

        Assert.Equal([(1, TimeSpan.FromMilliseconds(1)), (2, TimeSpan.FromMilliseconds(1))], seen);
    }
}
