using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

public sealed class PolicyRepositoryTests(PersistenceFixture fixture) : IClassFixture<PersistenceFixture>
{
    [SkippableFact]
    public async Task AddAsync_mints_a_crypto_key_per_identity_domain_and_round_trips_rules()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = await RegisterDataSourceAsync();
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), dataSourceId, "default", 1, DateTimeOffset.UtcNow);

        var domain = policy.AddIdentityDomain(
            Guid.NewGuid(), "customer-id", MaskingMethod.FpeNumeric, ValueDomainDescriptor.Numeric(10), CanonicalizationRules.None);

        policy.AddRule(MaskingRule.ForIdentityDomain(Guid.NewGuid(), "public", "customers", "id", domain.Id));
        policy.AddRule(MaskingRule.ForIdentityDomain(Guid.NewGuid(), "public", "orders", "customer_id", domain.Id));
        policy.AddRule(MaskingRule.Standalone(Guid.NewGuid(), "public", "customers", "notes", MaskingMethod.Redact));

        await fixture.Policies.AddAsync(policy);

        var wrapped = fixture.KeyStore.Find(domain.KeyReference);
        Assert.NotNull(wrapped);
        Assert.False(wrapped!.IsDestroyed);

        var reloaded = await fixture.Policies.GetAsync(policy.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(MaskingPolicyStatus.Draft, reloaded!.Status);
        var reloadedDomain = Assert.Single(reloaded.IdentityDomains);
        Assert.Equal("customer-id", reloadedDomain.Name);
        Assert.Equal(MaskingMethod.FpeNumeric, reloadedDomain.Method);
        Assert.Equal(3, reloaded.Rules.Count);
        Assert.Equal(2, reloaded.Rules.Count(r => r.IdentityDomainId == domain.Id));
        var standalone = reloaded.Rules.Single(r => r.IsStandalone);
        Assert.Equal(MaskingMethod.Redact, standalone.Method);
    }

    [SkippableFact]
    public async Task SaveAsync_after_Activate_updates_status_and_FindActiveAsync_locates_it()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = await RegisterDataSourceAsync();
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), dataSourceId, "activation-test", 1, DateTimeOffset.UtcNow);
        policy.AddIdentityDomain(
            Guid.NewGuid(), "order-ref", MaskingMethod.DeterministicToken, ValueDomainDescriptor.Numeric(8), CanonicalizationRules.None);

        await fixture.Policies.AddAsync(policy);

        policy.Activate();
        await fixture.Policies.SaveAsync(policy);

        var active = await fixture.Policies.FindActiveAsync(dataSourceId, "activation-test");
        Assert.NotNull(active);
        Assert.Equal(MaskingPolicyStatus.Active, active!.Status);
        Assert.Single(active.IdentityDomains);
    }

    [SkippableFact]
    public async Task Destroying_a_domain_key_marks_it_unresolvable()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = await RegisterDataSourceAsync();
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), dataSourceId, "shred-test", 1, DateTimeOffset.UtcNow);
        var domain = policy.AddIdentityDomain(
            Guid.NewGuid(), "curp", MaskingMethod.DomainPermutation, ValueDomainDescriptor.FixedAlphabetDomain("ABCDEFGHIJKLMNOPQRSTUVWXYZ", 18),
            CanonicalizationRules.None);

        await fixture.Policies.AddAsync(policy);
        await fixture.KeyStore.DestroyAsync(domain.KeyReference);

        var wrapped = fixture.KeyStore.Find(domain.KeyReference);
        Assert.NotNull(wrapped);
        Assert.True(wrapped!.IsDestroyed);
    }

    private async Task<Guid> RegisterDataSourceAsync()
    {
        var id = Guid.NewGuid();
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "s3cr3t")));
        await fixture.DataSources.AddAsync(DataSource.Register(
            id, $"policy-src-{id:N}", DatabaseEngine.PostgreSql,
            new ConnectionDescriptor("legacy-erp.internal", 5432, "erp"), secret, DateTimeOffset.UtcNow));
        return id;
    }
}
