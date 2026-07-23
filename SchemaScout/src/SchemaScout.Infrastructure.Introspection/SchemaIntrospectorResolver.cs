using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Introspection;

/// <summary>Adaptador de <see cref="ISchemaIntrospectorResolver"/>: indexa las implementaciones registradas (una por motor) por <see cref="ISchemaIntrospector.Engine"/>.</summary>
public sealed class SchemaIntrospectorResolver : ISchemaIntrospectorResolver
{
    private readonly IReadOnlyDictionary<DatabaseEngine, ISchemaIntrospector> _byEngine;

    public SchemaIntrospectorResolver(IEnumerable<ISchemaIntrospector> introspectors)
    {
        ArgumentNullException.ThrowIfNull(introspectors);
        _byEngine = introspectors.ToDictionary(i => i.Engine);
    }

    public ISchemaIntrospector Resolve(DatabaseEngine engine) =>
        _byEngine.TryGetValue(engine, out var introspector)
            ? introspector
            : throw new NotSupportedException($"No hay ISchemaIntrospector registrado para el motor '{engine}'.");
}
