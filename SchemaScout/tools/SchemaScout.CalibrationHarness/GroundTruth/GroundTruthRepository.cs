using Dapper;
using Npgsql;

namespace SchemaScout.CalibrationHarness.GroundTruth;

/// <summary>Lee harness.ground_truth_relaciones directamente: es metadata del harness, no del ERP,
/// así que no pasa por ISchemaIntrospector (ese apunta solo a erp_legacy).</summary>
public static class GroundTruthRepository
{
    public static async Task<IReadOnlyList<GroundTruthRelationship>> LoadAsync(
        string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        const string sql = """
            SELECT tabla_hija    AS "TablaHija",
                   columna_hija  AS "ColumnaHija",
                   tabla_padre   AS "TablaPadre",
                   columna_padre AS "ColumnaPadre",
                   es_nullable   AS "EsNullable",
                   tipo_relacion AS "TipoRelacion",
                   nota          AS "Nota"
            FROM harness.ground_truth_relaciones
            ORDER BY id
            """;

        var rows = await connection.QueryAsync<GroundTruthRelationship>(
            new CommandDefinition(sql, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.ToList();
    }
}
