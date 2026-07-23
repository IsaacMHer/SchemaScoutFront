using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Infrastructure.TypeMapping.Tests;

public class PostgreSqlTypeMapperTests
{
    private readonly PostgreSqlTypeMapper _mapper = new();

    public static TheoryData<string, CanonicalDataType, MappingPolicy> MappingTable => new()
    {
        { "smallint", CanonicalDataType.Integer, MappingPolicy.Exact },
        { "int2",     CanonicalDataType.Integer, MappingPolicy.Exact },
        { "integer",  CanonicalDataType.Integer, MappingPolicy.Exact },
        { "int",      CanonicalDataType.Integer, MappingPolicy.Exact },
        { "int4",     CanonicalDataType.Integer, MappingPolicy.Exact },
        { "bigint",   CanonicalDataType.Integer, MappingPolicy.Exact },
        { "int8",     CanonicalDataType.Integer, MappingPolicy.Exact },
        { "decimal",  CanonicalDataType.Decimal, MappingPolicy.Exact },
        { "numeric",  CanonicalDataType.Decimal, MappingPolicy.Exact },
        { "real",             CanonicalDataType.Float, MappingPolicy.LossyDocumented },
        { "float4",           CanonicalDataType.Float, MappingPolicy.LossyDocumented },
        { "double precision", CanonicalDataType.Float, MappingPolicy.LossyDocumented },
        { "float8",           CanonicalDataType.Float, MappingPolicy.LossyDocumented },
        { "money",   CanonicalDataType.Decimal, MappingPolicy.LossyDocumented },
        { "boolean", CanonicalDataType.Boolean, MappingPolicy.Exact },
        { "bool",    CanonicalDataType.Boolean, MappingPolicy.Exact },
        { "character",         CanonicalDataType.Text, MappingPolicy.LossyDocumented },
        { "bpchar",            CanonicalDataType.Text, MappingPolicy.LossyDocumented },
        { "char",              CanonicalDataType.Text, MappingPolicy.LossyDocumented },
        { "character varying", CanonicalDataType.Text, MappingPolicy.Exact },
        { "varchar",           CanonicalDataType.Text, MappingPolicy.Exact },
        { "text",              CanonicalDataType.Text, MappingPolicy.Exact },
        { "name",              CanonicalDataType.Text, MappingPolicy.Exact },
        { "citext",            CanonicalDataType.Text, MappingPolicy.Exact },
        { "bytea", CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule },
        { "date",                        CanonicalDataType.Date,           MappingPolicy.Exact },
        { "time",                        CanonicalDataType.Time,           MappingPolicy.Exact },
        { "time without time zone",      CanonicalDataType.Time,           MappingPolicy.Exact },
        { "timestamp",                   CanonicalDataType.DateTime,       MappingPolicy.Exact },
        { "timestamp without time zone", CanonicalDataType.DateTime,       MappingPolicy.Exact },
        { "timestamptz",                 CanonicalDataType.DateTimeOffset, MappingPolicy.Exact },
        { "timestamp with time zone",    CanonicalDataType.DateTimeOffset, MappingPolicy.Exact },
        { "interval",                    CanonicalDataType.Interval,       MappingPolicy.Exact },
        { "timetz",                      CanonicalDataType.Time,           MappingPolicy.LossyDocumented },
        { "time with time zone",         CanonicalDataType.Time,           MappingPolicy.LossyDocumented },
        { "uuid",  CanonicalDataType.Uuid, MappingPolicy.Exact },
        { "json",  CanonicalDataType.Json, MappingPolicy.RequiresExplicitMaskingRule },
        { "jsonb", CanonicalDataType.Json, MappingPolicy.RequiresExplicitMaskingRule },
        { "xml",   CanonicalDataType.Xml,  MappingPolicy.RequiresExplicitMaskingRule },
        { "inet",     CanonicalDataType.Network, MappingPolicy.RequiresExplicitMaskingRule },
        { "cidr",     CanonicalDataType.Network, MappingPolicy.RequiresExplicitMaskingRule },
        { "macaddr",  CanonicalDataType.Network, MappingPolicy.RequiresExplicitMaskingRule },
        { "macaddr8", CanonicalDataType.Network, MappingPolicy.RequiresExplicitMaskingRule },
        { "bit",         CanonicalDataType.BitString, MappingPolicy.RequiresExplicitMaskingRule },
        { "bit varying", CanonicalDataType.BitString, MappingPolicy.RequiresExplicitMaskingRule },
        { "varbit",      CanonicalDataType.BitString, MappingPolicy.RequiresExplicitMaskingRule },
        { "point",     CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "line",      CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "lseg",      CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "box",       CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "path",      CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "polygon",   CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "circle",    CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "geometry",  CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "geography", CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule },
        { "int4range", CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule },
        { "int8range", CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule },
        { "numrange",  CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule },
        { "tsrange",   CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule },
        { "tstzrange", CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule },
        { "daterange", CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule },
        { "array",        CanonicalDataType.Array,     MappingPolicy.RequiresExplicitMaskingRule },
        { "record",       CanonicalDataType.Composite, MappingPolicy.RequiresExplicitMaskingRule },
        { "user-defined", CanonicalDataType.Composite, MappingPolicy.RequiresExplicitMaskingRule },
        { "oid", CanonicalDataType.Integer, MappingPolicy.LossyDocumented },
        { "xid", CanonicalDataType.Integer, MappingPolicy.LossyDocumented },
        { "tsvector", CanonicalDataType.Unsupported, MappingPolicy.Unsupported },
        { "tsquery",  CanonicalDataType.Unsupported, MappingPolicy.Unsupported }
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
    public void Citext_is_text_flagged_as_case_insensitive()
    {
        var descriptor = _mapper.Map("citext");

        Assert.Equal(CanonicalDataType.Text, descriptor.CanonicalType);
        Assert.True(descriptor.Facets.IsCaseInsensitive);
    }

    [Fact]
    public void Money_is_decimal_with_a_documented_locale_dependency()
    {
        var descriptor = _mapper.Map("money");

        Assert.Equal(CanonicalDataType.Decimal, descriptor.CanonicalType);
        Assert.True(descriptor.Facets.IsMonetary);
        Assert.Contains("lc_monetary", descriptor.PolicyNote);
    }

    [Fact]
    public void Resolves_pg_type_array_notation_and_records_the_element_type()
    {
        var descriptor = _mapper.Map("_int4");

        Assert.Equal(CanonicalDataType.Array, descriptor.CanonicalType);
        Assert.Equal(MappingPolicy.RequiresExplicitMaskingRule, descriptor.Policy);
        Assert.Equal(CanonicalDataType.Integer, descriptor.Facets.ArrayElementType);
        Assert.Equal("int4", descriptor.Facets.ArrayElementNativeType);
        Assert.Equal("_int4", descriptor.NativeType);
    }

    [Fact]
    public void Resolves_information_schema_array_notation()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec { TypeName = "ARRAY", ElementTypeName = "varchar" });

        Assert.Equal(CanonicalDataType.Array, descriptor.CanonicalType);
        Assert.Equal(CanonicalDataType.Text, descriptor.Facets.ArrayElementType);
        Assert.Equal("varchar", descriptor.Facets.ArrayElementNativeType);
    }

    [Fact]
    public void Array_of_unknown_element_still_maps_as_array()
    {
        var descriptor = _mapper.Map("_weirdtype");

        Assert.Equal(CanonicalDataType.Array, descriptor.CanonicalType);
        Assert.Equal(CanonicalDataType.Unsupported, descriptor.Facets.ArrayElementType);
    }

    [Fact]
    public void User_defined_type_with_members_is_an_enumeration()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec
        {
            TypeName = "USER-DEFINED",
            RawDeclaration = "order_status",
            EnumMembers = ["new", "paid", "shipped"]
        });

        Assert.Equal(CanonicalDataType.Enumeration, descriptor.CanonicalType);
        Assert.Equal(MappingPolicy.Exact, descriptor.Policy);
        Assert.Equal(3, descriptor.Facets.EnumMembers.Count);
    }

    [Fact]
    public void Enum_declared_in_pg_catalog_is_recognized_by_its_members()
    {
        // pg_catalog reporta el typname del enum ('customer_status'), no 'USER-DEFINED'.
        var descriptor = _mapper.Map(new NativeTypeSpec
        {
            TypeName = "customer_status",
            EnumMembers = ["active", "suspended", "closed"]
        });

        Assert.Equal(CanonicalDataType.Enumeration, descriptor.CanonicalType);
        Assert.Equal(MappingPolicy.Exact, descriptor.Policy);
        Assert.Equal(3, descriptor.Facets.EnumMembers.Count);
        Assert.Equal("customer_status", descriptor.NativeType);
    }

    [Fact]
    public void User_defined_type_without_members_stays_composite()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec { TypeName = "USER-DEFINED", RawDeclaration = "address_type" });

        Assert.Equal(CanonicalDataType.Composite, descriptor.CanonicalType);
        Assert.Equal(MappingPolicy.RequiresExplicitMaskingRule, descriptor.Policy);
    }

    [Fact]
    public void Domain_types_are_normalized_by_their_base_type_and_flagged_as_lossy()
    {
        var descriptor = _mapper.Map(new NativeTypeSpec
        {
            TypeName = "positive_amount",
            UnderlyingTypeName = "numeric",
            Precision = 12,
            Scale = 2
        });

        Assert.Equal(CanonicalDataType.Decimal, descriptor.CanonicalType);
        Assert.Equal(MappingPolicy.LossyDocumented, descriptor.Policy);
        Assert.Equal("numeric", descriptor.Facets.UnderlyingNativeType);
        Assert.Contains("CHECK", descriptor.PolicyNote);
        Assert.Equal("positive_amount", descriptor.NativeType);
    }

    [Fact]
    public void Timestamptz_keeps_the_offset_but_timetz_does_not()
    {
        Assert.Equal(CanonicalDataType.DateTimeOffset, _mapper.Map("timestamptz").CanonicalType);

        var timetz = _mapper.Map("timetz");
        Assert.Equal(CanonicalDataType.Time, timetz.CanonicalType);
        Assert.Equal(MappingPolicy.LossyDocumented, timetz.Policy);
    }

    [Fact]
    public void System_identifiers_are_flagged_as_engine_generated()
    {
        Assert.True(_mapper.Map("oid").Facets.IsEngineGenerated);
        Assert.True(_mapper.Map("xid").Facets.IsEngineGenerated);
    }

    [Fact]
    public void Unknown_types_become_unsupported_instead_of_throwing()
    {
        var descriptor = _mapper.Map("pg_lsn");

        Assert.Equal(CanonicalDataType.Unsupported, descriptor.CanonicalType);
        Assert.Contains("pg_lsn", descriptor.PolicyNote);
    }
}
