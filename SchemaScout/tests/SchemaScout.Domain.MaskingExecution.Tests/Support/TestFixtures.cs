using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.MaskingExecution.Tests.Support;

/// <summary>Builders mínimos para tipos/columnas/tablas/snapshot, evitando repetir el boilerplate de <see cref="TypeDescriptor"/> en cada test.</summary>
internal static class TestFixtures
{
    public static TypeDescriptor IntegerType(bool nullable = false) => new()
    {
        CanonicalType = CanonicalDataType.Integer,
        Native = new NativeTypeSpec { TypeName = "int", IsNullable = nullable },
        Policy = MappingPolicy.Exact,
        IsNullable = nullable
    };

    public static TypeDescriptor TextType(int? maxLength = 100, bool nullable = true) => new()
    {
        CanonicalType = CanonicalDataType.Text,
        Native = new NativeTypeSpec { TypeName = "varchar", MaxLength = maxLength, IsNullable = nullable },
        Policy = MappingPolicy.Exact,
        MaxLength = maxLength,
        IsNullable = nullable
    };

    public static TypeDescriptor DecimalType(int scale = 2, bool nullable = true) => new()
    {
        CanonicalType = CanonicalDataType.Decimal,
        Native = new NativeTypeSpec { TypeName = "decimal", Scale = scale, IsNullable = nullable },
        Policy = MappingPolicy.Exact,
        Scale = scale,
        IsNullable = nullable,
        Facets = new TypeFacets { FixedScale = scale }
    };

    public static TypeDescriptor UuidType(bool nullable = false) => new()
    {
        CanonicalType = CanonicalDataType.Uuid,
        Native = new NativeTypeSpec { TypeName = "uuid", IsNullable = nullable },
        Policy = MappingPolicy.Exact,
        IsNullable = nullable
    };

    public static ColumnDef Column(
        string name, int ordinal, TypeDescriptor type, bool autoIncrement = false, bool computed = false) => new()
    {
        Name = name,
        Ordinal = ordinal,
        Type = type,
        IsAutoIncrement = autoIncrement,
        IsComputed = computed
    };

    public static TableDef Table(
        string schema, string name, IReadOnlyList<ColumnDef> columns, IndexDef? primaryKey = null,
        IReadOnlyList<IndexDef>? indexes = null, long? rowCountEstimate = null) => new()
    {
        Name = new QualifiedTableName(schema, name),
        Kind = TableKind.Table,
        Columns = columns,
        PrimaryKey = primaryKey,
        Indexes = indexes ?? Array.Empty<IndexDef>(),
        RowCountEstimate = rowCountEstimate
    };

    public static IndexDef PrimaryKey(string columnName) => new()
    {
        Name = "pk",
        Columns = [new IndexColumn(columnName, 1, false)],
        IsUnique = true,
        IsPrimaryKey = true
    };

    public static SchemaSnapshot Snapshot(
        IReadOnlyList<TableDef> tables, IReadOnlyList<DeclaredForeignKey>? foreignKeys = null, Guid? dataSourceId = null) =>
        SchemaSnapshot.Create(
            dataSourceId ?? Guid.NewGuid(), "Test 1.0", DateTimeOffset.UtcNow, tables,
            foreignKeys ?? Array.Empty<DeclaredForeignKey>(), Array.Empty<CatalogGap>());

    public static (MaskingPolicy Policy, IdentityDomain Domain) ActivePolicyWithDomain(
        Guid dataSourceId, string schema, string table, string column, MaskingMethod method, ValueDomainDescriptor format)
    {
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), dataSourceId, "test-policy", 1, DateTimeOffset.UtcNow);
        var domain = policy.AddIdentityDomain(Guid.NewGuid(), "test-domain", method, format, CanonicalizationRules.None);
        policy.AddRule(MaskingRule.ForIdentityDomain(Guid.NewGuid(), schema, table, column, domain.Id));
        policy.Activate();
        return (policy, domain);
    }
}
