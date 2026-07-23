using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Infrastructure.TypeMapping.Tests;

/// <summary>
/// Invariantes que deben cumplir los tres dialectos por igual.
/// </summary>
public class TypeMappingInvariantsTests
{
    public static TheoryData<ITypeMapper> Mappers =>
    [
        new MySqlTypeMapper(),
        new SqlServerTypeMapper(),
        new PostgreSqlTypeMapper()
    ];

    [Theory]
    [MemberData(nameof(Mappers))]
    public void Unsupported_policy_and_unsupported_canonical_type_always_go_together(ITypeMapper mapper)
    {
        foreach (var entry in mapper.MappingTable)
        {
            Assert.Equal(
                entry.Policy == MappingPolicy.Unsupported,
                entry.CanonicalType == CanonicalDataType.Unsupported);
        }
    }

    [Theory]
    [MemberData(nameof(Mappers))]
    public void Every_non_exact_row_documents_why(ITypeMapper mapper)
    {
        var undocumented = mapper.MappingTable
            .Where(e => e.Policy != MappingPolicy.Exact && string.IsNullOrWhiteSpace(e.Note))
            .Select(e => e.NativeTypeName)
            .ToArray();

        Assert.True(undocumented.Length == 0, $"Filas sin política documentada: {string.Join(", ", undocumented)}");
    }

    [Theory]
    [MemberData(nameof(Mappers))]
    public void Mapping_table_has_no_duplicate_native_types(ITypeMapper mapper)
    {
        var duplicates = mapper.MappingTable
            .GroupBy(e => e.NativeTypeName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();

        Assert.True(duplicates.Length == 0, $"Tipos duplicados: {string.Join(", ", duplicates)}");
    }

    [Theory]
    [MemberData(nameof(Mappers))]
    public void Every_row_keeps_the_original_native_declaration(ITypeMapper mapper)
    {
        foreach (var entry in mapper.MappingTable)
        {
            var declaration = $"{entry.NativeTypeName}(42)";
            var descriptor = mapper.Map(new NativeTypeSpec { TypeName = entry.NativeTypeName, RawDeclaration = declaration });

            Assert.Equal(declaration, descriptor.NativeType);
            Assert.Equal(entry.NativeTypeName, descriptor.Native.TypeName);
        }
    }

    [Theory]
    [MemberData(nameof(Mappers))]
    public void Mapping_is_case_insensitive_on_the_native_type_name(ITypeMapper mapper)
    {
        foreach (var entry in mapper.MappingTable)
        {
            var upper = mapper.Map(new NativeTypeSpec { TypeName = entry.NativeTypeName.ToUpperInvariant() });

            Assert.Equal(entry.CanonicalType, upper.CanonicalType);
        }
    }

    [Theory]
    [MemberData(nameof(Mappers))]
    public void Unknown_types_never_throw(ITypeMapper mapper)
    {
        string[] unknowns = ["", "   ", "espacio raro", "int128", "ñandu", "999"];

        foreach (var unknown in unknowns)
        {
            var descriptor = mapper.Map(new NativeTypeSpec { TypeName = unknown });

            Assert.Equal(MappingPolicy.Unsupported, descriptor.Policy);
            Assert.False(descriptor.IsMaskableByDefault);
        }
    }

    [Theory]
    [MemberData(nameof(Mappers))]
    public void Null_spec_fails_loudly(ITypeMapper mapper)
    {
        Assert.Throws<ArgumentNullException>(() => mapper.Map(null!));
    }

    [Theory]
    [MemberData(nameof(Mappers))]
    public void Nullability_is_carried_through(ITypeMapper mapper)
    {
        foreach (var entry in mapper.MappingTable)
        {
            var notNull = mapper.Map(new NativeTypeSpec { TypeName = entry.NativeTypeName, IsNullable = false });
            var nullable = mapper.Map(new NativeTypeSpec { TypeName = entry.NativeTypeName, IsNullable = true });

            Assert.False(notNull.IsNullable);
            Assert.True(nullable.IsNullable);
        }
    }
}
