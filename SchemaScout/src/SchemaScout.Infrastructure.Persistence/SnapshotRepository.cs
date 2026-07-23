using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;
using NpgsqlTypes;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Adaptador Dapper + COPY binario de <see cref="ISnapshotRepository"/>. <see cref="SaveAsync"/>
/// escribe la fotografía completa en una única transacción: el encabezado <c>schema_snapshot</c>
/// nace en <c>capturing</c> y sube a <c>complete</c> al final — como todo ocurre en la misma
/// transacción, ningún lector externo observa jamás el estado intermedio (aislamiento estándar de
/// PostgreSQL); el campo se mantiene igual por si una futura captura streaming lo necesita a
/// través de varias transacciones. Todas las tablas hijas (potencialmente miles de columnas, §3
/// arquitectura) se cargan vía <see cref="NpgsqlBinaryImporter"/>, no INSERT fila por fila.
/// </summary>
public sealed class SnapshotRepository(NpgsqlDataSource dataSource) : ISnapshotRepository
{
    public async Task<Guid> SaveAsync(SchemaSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var snapshotId = Guid.NewGuid();
        var tableIds = new Dictionary<QualifiedTableName, Guid>();
        var tableHashById = new Dictionary<QualifiedTableName, byte[]>();
        var columnHashesByTable = new Dictionary<QualifiedTableName, Dictionary<string, byte[]>>();
        var contentEntries = new List<(string QualifiedName, byte[] TableHash)>();

        // Pre-cómputo puro (sin I/O): hashes canónicos por objeto (ADR-001) y del contenido completo.
        foreach (var table in snapshot.Tables)
        {
            var columnHashes = table.Columns.ToDictionary(c => c.Name, CanonicalHasher.HashColumn);
            columnHashesByTable[table.Name] = columnHashes;

            var tableHash = CanonicalHasher.HashTable(table, columnHashes);
            tableHashById[table.Name] = tableHash;
            contentEntries.Add((table.Name.ToString(), tableHash));
            tableIds[table.Name] = Guid.NewGuid();
        }

        var contentHash = CanonicalHasher.HashSnapshotContent(
            contentEntries.OrderBy(e => e.QualifiedName, StringComparer.Ordinal));

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        const string insertHeaderSql = """
            INSERT INTO schema_snapshot (id, data_source_id, captured_at, engine_version, model_version, content_hash, status)
            VALUES (@Id, @DataSourceId, @CapturedAt, @EngineVersion, @ModelVersion, @ContentHash, 'capturing')
            """;

        await connection.ExecuteAsync(new CommandDefinition(insertHeaderSql, new
        {
            Id = snapshotId,
            snapshot.DataSourceId,
            snapshot.CapturedAt,
            snapshot.EngineVersion,
            snapshot.ModelVersion,
            ContentHash = contentHash
        }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

        await CopyTablesAsync(connection, snapshotId, snapshot.Tables, tableIds, tableHashById, cancellationToken).ConfigureAwait(false);
        await CopyColumnsAsync(connection, snapshot.Tables, tableIds, columnHashesByTable, cancellationToken).ConfigureAwait(false);
        await CopyIndexesAsync(connection, snapshot.Tables, tableIds, cancellationToken).ConfigureAwait(false);
        await CopyForeignKeysAsync(connection, snapshotId, snapshot.ForeignKeys, cancellationToken).ConfigureAwait(false);
        await CopyGapsAsync(connection, snapshotId, snapshot.Gaps, cancellationToken).ConfigureAwait(false);

        const string completeSql = "UPDATE schema_snapshot SET status = 'complete' WHERE id = @Id";
        await connection.ExecuteAsync(new CommandDefinition(
            completeSql, new { Id = snapshotId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return snapshotId;
    }

    public async Task<SchemaSnapshot?> GetAsync(Guid snapshotId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var header = await connection.QuerySingleOrDefaultAsync<SnapshotHeaderRow>(new CommandDefinition(
            """
            SELECT id AS "Id", data_source_id AS "DataSourceId", captured_at AS "CapturedAt",
                   engine_version AS "EngineVersion", status AS "Status"
            FROM schema_snapshot WHERE id = @Id
            """,
            new { Id = snapshotId }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        // Solo un snapshot 'complete' es internamente consistente; uno abandonado en 'capturing' no se rehidrata.
        if (header is null || header.Status != "complete")
        {
            return null;
        }

        var tableRows = (await connection.QueryAsync<SnapshotTableRow>(new CommandDefinition(
            """
            SELECT id AS "Id", schema_name AS "SchemaName", table_name AS "TableName", object_kind AS "ObjectKind",
                   owner_name AS "OwnerName", table_comment AS "TableComment", native_object_id AS "NativeObjectId",
                   row_count_est AS "RowCountEst"
            FROM snapshot_table WHERE snapshot_id = @Id
            """,
            new { Id = snapshotId }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var tableIds = tableRows.Select(t => t.Id).ToArray();

        var columnRows = (await connection.QueryAsync<SnapshotColumnRow>(new CommandDefinition(
            """
            SELECT table_id AS "TableId", ordinal AS "Ordinal", column_name AS "ColumnName", native_type AS "NativeType",
                   normalized_type AS "NormalizedType", mapping_policy AS "MappingPolicy", mapping_note AS "MappingNote",
                   type_facets::text AS "TypeFacets", collation_name AS "CollationName", max_length AS "MaxLength",
                   numeric_precision AS "NumericPrecision", numeric_scale AS "NumericScale", is_nullable AS "IsNullable",
                   is_auto_increment AS "IsAutoIncrement", is_computed AS "IsComputed", column_comment AS "ColumnComment",
                   default_expr AS "DefaultExpr", native_object_id AS "NativeObjectId"
            FROM snapshot_column WHERE table_id = ANY(@TableIds)
            """,
            new { TableIds = tableIds }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var indexRows = (await connection.QueryAsync<SnapshotIndexRow>(new CommandDefinition(
            """
            SELECT table_id AS "TableId", index_name AS "IndexName", is_unique AS "IsUnique",
                   is_primary_key AS "IsPrimaryKey", is_clustered AS "IsClustered", columns::text AS "Columns"
            FROM snapshot_index WHERE table_id = ANY(@TableIds)
            """,
            new { TableIds = tableIds }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var fkRows = (await connection.QueryAsync<SnapshotForeignKeyRow>(new CommandDefinition(
            """
            SELECT id AS "Id", constraint_name AS "ConstraintName", child_schema AS "ChildSchema", child_table AS "ChildTable",
                   parent_schema AS "ParentSchema", parent_table AS "ParentTable", on_delete AS "OnDelete", on_update AS "OnUpdate"
            FROM snapshot_foreign_key WHERE snapshot_id = @Id
            """,
            new { Id = snapshotId }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var fkIds = fkRows.Select(f => f.Id).ToArray();
        var fkColumnRows = fkIds.Length == 0
            ? []
            : (await connection.QueryAsync<SnapshotForeignKeyColumnRow>(new CommandDefinition(
                """
                SELECT foreign_key_id AS "ForeignKeyId", position AS "Position",
                       child_column AS "ChildColumn", parent_column AS "ParentColumn"
                FROM snapshot_foreign_key_column WHERE foreign_key_id = ANY(@FkIds)
                """,
                new { FkIds = fkIds }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var gapRows = (await connection.QueryAsync<SnapshotGapRow>(new CommandDefinition(
            """SELECT catalog_name AS "Catalog", impact AS "Impact", reason AS "Reason" FROM snapshot_catalog_gap WHERE snapshot_id = @Id""",
            new { Id = snapshotId }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var columnsByTable = columnRows.GroupBy(c => c.TableId).ToDictionary(g => g.Key, g => g.ToList());
        var indexesByTable = indexRows.GroupBy(i => i.TableId).ToDictionary(g => g.Key, g => g.ToList());
        var fkColumnsByFk = fkColumnRows.GroupBy(c => c.ForeignKeyId).ToDictionary(g => g.Key, g => g.ToList());

        var tables = new List<TableDef>(tableRows.Count);
        foreach (var tableRow in tableRows)
        {
            var columns = columnsByTable.TryGetValue(tableRow.Id, out var cRows) ? cRows : [];
            var indexes = BuildIndexes(indexesByTable.TryGetValue(tableRow.Id, out var iRows) ? iRows : []);

            tables.Add(new TableDef
            {
                Name = new QualifiedTableName(tableRow.SchemaName, tableRow.TableName),
                Kind = tableRow.ObjectKind == "view" ? TableKind.View : TableKind.Table,
                Owner = tableRow.OwnerName,
                Comment = tableRow.TableComment,
                NativeObjectId = tableRow.NativeObjectId,
                RowCountEstimate = tableRow.RowCountEst,
                Columns = columns.OrderBy(c => c.Ordinal).Select(BuildColumn).ToList(),
                PrimaryKey = indexes.FirstOrDefault(i => i.IsPrimaryKey),
                Indexes = indexes.Where(i => !i.IsPrimaryKey).ToList()
            });
        }

        var foreignKeys = fkRows.Select(fk => new DeclaredForeignKey
        {
            ConstraintName = fk.ConstraintName,
            ChildTable = new QualifiedTableName(fk.ChildSchema, fk.ChildTable),
            ParentTable = new QualifiedTableName(fk.ParentSchema, fk.ParentTable),
            OnDelete = fk.OnDelete,
            OnUpdate = fk.OnUpdate,
            Columns = (fkColumnsByFk.TryGetValue(fk.Id, out var pairs) ? pairs : [])
                .OrderBy(p => p.Position)
                .Select(p => new ForeignKeyColumnPair(p.Position, p.ChildColumn, p.ParentColumn))
                .ToList()
        }).ToList();

        var gaps = gapRows.Select(g => new CatalogGap(g.Catalog, g.Impact, g.Reason)).ToList();

        // Re-valida las invariantes de consistencia interna al reconstruir (SchemaSnapshot.Create):
        // una fotografía corrupta en la base se detecta aquí, no en mitad de un caso de uso.
        return SchemaSnapshot.Create(header.DataSourceId, header.EngineVersion, header.CapturedAt, tables, foreignKeys, gaps);
    }

    public async Task<Guid?> GetLatestIdAsync(Guid dataSourceId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id FROM schema_snapshot
            WHERE data_source_id = @DataSourceId AND status = 'complete'
            ORDER BY captured_at DESC
            LIMIT 1
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QuerySingleOrDefaultAsync<Guid?>(
            new CommandDefinition(sql, new { DataSourceId = dataSourceId }, cancellationToken: cancellationToken))
            .ConfigureAwait(false);
    }

    // --- COPY binario --------------------------------------------------------------------

    private static async Task CopyTablesAsync(
        NpgsqlConnection connection,
        Guid snapshotId,
        IReadOnlyList<TableDef> tables,
        IReadOnlyDictionary<QualifiedTableName, Guid> tableIds,
        IReadOnlyDictionary<QualifiedTableName, byte[]> tableHashes,
        CancellationToken cancellationToken)
    {
        if (tables.Count == 0)
        {
            return;
        }

        const string copySql = """
            COPY snapshot_table (id, snapshot_id, schema_name, table_name, object_kind, owner_name, table_comment, object_hash, native_object_id, row_count_est)
            FROM STDIN (FORMAT BINARY)
            """;

        await using var writer = await connection.BeginBinaryImportAsync(copySql, cancellationToken).ConfigureAwait(false);

        foreach (var table in tables)
        {
            await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(tableIds[table.Name], NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(snapshotId, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(table.Name.Schema, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(table.Name.Name, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(table.Kind.ToString().ToLowerInvariant(), NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await WriteNullableStringAsync(writer, table.Owner, cancellationToken).ConfigureAwait(false);
            await WriteNullableStringAsync(writer, table.Comment, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(tableHashes[table.Name], NpgsqlDbType.Bytea, cancellationToken).ConfigureAwait(false);
            await WriteNullableStringAsync(writer, table.NativeObjectId, cancellationToken).ConfigureAwait(false);
            await WriteNullableAsync(writer, table.RowCountEstimate, NpgsqlDbType.Bigint, cancellationToken).ConfigureAwait(false);
        }

        await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task CopyColumnsAsync(
        NpgsqlConnection connection,
        IReadOnlyList<TableDef> tables,
        IReadOnlyDictionary<QualifiedTableName, Guid> tableIds,
        IReadOnlyDictionary<QualifiedTableName, Dictionary<string, byte[]>> columnHashesByTable,
        CancellationToken cancellationToken)
    {
        if (tables.Sum(t => t.Columns.Count) == 0)
        {
            return;
        }

        const string copySql = """
            COPY snapshot_column (id, table_id, ordinal, column_name, native_type, normalized_type, mapping_policy,
                mapping_note, type_facets, collation_name, max_length, numeric_precision, numeric_scale, is_nullable,
                is_primary_key, is_auto_increment, is_computed, column_comment, default_expr, object_hash, native_object_id)
            FROM STDIN (FORMAT BINARY)
            """;

        await using var writer = await connection.BeginBinaryImportAsync(copySql, cancellationToken).ConfigureAwait(false);

        foreach (var table in tables)
        {
            var columnHashes = columnHashesByTable[table.Name];
            var tableId = tableIds[table.Name];
            var primaryKeyColumns = table.PrimaryKey?.Columns.Select(c => c.ColumnName).ToHashSet(StringComparer.Ordinal)
                ?? [];

            foreach (var column in table.Columns)
            {
                var type = column.Type;

                await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(Guid.NewGuid(), NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(tableId, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(column.Ordinal, NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(column.Name, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(type.NativeType, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(SnapshotTypeMapping.ToNormalizedTypeString(type.CanonicalType), NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(SnapshotTypeMapping.ToMappingPolicyString(type.Policy), NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                await WriteNullableStringAsync(writer, type.PolicyNote, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(SnapshotTypeMapping.SerializeFacets(type.Facets), NpgsqlDbType.Jsonb, cancellationToken).ConfigureAwait(false);
                await WriteNullableStringAsync(writer, type.Facets.CollationName, cancellationToken).ConfigureAwait(false);
                await WriteNullableAsync(writer, type.MaxLength, NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
                await WriteNullableAsync(writer, type.Precision, NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
                await WriteNullableAsync(writer, type.Scale, NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(column.IsNullable, NpgsqlDbType.Boolean, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(primaryKeyColumns.Contains(column.Name), NpgsqlDbType.Boolean, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(column.IsAutoIncrement, NpgsqlDbType.Boolean, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(column.IsComputed, NpgsqlDbType.Boolean, cancellationToken).ConfigureAwait(false);
                await WriteNullableStringAsync(writer, column.Comment, cancellationToken).ConfigureAwait(false);
                await WriteNullableStringAsync(writer, column.DefaultExpression, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(columnHashes[column.Name], NpgsqlDbType.Bytea, cancellationToken).ConfigureAwait(false);
                await WriteNullableStringAsync(writer, column.NativeObjectId, cancellationToken).ConfigureAwait(false);
            }
        }

        await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task CopyIndexesAsync(
        NpgsqlConnection connection,
        IReadOnlyList<TableDef> tables,
        IReadOnlyDictionary<QualifiedTableName, Guid> tableIds,
        CancellationToken cancellationToken)
    {
        var entries = tables.SelectMany(t => AllIndexesOf(t).Select(ix => (Table: t, Index: ix))).ToList();
        if (entries.Count == 0)
        {
            return;
        }

        const string copySql = """
            COPY snapshot_index (id, table_id, index_name, is_unique, is_primary_key, is_clustered, columns)
            FROM STDIN (FORMAT BINARY)
            """;

        await using var writer = await connection.BeginBinaryImportAsync(copySql, cancellationToken).ConfigureAwait(false);

        foreach (var (table, index) in entries)
        {
            var columnsJson = JsonSerializer.Serialize(index.Columns
                .OrderBy(c => c.Position)
                .Select(c => new IndexColumnJson { Name = c.ColumnName, Position = c.Position, Descending = c.IsDescending }));

            await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(Guid.NewGuid(), NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(tableIds[table.Name], NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(index.Name, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(index.IsUnique, NpgsqlDbType.Boolean, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(index.IsPrimaryKey, NpgsqlDbType.Boolean, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(index.IsClustered, NpgsqlDbType.Boolean, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(columnsJson, NpgsqlDbType.Jsonb, cancellationToken).ConfigureAwait(false);
        }

        await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static IEnumerable<IndexDef> AllIndexesOf(TableDef table) =>
        table.PrimaryKey is null ? table.Indexes : new[] { table.PrimaryKey }.Concat(table.Indexes);

    private static async Task CopyForeignKeysAsync(
        NpgsqlConnection connection, Guid snapshotId, IReadOnlyList<DeclaredForeignKey> foreignKeys, CancellationToken cancellationToken)
    {
        if (foreignKeys.Count == 0)
        {
            return;
        }

        var entries = foreignKeys.Select(fk => (Fk: fk, Id: Guid.NewGuid())).ToList();

        const string fkSql = """
            COPY snapshot_foreign_key (id, snapshot_id, constraint_name, child_schema, child_table, parent_schema, parent_table, on_delete, on_update)
            FROM STDIN (FORMAT BINARY)
            """;

        await using (var writer = await connection.BeginBinaryImportAsync(fkSql, cancellationToken).ConfigureAwait(false))
        {
            foreach (var (fk, id) in entries)
            {
                await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(id, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(snapshotId, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(fk.ConstraintName, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(fk.ChildTable.Schema, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(fk.ChildTable.Name, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(fk.ParentTable.Schema, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(fk.ParentTable.Name, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                await WriteNullableStringAsync(writer, fk.OnDelete, cancellationToken).ConfigureAwait(false);
                await WriteNullableStringAsync(writer, fk.OnUpdate, cancellationToken).ConfigureAwait(false);
            }

            await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }

        const string fkColumnsSql = """
            COPY snapshot_foreign_key_column (foreign_key_id, position, child_column, parent_column)
            FROM STDIN (FORMAT BINARY)
            """;

        await using (var writer = await connection.BeginBinaryImportAsync(fkColumnsSql, cancellationToken).ConfigureAwait(false))
        {
            foreach (var (fk, id) in entries)
            {
                foreach (var pair in fk.Columns)
                {
                    await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
                    await writer.WriteAsync(id, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                    await writer.WriteAsync(pair.Position, NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
                    await writer.WriteAsync(pair.ChildColumn, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                    await writer.WriteAsync(pair.ParentColumn, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                }
            }

            await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task CopyGapsAsync(
        NpgsqlConnection connection, Guid snapshotId, IReadOnlyList<CatalogGap> gaps, CancellationToken cancellationToken)
    {
        if (gaps.Count == 0)
        {
            return;
        }

        const string copySql = """
            COPY snapshot_catalog_gap (id, snapshot_id, catalog_name, impact, reason)
            FROM STDIN (FORMAT BINARY)
            """;

        await using var writer = await connection.BeginBinaryImportAsync(copySql, cancellationToken).ConfigureAwait(false);

        foreach (var gap in gaps)
        {
            await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(Guid.NewGuid(), NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(snapshotId, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(gap.Catalog, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(gap.Impact, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(gap.Reason, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
        }

        await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteNullableStringAsync(NpgsqlBinaryImporter writer, string? value, CancellationToken cancellationToken)
    {
        if (value is null)
        {
            await writer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await writer.WriteAsync(value, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task WriteNullableAsync<T>(NpgsqlBinaryImporter writer, T? value, NpgsqlDbType type, CancellationToken cancellationToken)
        where T : struct
    {
        if (value.HasValue)
        {
            await writer.WriteAsync(value.Value, type, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await writer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    // --- reconstrucción -------------------------------------------------------------------

    private static ColumnDef BuildColumn(SnapshotColumnRow row) => new()
    {
        Name = row.ColumnName,
        Ordinal = row.Ordinal,
        Type = RebuildType(row),
        DefaultExpression = row.DefaultExpr,
        IsAutoIncrement = row.IsAutoIncrement,
        IsComputed = row.IsComputed,
        Comment = row.ColumnComment,
        NativeObjectId = row.NativeObjectId
    };

    private static TypeDescriptor RebuildType(SnapshotColumnRow row)
    {
        var facets = SnapshotTypeMapping.DeserializeFacets(row.TypeFacets, row.CollationName);

        var native = new NativeTypeSpec
        {
            TypeName = row.NativeType,
            RawDeclaration = row.NativeType,
            MaxLength = row.MaxLength,
            Precision = row.NumericPrecision,
            Scale = row.NumericScale,
            IsNullable = row.IsNullable,
            IsUnsigned = facets.IsUnsigned,
            CollationName = row.CollationName,
            EnumMembers = facets.EnumMembers,
            ElementTypeName = facets.ArrayElementNativeType,
            UnderlyingTypeName = facets.UnderlyingNativeType
        };

        return new TypeDescriptor
        {
            CanonicalType = SnapshotTypeMapping.ToCanonicalDataType(row.NormalizedType),
            Native = native,
            Policy = SnapshotTypeMapping.ToMappingPolicy(row.MappingPolicy),
            PolicyNote = row.MappingNote,
            MaxLength = row.MaxLength,
            Precision = row.NumericPrecision,
            Scale = row.NumericScale,
            IsNullable = row.IsNullable,
            Facets = facets
        };
    }

    private static List<IndexDef> BuildIndexes(IReadOnlyList<SnapshotIndexRow> rows) => rows.Select(row =>
    {
        var columns = JsonSerializer.Deserialize<List<IndexColumnJson>>(row.Columns) ?? [];
        return new IndexDef
        {
            Name = row.IndexName,
            IsUnique = row.IsUnique,
            IsPrimaryKey = row.IsPrimaryKey,
            IsClustered = row.IsClustered,
            Columns = columns.OrderBy(c => c.Position)
                .Select(c => new IndexColumn(c.Name, c.Position, c.Descending))
                .ToList()
        };
    }).ToList();

    // --- filas Dapper y DTO de columns jsonb -----------------------------------------------

    private sealed class IndexColumnJson
    {
        [JsonPropertyName("name")] public required string Name { get; init; }
        [JsonPropertyName("position")] public required int Position { get; init; }
        [JsonPropertyName("descending")] public required bool Descending { get; init; }
    }

    private sealed class SnapshotHeaderRow
    {
        public Guid Id { get; init; }
        public Guid DataSourceId { get; init; }
        public DateTimeOffset CapturedAt { get; init; }
        public string EngineVersion { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
    }

    private sealed class SnapshotTableRow
    {
        public Guid Id { get; init; }
        public string SchemaName { get; init; } = string.Empty;
        public string TableName { get; init; } = string.Empty;
        public string ObjectKind { get; init; } = string.Empty;
        public string? OwnerName { get; init; }
        public string? TableComment { get; init; }
        public string? NativeObjectId { get; init; }
        public long? RowCountEst { get; init; }
    }

    private sealed class SnapshotColumnRow
    {
        public Guid TableId { get; init; }
        public int Ordinal { get; init; }
        public string ColumnName { get; init; } = string.Empty;
        public string NativeType { get; init; } = string.Empty;
        public string NormalizedType { get; init; } = string.Empty;
        public string MappingPolicy { get; init; } = string.Empty;
        public string? MappingNote { get; init; }
        public string TypeFacets { get; init; } = "{}";
        public string? CollationName { get; init; }
        public int? MaxLength { get; init; }
        public int? NumericPrecision { get; init; }
        public int? NumericScale { get; init; }
        public bool IsNullable { get; init; }
        public bool IsAutoIncrement { get; init; }
        public bool IsComputed { get; init; }
        public string? ColumnComment { get; init; }
        public string? DefaultExpr { get; init; }
        public string? NativeObjectId { get; init; }
    }

    private sealed class SnapshotIndexRow
    {
        public Guid TableId { get; init; }
        public string IndexName { get; init; } = string.Empty;
        public bool IsUnique { get; init; }
        public bool IsPrimaryKey { get; init; }
        public bool IsClustered { get; init; }
        public string Columns { get; init; } = "[]";
    }

    private sealed class SnapshotForeignKeyRow
    {
        public Guid Id { get; init; }
        public string ConstraintName { get; init; } = string.Empty;
        public string ChildSchema { get; init; } = string.Empty;
        public string ChildTable { get; init; } = string.Empty;
        public string ParentSchema { get; init; } = string.Empty;
        public string ParentTable { get; init; } = string.Empty;
        public string? OnDelete { get; init; }
        public string? OnUpdate { get; init; }
    }

    private sealed class SnapshotForeignKeyColumnRow
    {
        public Guid ForeignKeyId { get; init; }
        public int Position { get; init; }
        public string ChildColumn { get; init; } = string.Empty;
        public string ParentColumn { get; init; } = string.Empty;
    }

    private sealed class SnapshotGapRow
    {
        public string Catalog { get; init; } = string.Empty;
        public string Impact { get; init; } = string.Empty;
        public string Reason { get; init; } = string.Empty;
    }
}
