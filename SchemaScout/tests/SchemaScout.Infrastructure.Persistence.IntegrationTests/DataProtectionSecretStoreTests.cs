using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

public sealed class DataProtectionSecretStoreTests(PersistenceFixture fixture) : IClassFixture<PersistenceFixture>
{
    [SkippableFact]
    public async Task ResolveAsync_builds_a_connection_string_from_the_protected_credential()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var id = Guid.NewGuid();
        var protectedSecret = fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "s3cr3t"));
        Assert.DoesNotContain("s3cr3t", protectedSecret, StringComparison.Ordinal);

        await fixture.DataSources.AddAsync(DataSource.Register(
            id, $"dp-src-{id:N}", DatabaseEngine.PostgreSql,
            new ConnectionDescriptor("legacy-erp.internal", 5432, "erp"), new SecretReference(protectedSecret), DateTimeOffset.UtcNow));

        var resolved = await fixture.SecretStore.ResolveAsync(new DataSourceRef(id, DatabaseEngine.PostgreSql));

        Assert.Equal(DatabaseEngine.PostgreSql, resolved.Engine);
        Assert.Contains("scout_ro", resolved.ConnectionString, StringComparison.Ordinal);
        Assert.Contains("s3cr3t", resolved.ConnectionString, StringComparison.Ordinal);
        Assert.Contains("legacy-erp.internal", resolved.ConnectionString, StringComparison.Ordinal);
    }

    [SkippableFact]
    public void An_unrelated_protector_cannot_unprotect_the_payload()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var protectedSecret = fixture.SecretStore.Protect(new DataSourceCredential("u", "p"));

        // Otro key ring y otro purpose: prueba que el payload no es una codificación reversible
        // por cualquiera (p.ej. Base64) sino que está ligado a la clave y el purpose del store.
        var otherKeyRing = Directory.CreateTempSubdirectory("schemascout-dp-other-");
        try
        {
            var otherProvider = DataProtectionProvider.Create(otherKeyRing);
            var otherProtector = otherProvider.CreateProtector("SomeOtherPurpose.v1");

            Assert.Throws<CryptographicException>(() => otherProtector.Unprotect(protectedSecret));
        }
        finally
        {
            otherKeyRing.Delete(recursive: true);
        }
    }
}
