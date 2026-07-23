using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Masking.Providers;
using SchemaScout.Domain.MaskingExecution.Tests.Support;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using Xunit;

namespace SchemaScout.Domain.MaskingExecution.Tests;

/// <summary>Cobertura de las condiciones estáticas de ADR-014 §C, verificables sin tocar datos.</summary>
public sealed class ReferentialIntegrityPreflightTests
{
    private static readonly MaskingProviderCatalog Providers = new(
    [
        new RedactProvider(),
        new PassthroughProvider(),
        new DeterministicTokenProvider()
    ]);

    [Fact]
    public void Check_flags_asymmetric_fk_coverage_when_only_the_parent_is_masked()
    {
        var parent = TestFixtures.Table(
            "public", "customer", [TestFixtures.Column("id", 1, TestFixtures.IntegerType(nullable: false))],
            primaryKey: TestFixtures.PrimaryKey("id"));
        var child = TestFixtures.Table(
            "public", "order",
            [
                TestFixtures.Column("id", 1, TestFixtures.IntegerType(nullable: false)),
                TestFixtures.Column("customer_id", 2, TestFixtures.IntegerType())
            ],
            primaryKey: TestFixtures.PrimaryKey("id"));

        var fk = new DeclaredForeignKey
        {
            ConstraintName = "fk_order_customer",
            ChildTable = child.Name,
            ParentTable = parent.Name,
            Columns = [new ForeignKeyColumnPair(1, "customer_id", "id")]
        };

        var snapshot = TestFixtures.Snapshot([parent, child], [fk]);
        var (policy, _) = TestFixtures.ActivePolicyWithDomain(
            snapshot.DataSourceId, "public", "customer", "id", MaskingMethod.DeterministicToken,
            new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText });

        var issues = ReferentialIntegrityPreflight.Check(snapshot, policy, Providers);

        Assert.Contains(issues, i => i.Code == "asymmetric_fk_coverage" && i.Severity == PreflightSeverity.Blocking);
    }

    [Fact]
    public void Check_flags_fk_identity_domain_mismatch_when_both_sides_masked_with_different_domains()
    {
        var parent = TestFixtures.Table(
            "public", "customer", [TestFixtures.Column("id", 1, TestFixtures.IntegerType(nullable: false))],
            primaryKey: TestFixtures.PrimaryKey("id"));
        var child = TestFixtures.Table(
            "public", "order",
            [
                TestFixtures.Column("id", 1, TestFixtures.IntegerType(nullable: false)),
                TestFixtures.Column("customer_id", 2, TestFixtures.IntegerType())
            ],
            primaryKey: TestFixtures.PrimaryKey("id"));

        var fk = new DeclaredForeignKey
        {
            ConstraintName = "fk_order_customer",
            ChildTable = child.Name,
            ParentTable = parent.Name,
            Columns = [new ForeignKeyColumnPair(1, "customer_id", "id")]
        };

        var snapshot = TestFixtures.Snapshot([parent, child], [fk]);

        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), snapshot.DataSourceId, "p", 1, DateTimeOffset.UtcNow);
        var domainA = policy.AddIdentityDomain(
            Guid.NewGuid(), "domain-a", MaskingMethod.DeterministicToken,
            new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText }, CanonicalizationRules.None);
        var domainB = policy.AddIdentityDomain(
            Guid.NewGuid(), "domain-b", MaskingMethod.DeterministicToken,
            new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText }, CanonicalizationRules.None);
        policy.AddRule(MaskingRule.ForIdentityDomain(Guid.NewGuid(), "public", "customer", "id", domainA.Id));
        policy.AddRule(MaskingRule.ForIdentityDomain(Guid.NewGuid(), "public", "order", "customer_id", domainB.Id));
        policy.Activate();

        var issues = ReferentialIntegrityPreflight.Check(snapshot, policy, Providers);

        Assert.Contains(issues, i => i.Code == "fk_identity_domain_mismatch" && i.Severity == PreflightSeverity.Blocking);
    }

    [Fact]
    public void Check_flags_non_injective_method_on_a_primary_key_column()
    {
        var table = TestFixtures.Table(
            "public", "customer", [TestFixtures.Column("business_key", 1, TestFixtures.TextType(nullable: false))],
            primaryKey: TestFixtures.PrimaryKey("business_key"));

        var snapshot = TestFixtures.Snapshot([table]);
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), snapshot.DataSourceId, "p", 1, DateTimeOffset.UtcNow);
        policy.AddRule(MaskingRule.Standalone(Guid.NewGuid(), "public", "customer", "business_key", MaskingMethod.Redact));
        policy.Activate();

        var issues = ReferentialIntegrityPreflight.Check(snapshot, policy, Providers);

        Assert.Contains(issues, i => i.Code == "non_injective_on_key_column" && i.Severity == PreflightSeverity.Blocking);
    }

    [Fact]
    public void Check_flags_rules_on_auto_generated_columns()
    {
        var table = TestFixtures.Table(
            "public", "customer",
            [TestFixtures.Column("id", 1, TestFixtures.IntegerType(nullable: false), autoIncrement: true)],
            primaryKey: TestFixtures.PrimaryKey("id"));

        var snapshot = TestFixtures.Snapshot([table]);
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), snapshot.DataSourceId, "p", 1, DateTimeOffset.UtcNow);
        policy.AddRule(MaskingRule.Standalone(Guid.NewGuid(), "public", "customer", "id", MaskingMethod.Redact));
        policy.Activate();

        var issues = ReferentialIntegrityPreflight.Check(snapshot, policy, Providers);

        Assert.Contains(issues, i => i.Code == "rule_on_generated_column" && i.Severity == PreflightSeverity.Blocking);
    }

    [Fact]
    public void Check_flags_standalone_rules_whose_method_needs_a_key_that_cannot_be_provisioned()
    {
        var table = TestFixtures.Table("public", "invoice", [TestFixtures.Column("amount", 1, TestFixtures.DecimalType())]);
        var snapshot = TestFixtures.Snapshot([table]);
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), snapshot.DataSourceId, "p", 1, DateTimeOffset.UtcNow);
        policy.AddRule(MaskingRule.Standalone(Guid.NewGuid(), "public", "invoice", "amount", MaskingMethod.BoundedPerturbation));
        policy.Activate();

        var issues = ReferentialIntegrityPreflight.Check(snapshot, policy, Providers);

        Assert.Contains(issues, i => i.Code == "standalone_key_unavailable" && i.Severity == PreflightSeverity.Blocking);
    }

    [Fact]
    public void Check_warns_but_does_not_block_a_large_table_without_an_eligible_key()
    {
        var table = TestFixtures.Table(
            "public", "legacy_log", [TestFixtures.Column("message", 1, TestFixtures.TextType())],
            primaryKey: null, rowCountEstimate: 10_000_000);

        var snapshot = TestFixtures.Snapshot([table]);
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), snapshot.DataSourceId, "p", 1, DateTimeOffset.UtcNow);
        policy.AddRule(MaskingRule.Standalone(Guid.NewGuid(), "public", "legacy_log", "message", MaskingMethod.Redact));
        policy.Activate();

        var issues = ReferentialIntegrityPreflight.Check(snapshot, policy, Providers);

        Assert.Contains(issues, i => i.Code == "no_key_large_table" && i.Severity == PreflightSeverity.Warning);
        Assert.DoesNotContain(issues, i => i.Severity == PreflightSeverity.Blocking);
    }

    [Fact]
    public void Check_returns_no_issues_for_a_well_formed_policy()
    {
        var table = TestFixtures.Table(
            "public", "customer",
            [
                TestFixtures.Column("id", 1, TestFixtures.IntegerType(nullable: false), autoIncrement: true),
                TestFixtures.Column("email", 2, TestFixtures.TextType())
            ],
            primaryKey: TestFixtures.PrimaryKey("id"));

        var snapshot = TestFixtures.Snapshot([table]);
        var (policy, _) = TestFixtures.ActivePolicyWithDomain(
            snapshot.DataSourceId, "public", "customer", "email", MaskingMethod.DeterministicToken,
            new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText });

        var issues = ReferentialIntegrityPreflight.Check(snapshot, policy, Providers);

        Assert.Empty(issues);
    }
}
