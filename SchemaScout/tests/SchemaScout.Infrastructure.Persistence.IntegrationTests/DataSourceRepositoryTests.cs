using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

public sealed class DataSourceRepositoryTests(PersistenceFixture fixture) : IClassFixture<PersistenceFixture>
{
    [SkippableFact]
    public async Task Register_verify_rotate_retire_round_trips()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var id = Guid.NewGuid();
        var connection = new ConnectionDescriptor("legacy-erp.internal", 5432, "erp");
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "s3cr3t")));
        var source = DataSource.Register(id, $"erp-{id:N}", DatabaseEngine.PostgreSql, connection, secret, DateTimeOffset.UtcNow);

        await fixture.DataSources.AddAsync(source);

        var reloaded = await fixture.DataSources.GetAsync(id);
        Assert.NotNull(reloaded);
        Assert.Equal(DataSourceStatus.Registered, reloaded!.Status);
        Assert.Equal(connection.Host, reloaded.Connection.Host);

        reloaded.MarkVerified(DateTimeOffset.UtcNow);
        await fixture.DataSources.SaveAsync(reloaded);
        var verified = await fixture.DataSources.GetAsync(id);
        Assert.Equal(DataSourceStatus.Verified, verified!.Status);
        Assert.NotNull(verified.VerifiedAt);

        var rotatedSecret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "n3wp4ss")));
        verified.RotateSecret(rotatedSecret);
        await fixture.DataSources.SaveAsync(verified);
        var afterRotation = await fixture.DataSources.GetAsync(id);
        Assert.Equal(DataSourceStatus.Registered, afterRotation!.Status);
        Assert.Null(afterRotation.VerifiedAt);

        afterRotation.Retire();
        await fixture.DataSources.SaveAsync(afterRotation);
        var retired = await fixture.DataSources.GetAsync(id);
        Assert.Equal(DataSourceStatus.Retired, retired!.Status);
    }

    [SkippableFact]
    public async Task The_secret_is_never_stored_in_plaintext()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        const string plainPassword = "correct-horse-battery-staple";
        var id = Guid.NewGuid();
        var connection = new ConnectionDescriptor("legacy-erp.internal", 5432, "erp");
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", plainPassword)));
        var source = DataSource.Register(id, $"erp-{id:N}", DatabaseEngine.PostgreSql, connection, secret, DateTimeOffset.UtcNow);

        await fixture.DataSources.AddAsync(source);
        var reloaded = await fixture.DataSources.GetAsync(id);

        Assert.DoesNotContain(plainPassword, reloaded!.Secret.Protected, StringComparison.Ordinal);

        var resolved = await fixture.SecretStore.ResolveAsync(new SchemaScout.Domain.Ports.DataSourceRef(id, DatabaseEngine.PostgreSql));
        Assert.Contains(plainPassword, resolved.ConnectionString, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task AddAsync_rejects_a_duplicate_name()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var name = $"dup-{Guid.NewGuid():N}";
        var connection = new ConnectionDescriptor("host", 5432, "db");
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("u", "p")));

        await fixture.DataSources.AddAsync(
            DataSource.Register(Guid.NewGuid(), name, DatabaseEngine.PostgreSql, connection, secret, DateTimeOffset.UtcNow));

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.DataSources.AddAsync(
            DataSource.Register(Guid.NewGuid(), name, DatabaseEngine.PostgreSql, connection, secret, DateTimeOffset.UtcNow)));
    }
}
