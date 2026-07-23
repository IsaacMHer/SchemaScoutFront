using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Infrastructure.TypeMapping.Tests;

public class MySqlTypeMapperTests
{
    private readonly MySqlTypeMapper _mapper = new();

    public static TheoryData<string, CanonicalDataType, MappingPolicy> MappingTable => new()
    {
        { "tinyint",    CanonicalDataType.Integer, MappingPolicy.Exact },
        { "smallint",   CanonicalDataType.Integer, MappingPolicy.Exact },
        { "mediumint",  CanonicalDataType.Integer, MappingPolicy.Exact },
        { "int",        CanonicalDataType.Integer, MappingPolicy.Exact },
        { "integer",    CanonicalDataType.Integer, MappingPolicy.Exact },
        { "bigint",     CanonicalDataType.Integer, MappingPolicy.Exact },
        { "decimal",    CanonicalDataType.Decimal, MappingPolicy.Exact },
        { "numeric",    CanonicalDataType.Decimal, MappingPolicy.Exact },
        { "dec",        CanonicalDataType.Decimal, MappingPolicy.Exact },
        { "fixed",      CanonicalDataType.Decimal, MappingPolicy.Exact },
        { "float",      CanonicalDataType.Float,   MappingPolicy.LossyDocumented },
        { "double",     CanonicalDataType.Float,   MappingPolicy.LossyDocumented },
        { "real",       CanonicalDataType.Float,   MappingPolicy.LossyDocumented },
        { "boolean",    CanonicalDataType.Boolean, MappingPolicy.Exact },
        { "bool",       CanonicalDataType.Boolean, MappingPolicy.Exact },
        { "bit",        CanonicalDataType.BitString, MappingPolicy.RequiresExplicitMaskingRule },
        { "char",       CanonicalDataType.Text,    MappingPolicy.LossyDocumented },
        { "varchar",    CanonicalDataType.Text,    MappingPolicy.Exact },
        { "tinytext",   CanonicalDataType.Text,    MappingPolicy.Exact },
        { "text",       CanonicalDataType.Text,    MappingPolicy.Exact },
        { "mediumtext", CanonicalDataType.Text,    MappingPolicy.Exact },
        { "longtext",   CanonicalDataType.Text,    MappingPolicy.Exact },
        { "binary",     CanonicalDataType.Binary,  MappingPolicy.RequiresExplicitMaskingRule },
        { "varbinary",  CanonicalDataType.Binary,  MappingPolicy.RequiresExplicitMaskingRule },
        { "tinyblob",   CanonicalDataType.Binary,  MappingPolicy.RequiresExplicitMaskingRule },
        { "blob",       CanonicalDataType.Binary,  MappingPolicy.RequiresExplicitMaskingRule },
        { "mediumblob", CanonicalDataType.Binary,  MappingPolicy.RequiresExplicitMaskingRule },
        { "longblob",   CanonicalDataType.Binary,  MappingPolicy.RequiresExplicitMaskingRule },
        { "date",       CanonicalDataType.Date,     MappingPolicy.Exact },
        { "datetime",   CanonicalDataType.DateTime, MappingPolicy.Exact },
        { "time",       CanonicalDataType.Time,     MappingPolicy.LossyDocumented },
        { "timestamp",  CanonicalDataType.DateTime, MappingPolicy.LossyDocumented },
        { "year",       CanonicalDataType.Integer,  MappingPolicy.LossyDocumented },
        { "enum",       CanonicalDataType.Enumeration, MappingPolicy.Exact },
        { "set",        CanonicalDataType.Set,      MappingPolicy.LossyDocumented },
        { "json",       CanonicalDataType.Json,     MappingPolicy.RequiresExplicitMaskingRule },
        { "geometry",           CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "point",              CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "linestring",         CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "polygon",            CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "multipoint",         CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "multilinestring",    CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "multipolygon",       CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "geometrycollection", CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule }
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

    [Fact]
    public void Preserves_the_original_declaration_and_dimensions()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec
        {
            TypeName = "decimal",
            RawDeclaration = "decimal(12,4)",
            Precision = 12,
            Scale = 4,
            IsNullable = false
        });

        Assert.Equal("decimal(12,4)", descriptor.NativeType);
        Assert.Equal(12, descriptor.Precision);
        Assert.Equal(4, descriptor.Scale);
        Assert.False(descriptor.IsNullable);
    }

    [Theory]
    [InlineData("int(10) unsigned")]
    [InlineData("bigint unsigned")]
    public void Flags_unsigned_integers_from_the_raw_declaration(string declaration)
    {
        var descriptor = _mapper.Map(new NativeTypeSpec
        {
            TypeName = declaration,
            RawDeclaration = declaration
        });

        Assert.Equal(CanonicalDataType.Integer, descriptor.CanonicalType);
        Assert.True(descriptor.Facets.IsUnsigned);
    }

    [Fact]
    public void Treats_tinyint_1_as_boolean_and_documents_the_loss()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec { TypeName = "tinyint", RawDeclaration = "tinyint(1)" });

        Assert.Equal(CanonicalDataType.Boolean, descriptor.CanonicalType);
        Assert.Equal(MappingPolicy.LossyDocumented, descriptor.Policy);
        Assert.NotNull(descriptor.PolicyNote);
    }

    [Fact]
    public void Keeps_enum_members_as_facets_so_masking_can_stay_inside_the_domain()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec
        {
            TypeName = "enum",
            RawDeclaration = "enum('active','suspended','closed')",
            EnumMembers = ["active", "suspended", "closed"]
        });

        Assert.Equal(CanonicalDataType.Enumeration, descriptor.CanonicalType);
        Assert.Equal(new[] { "active", "suspended", "closed" }, descriptor.Facets.EnumMembers);
    }

    [Fact]
    public void Keeps_set_members_as_facets()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec
        {
            TypeName = "set",
            EnumMembers = ["read", "write"]
        });

        Assert.Equal(CanonicalDataType.Set, descriptor.CanonicalType);
        Assert.Equal(2, descriptor.Facets.EnumMembers.Count);
    }

    [Fact]
    public void Detects_case_insensitive_collations()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec
        {
            TypeName = "varchar",
            CollationName = "utf8mb4_general_ci"
        });

        Assert.True(descriptor.Facets.IsCaseInsensitive);
        Assert.Equal("utf8mb4_general_ci", descriptor.Facets.CollationName);
    }

    [Fact]
    public void Does_not_flag_case_insensitivity_for_binary_collations()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec { TypeName = "varchar", CollationName = "utf8mb4_bin" });

        Assert.False(descriptor.Facets.IsCaseInsensitive);
    }

    [Fact]
    public void Flags_lob_text_as_unbounded()
    {
        Assert.True(_mapper.Map("longtext").Facets.IsUnboundedLength);
        Assert.False(_mapper.Map("varchar").Facets.IsUnboundedLength);
    }

    [Fact]
    public void Unknown_types_become_unsupported_instead_of_throwing()
    {
        var descriptor = _mapper.Map("some_future_mysql_type");

        Assert.Equal(CanonicalDataType.Unsupported, descriptor.CanonicalType);
        Assert.Equal(MappingPolicy.Unsupported, descriptor.Policy);
        Assert.Contains("some_future_mysql_type", descriptor.PolicyNote);
        Assert.Equal("some_future_mysql_type", descriptor.NativeType);
    }
}
