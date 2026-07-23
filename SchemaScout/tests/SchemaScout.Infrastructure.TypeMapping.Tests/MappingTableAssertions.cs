using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Infrastructure.TypeMapping.Tests;

internal static class MappingTableAssertions
{
    /// <summary>
    /// Verifica que la teoría de mapeo cubre exactamente la tabla del dialecto: si alguien
    /// añade una fila sin test (o borra un tipo sin quitar el test), esto falla.
    /// </summary>
    public static void AssertTheoryCoversEveryRow(ITypeMapper mapper, IEnumerable<object[]> theoryData)
    {
        var declared = mapper.MappingTable.Select(e => e.NativeTypeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tested = theoryData.Select(row => (string)row[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var untested = declared.Except(tested, StringComparer.OrdinalIgnoreCase).Order().ToArray();
        var unknown = tested.Except(declared, StringComparer.OrdinalIgnoreCase).Order().ToArray();

        Assert.True(untested.Length == 0, $"Filas de la tabla sin test: {string.Join(", ", untested)}");
        Assert.True(unknown.Length == 0, $"Tests de tipos que ya no están en la tabla: {string.Join(", ", unknown)}");
    }

    public static TypeDescriptor Map(this ITypeMapper mapper, string typeName) =>
        mapper.Map(new NativeTypeSpec { TypeName = typeName });
}
