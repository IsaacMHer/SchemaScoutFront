using SchemaScout.Domain.Model;

namespace SchemaScout.CalibrationHarness.GroundTruth;

/// <summary>Una fila de harness.ground_truth_relaciones (db/seed-legacy-erp-mx.sql, sección 13).</summary>
public sealed record GroundTruthRelationship(
    string TablaHija,
    string ColumnaHija,
    string TablaPadre,
    string ColumnaPadre,
    bool EsNullable,
    string TipoRelacion,
    string? Nota)
{
    /// <summary>Las 40 tablas del ERP sintético viven todas en erp_legacy (db/seed-legacy-erp-mx.sql).</summary>
    public const string Schema = "erp_legacy";

    public ColumnRef Child => new(Schema, TablaHija, ColumnaHija);

    public ColumnRef Parent => new(Schema, TablaPadre, ColumnaPadre);
}
