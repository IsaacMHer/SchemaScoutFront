using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Infrastructure.TypeMapping.Tests;

public class SqlServerTypeMapperTests
{
    private readonly SqlServerTypeMapper _mapper = new();

    public static TheoryData<string, CanonicalDataType, MappingPolicy> MappingTable => new()
    {
        { "bigint",   CanonicalDataType.Integer, MappingPolicy.Exact },
        { "int",      CanonicalDataType.Integer, MappingPolicy.Exact },
        { "smallint", CanonicalDataType.Integer, MappingPolicy.Exact },
        { "tinyint",  CanonicalDataType.Integer, MappingPolicy.Exact },
        { "decimal",  CanonicalDataType.Decimal, MappingPolicy.Exact },
        { "numeric",  CanonicalDataType.Decimal, MappingPolicy.Exact },
        { "money",      CanonicalDataType.Decimal, MappingPolicy.LossyDocumented },
        { "smallmoney", CanonicalDataType.Decimal, MappingPolicy.LossyDocumented },
        { "float", CanonicalDataType.Float, MappingPolicy.LossyDocumented },
        { "real",  CanonicalDataType.Float, MappingPolicy.LossyDocumented },
        { "bit",   CanonicalDataType.Boolean, MappingPolicy.Exact },
        { "char",     CanonicalDataType.Text, MappingPolicy.LossyDocumented },
        { "nchar",    CanonicalDataType.Text, MappingPolicy.LossyDocumented },
        { "varchar",  CanonicalDataType.Text, MappingPolicy.Exact },
        { "nvarchar", CanonicalDataType.Text, MappingPolicy.Exact },
        { "text",     CanonicalDataType.Text, MappingPolicy.LossyDocumented },
        { "ntext",    CanonicalDataType.Text, MappingPolicy.LossyDocumented },
        { "sysname",  CanonicalDataType.Text, MappingPolicy.Exact },
        { "binary",    CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule },
        { "varbinary", CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule },
        { "image",     CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule },
        { "date",           CanonicalDataType.Date,           MappingPolicy.Exact },
        { "time",           CanonicalDataType.Time,           MappingPolicy.Exact },
        { "datetime2",      CanonicalDataType.DateTime,       MappingPolicy.Exact },
        { "datetimeoffset", CanonicalDataType.DateTimeOffset, MappingPolicy.Exact },
        { "datetime",       CanonicalDataType.DateTime,       MappingPolicy.LossyDocumented },
        { "smalldatetime",  CanonicalDataType.DateTime,       MappingPolicy.LossyDocumented },
        { "uniqueidentifier", CanonicalDataType.Uuid, MappingPolicy.Exact },
        { "xml",       CanonicalDataType.Xml,     MappingPolicy.RequiresExplicitMaskingRule },
        { "geometry",  CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "geography", CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "timestamp",  CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule },
        { "rowversion", CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule },
        { "sql_variant", CanonicalDataType.Unsupported, MappingPolicy.Unsupported },
        { "hierarchyid", CanonicalDataType.Unsupported, MappingPolicy.Unsupported }
    };

    [Theory]
    [MemberData(nameof(MappingTable))]
    public void Maps_every_row_of_the_mapping_table(string nativeType, CanonicalDataType expected, MappingPolicy policy)
    {
        var descriptor = _mapper.Map(nativeType);

        Assert.Equal(expected, descriptor.CanonicalType);
        Assert.Equal(policy, descriptor.Policy);
    }

    [Fact]
    public void Mapping_table_is_fully_covered_by_tests()
    {
        MappingTableAssertions.AssertTheoryCoversEveryRow(_mapper, MappingTable);
    }

    [Theory]
    [InlineData("money", 19)]
    [InlineData("smallmoney", 10)]
    public void Money_types_carry_their_fixed_scale_as_a_facet(string nativeType, int expectedPrecision)
    {
        var descriptor = _mapper.Map(nativeType);

        Assert.Equal(CanonicalDataType.Decimal, descriptor.CanonicalType);
        Assert.True(descriptor.Facets.IsMonetary);
        Assert.Equal(4, descriptor.Facets.FixedScale);
        Assert.Equal(4, descriptor.Scale);
        Assert.Equal(expectedPrecision, descriptor.Precision);
        Assert.NotNull(descriptor.PolicyNote);
    }

    [Fact]
    public void Varchar_max_is_reported_as_unbounded_rather_than_length_minus_one()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec { TypeName = "varchar", RawDeclaration = "varchar(max)", MaxLength = -1 });

        Assert.True(descriptor.Facets.IsUnboundedLength);
        Assert.Null(descriptor.MaxLength);
    }

    [Fact]
    public void Detects_case_insensitive_collations()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec
        {
            TypeName = "nvarchar",
            CollationName = "SQL_Latin1_General_CP1_CI_AS"
        });

        Assert.True(descriptor.Facets.IsCaseInsensitive);
    }

    [Fact]
    public void Does_not_flag_case_insensitivity_for_case_sensitive_collations()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec
        {
            TypeName = "nvarchar",
            CollationName = "SQL_Latin1_General_CP1_CS_AS"
        });

        Assert.False(descriptor.Facets.IsCaseInsensitive);
    }

    [Fact]
    public void Rowversion_is_binary_and_flagged_as_engine_generated()
    {
        var descriptor = _mapper.Map("rowversion");

        Assert.Equal(CanonicalDataType.Binary, descriptor.CanonicalType);
        Assert.True(descriptor.Facets.IsEngineGenerated);
    }

    [Fact]
    public void Timestamp_is_not_a_temporal_type_in_sql_server()
    {
        var descriptor = _mapper.Map("timestamp");

        Assert.Equal(CanonicalDataType.Binary, descriptor.CanonicalType);
        Assert.True(descriptor.Facets.IsEngineGenerated);
        Assert.Contains("ROWVERSION", descriptor.PolicyNote);
    }

    [Fact]
    public void Sysname_records_its_underlying_type()
    {
        var descriptor = _mapper.Map("sysname");

        Assert.Equal(CanonicalDataType.Text, descriptor.CanonicalType);
        Assert.Equal("nvarchar(128)", descriptor.Facets.UnderlyingNativeType);
    }

    [Theory]
    [InlineData("sql_variant")]
    [InlineData("hierarchyid")]
    public void Types_without_canonical_equivalent_are_unsupported_but_keep_the_original(string nativeType)
    {
        var descriptor = _mapper.Map(nativeType);

        Assert.Equal(CanonicalDataType.Unsupported, descriptor.CanonicalType);
        Assert.Equal(nativeType, descriptor.NativeType);
        Assert.False(descriptor.IsMaskableByDefault);
        Assert.NotNull(descriptor.PolicyNote);
    }

    [Fact]
    public void Unknown_types_become_unsupported_instead_of_throwing()
    {
        var descriptor = _mapper.Map("vector");

        Assert.Equal(MappingPolicy.Unsupported, descriptor.Policy);
        Assert.Contains("vector", descriptor.PolicyNote);
    }
}
