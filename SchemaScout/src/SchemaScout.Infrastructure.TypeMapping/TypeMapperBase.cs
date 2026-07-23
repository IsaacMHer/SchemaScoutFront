using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.TypeMapping;

/// <summary>
/// Mecánica común de los mappers: búsqueda en la tabla del dialecto, construcción del
/// descriptor base y punto de extensión para las facetas específicas de cada motor.
/// </summary>
public abstract class TypeMapperBase : ITypeMapper
{
    private readonly IReadOnlyDictionary<string, TypeMappingEntry> _table;

    protected TypeMapperBase(IEnumerable<TypeMappingEntry> mappingTable)
    {
        _table = mappingTable.ToDictionary(e => e.NativeTypeName, StringComparer.OrdinalIgnoreCase);
    }

    public abstract DatabaseEngine Engine { get; }

    public IReadOnlyCollection<TypeMappingEntry> MappingTable => _table.Values.ToList();

    public TypeDescriptor Map(NativeTypeSpec native)
    {
        ArgumentNullException.ThrowIfNull(native);

        var lookupName = NormalizeTypeName(native.TypeName);
        if (!_table.TryGetValue(lookupName, out var entry))
        {
            var resolved = ResolveUnknown(native, lookupName);
            if (resolved is not null)
            {
                return resolved;
            }

            return TypeDescriptor.Unsupported(
                native,
                $"'{native.TypeName}' no figura en la tabla de mapeo de {Engine}: sin equivalente canónico. " +
                "Requiere regla de masking explícita; nunca passthrough.");
        }

        var descriptor = new TypeDescriptor
        {
            CanonicalType = entry.CanonicalType,
            Native = native,
            Policy = entry.Policy,
            PolicyNote = entry.Note,
            MaxLength = native.MaxLength,
            Precision = native.Precision,
            Scale = native.Scale,
            IsNullable = native.IsNullable,
            Facets = new TypeFacets
            {
                CollationName = native.CollationName,
                UnderlyingNativeType = native.UnderlyingTypeName
            }
        };

        return Refine(native, entry, descriptor);
    }

    /// <summary>Normaliza el nombre para la búsqueda: minúsculas, sin longitud ni modificadores.</summary>
    protected virtual string NormalizeTypeName(string typeName)
    {
        var name = typeName.Trim().ToLowerInvariant();

        var parenthesis = name.IndexOf('(');
        if (parenthesis >= 0)
        {
            name = name[..parenthesis].TrimEnd();
        }

        return name;
    }

    /// <summary>
    /// Última oportunidad para resolver un tipo ausente de la tabla por reglas del dialecto
    /// (arrays de PostgreSQL, dominios de usuario). Devuelve null si no aplica.
    /// </summary>
    protected virtual TypeDescriptor? ResolveUnknown(NativeTypeSpec native, string normalizedName) => null;

    /// <summary>Aplica las facetas específicas del dialecto sobre el descriptor base.</summary>
    protected virtual TypeDescriptor Refine(NativeTypeSpec native, TypeMappingEntry entry, TypeDescriptor descriptor)
        => descriptor;

    protected static TypeDescriptor WithFacets(TypeDescriptor descriptor, Func<TypeFacets, TypeFacets> update)
        => descriptor with { Facets = update(descriptor.Facets) };
}
