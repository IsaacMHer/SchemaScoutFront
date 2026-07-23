namespace SchemaScout.Domain.MaskingExecution.Tests.Support;

/// <summary>Reloj determinista para pruebas: avanza solo cuando el test lo pide.</summary>
internal sealed class TestTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
