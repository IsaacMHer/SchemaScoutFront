namespace SchemaScout.Domain.Model;

/// <summary>
/// Parte del catálogo que la captura no pudo leer. El snapshot se completa igualmente y
/// declara el hueco: un usuario de solo lectura sin permiso sobre un catálogo secundario
/// degrada la captura, no la aborta (ADR-006).
/// </summary>
/// <param name="Catalog">Qué se intentaba leer ('indexes', 'row_counts', 'column_comments'...).</param>
/// <param name="Impact">Consecuencia para las fases posteriores, en vocabulario de dominio.</param>
/// <param name="Reason">Mensaje del motor, sin credenciales.</param>
public sealed record CatalogGap(string Catalog, string Impact, string Reason);
