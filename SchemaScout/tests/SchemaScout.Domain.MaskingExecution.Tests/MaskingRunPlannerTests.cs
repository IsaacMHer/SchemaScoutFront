using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.MaskingExecution.Tests.Support;
using SchemaScout.Domain.Model;
using Xunit;

namespace SchemaScout.Domain.MaskingExecution.Tests;

public sealed class MaskingRunPlannerTests
{
    [Fact]
    public void Plan_selects_the_primary_key_as_the_ordering_key_when_not_nullable()
    {
        var table = TestFixtures.Table(
            "public", "customer",
            [
                TestFixtures.Column("id", 1, TestFixtures.IntegerType(nullable: false)),
                TestFixtures.Column("email", 2, TestFixtures.TextType())
            ],
            primaryKey: TestFixtures.PrimaryKey("id"));

        var snapshot = TestFixtures.Snapshot([table]);
        var (policy, _) = TestFixtures.ActivePolicyWithDomain(
            snapshot.DataSourceId, "public", "customer", "email", MaskingMethod.DeterministicToken,
            new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText });

        var plan = MaskingRunPlanner.Plan(snapshot, policy);

        var tablePlan = Assert.Single(plan.Tables);
        Assert.Equal(["id"], tablePlan.ReadPlan.OrderingKeyColumns);
        Assert.Equal(["id"], tablePlan.WritePlan.KeyColumns);
    }

    [Fact]
    public void Plan_falls_back_to_the_smallest_not_null_unique_index_when_there_is_no_primary_key()
    {
        var table = TestFixtures.Table(
            "public", "customer",
            [
                TestFixtures.Column("id", 1, TestFixtures.IntegerType(nullable: false)),
                TestFixtures.Column("email", 2, TestFixtures.TextType(nullable: false))
            ],
            primaryKey: null,
            indexes: [new IndexDef { Name = "ux_email", Columns = [new IndexColumn("email", 1, false)], IsUnique = true }]);

        var snapshot = TestFixtures.Snapshot([table]);
        var (policy, _) = TestFixtures.ActivePolicyWithDomain(
            snapshot.DataSourceId, "public", "customer", "email", MaskingMethod.DeterministicToken,
            new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText });

        var plan = MaskingRunPlanner.Plan(snapshot, policy);

        Assert.Equal(["email"], Assert.Single(plan.Tables).ReadPlan.OrderingKeyColumns);
    }

    [Fact]
    public void Plan_falls_back_to_single_pass_when_no_eligible_key_exists()
    {
        // Único índice único, pero su columna admite NULL: los predicados '>' con NULL no definen
        // un orden total (ADR-014 §B), así que se descarta y cae a pasada única.
        var table = TestFixtures.Table(
            "public", "customer",
            [
                TestFixtures.Column("id", 1, TestFixtures.IntegerType(nullable: true)),
                TestFixtures.Column("email", 2, TestFixtures.TextType())
            ],
            primaryKey: null,
            indexes: [new IndexDef { Name = "ux_id", Columns = [new IndexColumn("id", 1, false)], IsUnique = true }]);

        var snapshot = TestFixtures.Snapshot([table]);
        var (policy, _) = TestFixtures.ActivePolicyWithDomain(
            snapshot.DataSourceId, "public", "customer", "email", MaskingMethod.DeterministicToken,
            new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText });

        var plan = MaskingRunPlanner.Plan(snapshot, policy);

        Assert.Empty(Assert.Single(plan.Tables).ReadPlan.OrderingKeyColumns);
    }

    [Fact]
    public void Plan_excludes_auto_increment_and_computed_columns_even_if_a_rule_targets_them()
    {
        var table = TestFixtures.Table(
            "public", "customer",
            [
                TestFixtures.Column("id", 1, TestFixtures.IntegerType(nullable: false), autoIncrement: true),
                TestFixtures.Column("full_name", 2, TestFixtures.TextType(), computed: true),
                TestFixtures.Column("email", 3, TestFixtures.TextType())
            ],
            primaryKey: TestFixtures.PrimaryKey("id"));

        var snapshot = TestFixtures.Snapshot([table]);
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), snapshot.DataSourceId, "p", 1, DateTimeOffset.UtcNow);
        policy.AddRule(MaskingRule.Standalone(Guid.NewGuid(), "public", "customer", "id", MaskingMethod.Redact));
        policy.AddRule(MaskingRule.Standalone(Guid.NewGuid(), "public", "customer", "full_name", MaskingMethod.Redact));
        policy.AddRule(MaskingRule.Standalone(Guid.NewGuid(), "public", "customer", "email", MaskingMethod.Redact));
        policy.Activate();

        var plan = MaskingRunPlanner.Plan(snapshot, policy);

        var maskedColumnNames = Assert.Single(plan.Tables).WritePlan.MaskedColumns.Select(c => c.ColumnName);
        Assert.Equal(["email"], maskedColumnNames);
    }

    [Fact]
    public void Plan_orders_tables_ascending_by_row_count_estimate_then_by_name()
    {
        var big = TestFixtures.Table(
            "public", "orders", [TestFixtures.Column("note", 1, TestFixtures.TextType())], rowCountEstimate: 1_000_000);
        var small = TestFixtures.Table(
            "public", "accounts", [TestFixtures.Column("note", 1, TestFixtures.TextType())], rowCountEstimate: 10);

        var snapshot = TestFixtures.Snapshot([big, small]);
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), snapshot.DataSourceId, "p", 1, DateTimeOffset.UtcNow);
        policy.AddRule(MaskingRule.Standalone(Guid.NewGuid(), "public", "orders", "note", MaskingMethod.Redact));
        policy.AddRule(MaskingRule.Standalone(Guid.NewGuid(), "public", "accounts", "note", MaskingMethod.Redact));
        policy.Activate();

        var plan = MaskingRunPlanner.Plan(snapshot, policy);

        Assert.Equal(["accounts", "orders"], plan.Tables.Select(t => t.Table.Name));
    }

    [Fact]
    public void Plan_captures_scheme_and_key_versions_by_identity_domain()
    {
        var table = TestFixtures.Table(
            "public", "customer", [TestFixtures.Column("email", 1, TestFixtures.TextType())]);
        var snapshot = TestFixtures.Snapshot([table]);
        var (policy, domain) = TestFixtures.ActivePolicyWithDomain(
            snapshot.DataSourceId, "public", "customer", "email", MaskingMethod.DeterministicToken,
            new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText });

        var plan = MaskingRunPlanner.Plan(snapshot, policy);

        Assert.Equal(domain.SchemeVersion, plan.SchemeVersionsByDomain[domain.Id]);
        Assert.Equal(domain.KeyReference.KeyVersion, plan.KeyVersionsByDomain[domain.Id]);
    }
}
