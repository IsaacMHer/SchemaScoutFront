using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Puerto de normalización de tipos: una implementación por dialecto. El mapeo es total —
/// un tipo desconocido produce un descriptor con política Unsupported, nunca una excepción.
/// </summary>
public interface ITypeMapper
{
    DatabaseEngine Engine { get; }

    /// <summary>
    /// Normaliza una lectura del catálogo. Siempre devuelve descriptor: los tipos fuera de
    /// la tabla de mapeo salen como Unsupported con el motivo en la nota.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="native"/> es null.</exception>
    TypeDescriptor Map(NativeTypeSpec native);

    /// <summary>Tabla de mapeo del dialecto, explícita y verificable en tests.</summary>
    IReadOnlyCollection<TypeMappingEntry> MappingTable { get; }
}
