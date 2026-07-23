using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Ports;

/// <summary>Elige la implementación de <see cref="ISchemaIntrospector"/> para el motor de una fuente concreta (una implementación por motor, §6.1 arquitectura).</summary>
public interface ISchemaIntrospectorResolver
{
    /// <exception cref="NotSupportedException">No hay introspector registrado para el motor.</exception>
    ISchemaIntrospector Resolve(DatabaseEngine engine);
}
