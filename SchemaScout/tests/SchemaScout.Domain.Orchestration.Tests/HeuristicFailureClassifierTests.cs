using System.Net.Sockets;
using SchemaScout.Domain.Ports;
using Xunit;

namespace SchemaScout.Domain.Orchestration.Tests;

public sealed class HeuristicFailureClassifierTests
{
    private readonly HeuristicFailureClassifier _classifier = new();

    [Theory]
    [InlineData(typeof(TimeoutException))]
    [InlineData(typeof(IOException))]
    public void Bcl_network_style_exceptions_are_transient(Type exceptionType)
    {
        var exception = (Exception)Activator.CreateInstance(exceptionType, "fallo de red")!;
        Assert.Equal(FailureKind.Transient, _classifier.Classify(exception));
    }

    [Fact]
    public void Socket_exceptions_are_transient()
    {
        var exception = new SocketException((int)SocketError.TimedOut);
        Assert.Equal(FailureKind.Transient, _classifier.Classify(exception));
    }

    [Fact]
    public void Read_only_guarantee_violations_are_never_retried()
    {
        var exception = new ReadOnlyGuaranteeViolationException("la credencial tiene permisos de escritura");
        Assert.Equal(FailureKind.Permission, _classifier.Classify(exception));
    }

    [Fact]
    public void Unauthorized_access_is_a_permission_failure()
    {
        Assert.Equal(FailureKind.Permission, _classifier.Classify(new UnauthorizedAccessException()));
    }

    [Fact]
    public void Catalog_unavailable_is_treated_conservatively_as_permission()
    {
        var exception = new CatalogUnavailableException("tables", "insufficient privilege");
        Assert.Equal(FailureKind.Permission, _classifier.Classify(exception));
    }

    [Fact]
    public void Anything_unrecognized_is_permanent_not_retried()
    {
        Assert.Equal(FailureKind.Permanent, _classifier.Classify(new InvalidOperationException("bug")));
    }
}
