namespace SchemaScout.Domain.TypeSystem;

/// <summary>
/// Una fila de la tabla de mapeo de un dialecto. La tabla se expone para que los tests
/// verifiquen exhaustividad y para documentar la política de cada tipo nativo.
/// </summary>
/// <param name="NativeTypeName">Nombre del tipo tal como lo reporta el catálogo, en minúsculas.</param>
/// <param name="CanonicalType">Tipo canónico resultante.</param>
/// <param name="Policy">Política declarada para este tipo.</param>
/// <param name="Note">Motivo de la pérdida o de la restricción; null solo si la política es Exact.</param>
public sealed record TypeMappingEntry(
    string NativeTypeName,
    CanonicalDataType CanonicalType,
    MappingPolicy Policy,
    string? Note = null);
