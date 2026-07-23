using System.Data.Common;
using Dapper;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Introspection;

/// <summary>
/// Mecánica común de los tres introspectores: apertura de la sesión de solo lectura,
/// ejecución de consultas con timeout y cancelación, degradación con gracia de los catálogos
/// de enriquecimiento y ensamblado del snapshot.
/// </summary>
public abstract class SchemaIntrospectorBase(ISecretStore secretStore, ITypeMapper typeMapper) : ISchemaIntrospector
{
    private readonly ISecretStore _secretStore = secretStore;
    private readonly ITypeMapper _typeMapper = typeMapper;

    public abstract DatabaseEngine Engine { get; }

    public async Task<EngineCapabilities> ProbeAsync(DataSourceRef dataSource, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        await using var connection = await OpenAsync(dataSource, IntrospectionOptions.Default, cancellationToken)
            .ConfigureAwait(false);

        return await ProbeCoreAsync(connection, IntrospectionOptions.Default, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SchemaSnapshot> CaptureSnapshotAsync(
        DataSourceRef dataSource,
        IntrospectionOptions options,
        IProgress<IntrospectionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(options);

        var gaps = new List<CatalogGap>();
        await using var connection = await OpenAsync(dataSource, options, cancellationToken).ConfigureAwait(false);

        var engineVersion = await ReadEngineVersionAsync(connection, options, cancellationToken).ConfigureAwait(false);

        // Catálogos esenciales: sin ellos no hay fotografía, así que su fallo se propaga.
        progress?.Report(new IntrospectionProgress("tables", 0, 0));
        var tables = await ReadEssentialAsync("tables", () => ReadTablesAsync(connection, options, cancellationToken))
            .ConfigureAwait(false);

        if (!options.IncludeViews)
        {
            tables = tables.Where(t => !t.IsView).ToList();
        }

        progress?.Report(new IntrospectionProgress("columns", 0, tables.Count));
        var columns = await ReadEssentialAsync("columns", () => ReadColumnsAsync(connection, options, cancellationToken))
            .ConfigureAwait(false);

        // Catálogos de enriquecimiento: su ausencia degrada la captura y se reporta.
        progress?.Report(new IntrospectionProgress("indexes", 0, tables.Count));
        var indexes = await ReadOptionalAsync(
            gaps, "indexes",
            "Sin índices no se conocen las columnas únicas: la inferencia pierde la poda por cardinalidad (ADR-007).",
            () => ReadIndexesAsync(connection, options, cancellationToken)).ConfigureAwait(false);

        progress?.Report(new IntrospectionProgress("foreign_keys", 0, tables.Count));
        var foreignKeys = await ReadOptionalAsync(
            gaps, "foreign_keys",
            "Sin FKs declaradas, relaciones reales aparecerán como hipótesis a revisar en vez de como hechos.",
            () => ReadForeignKeysAsync(connection, options, cancellationToken)).ConfigureAwait(false);

        var rowCounts = options.CollectRowCountEstimates
            ? await ReadOptionalAsync(
                gaps, "row_counts",
                "Sin estimaciones de filas, el presupuesto de muestreo no puede priorizar tablas (ADR-009).",
                () => ReadRowCountEstimatesAsync(connection, options, cancellationToken)).ConfigureAwait(false)
            : [];

        var comments = options.CollectComments
            ? await ReadOptionalAsync(
                gaps, "comments",
                "Sin comentarios se pierde una señal de nombres para la inferencia; no afecta a la corrección.",
                () => ReadCommentsAsync(connection, options, cancellationToken)).ConfigureAwait(false)
            : new CatalogComments();

        var snapshot = Assemble(dataSource, engineVersion, tables, columns, indexes, foreignKeys, rowCounts, comments, gaps);
        progress?.Report(new IntrospectionProgress("complete", tables.Count, tables.Count));

        return snapshot;
    }

    // --- Puntos de extensión por dialecto -------------------------------------------------

    protected abstract DbConnection CreateConnection(string connectionString);

    /// <summary>Fija la sesión como de solo lectura donde el motor lo permite (ADR-006, capa 2).</summary>
    protected abstract Task ApplyReadOnlySessionAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken);

    protected abstract Task<EngineCapabilities> ProbeCoreAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken);

    protected abstract Task<string> ReadEngineVersionAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken);

    protected abstract Task<IReadOnlyList<TableRow>> ReadTablesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken);

    protected abstract Task<IReadOnlyList<ColumnRow>> ReadColumnsAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken);

    protected abstract Task<IReadOnlyList<IndexRow>> ReadIndexesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken);

    protected abstract Task<IReadOnlyList<ForeignKeyRow>> ReadForeignKeysAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken);

    protected abstract Task<IReadOnlyList<RowCountRow>> ReadRowCountEstimatesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken);

    /// <summary>Comentarios de tablas y columnas cuando el motor los guarda en un catálogo aparte.</summary>
    protected virtual Task<CatalogComments> ReadCommentsAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
        => Task.FromResult(new CatalogComments());

    // --- Utilidades para los dialectos ----------------------------------------------------

    protected static CommandDefinition Command(string sql, object? parameters, IntrospectionOptions options, CancellationToken cancellationToken)
        => new(sql, parameters, commandTimeout: (int)options.QueryTimeout.TotalSeconds, cancellationToken: cancellationToken);

    protected static async Task<IReadOnlyList<T>> QueryAsync<T>(
        DbConnection connection, string sql, object? parameters, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var rows = await connection.QueryAsync<T>(Command(sql, parameters, options, cancellationToken)).ConfigureAwait(false);
        return rows.ToList();
    }

    /// <summary>Cláusula de filtrado de esquemas; siempre parametrizada y omitida si no hay filtro.</summary>
    protected static string SchemaFilter(string column, IntrospectionOptions options)
    {
        var clauses = new List<string>();

        if (options.IncludedSchemas.Count > 0)
        {
            clauses.Add($"{column} IN @includedSchemas");
        }

        if (options.ExcludedSchemas.Count > 0)
        {
            clauses.Add($"{column} NOT IN @excludedSchemas");
        }

        return clauses.Count == 0 ? string.Empty : " AND " + string.Join(" AND ", clauses);
    }

    protected static object SchemaParameters(IntrospectionOptions options) => new
    {
        includedSchemas = options.IncludedSchemas.ToArray(),
        excludedSchemas = options.ExcludedSchemas.ToArray()
    };

    // --- Lectura con y sin degradación ----------------------------------------------------

    private static async Task<List<T>> ReadEssentialAsync<T>(string catalog, Func<Task<IReadOnlyList<T>>> read)
    {
        try
        {
            return (await read().ConfigureAwait(false)).ToList();
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            throw new CatalogUnavailableException(catalog, ex.Message);
        }
    }

    /// <summary>
    /// Ejecuta una lectura de enriquecimiento. Un fallo de permisos o de catálogo se anota como
    /// hueco y devuelve vacío; la cancelación del llamante sí se propaga.
    /// </summary>
    private static async Task<List<T>> ReadOptionalAsync<T>(
        List<CatalogGap> gaps, string catalog, string impact, Func<Task<IReadOnlyList<T>>> read)
    {
        try
        {
            return (await read().ConfigureAwait(false)).ToList();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            gaps.Add(new CatalogGap(catalog, impact, ex.Message));
            return [];
        }
    }

    private static async Task<CatalogComments> ReadOptionalAsync(
        List<CatalogGap> gaps, string catalog, string impact, Func<Task<CatalogComments>> read)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            gaps.Add(new CatalogGap(catalog, impact, ex.Message));
            return new CatalogComments();
        }
    }

    private async Task<DbConnection> OpenAsync(DataSourceRef dataSource, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var resolved = await _secretStore.ResolveAsync(dataSource, cancellationToken).ConfigureAwait(false);

        if (resolved.Engine != Engine)
        {
            throw new InvalidOperationException(
                $"La fuente está registrada como {resolved.Engine} y este introspector es de {Engine}.");
        }

        var connection = CreateConnection(resolved.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ApplyReadOnlySessionAsync(connection, options, cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // --- Ensamblado -----------------------------------------------------------------------

    private SchemaSnapshot Assemble(
        DataSourceRef dataSource,
        string engineVersion,
        IReadOnlyList<TableRow> tables,
        IReadOnlyList<ColumnRow> columns,
        IReadOnlyList<IndexRow> indexes,
        IReadOnlyList<ForeignKeyRow> foreignKeys,
        IReadOnlyList<RowCountRow> rowCounts,
        CatalogComments comments,
        IReadOnlyList<CatalogGap> gaps)
    {
        var columnsByTable = columns
            .GroupBy(c => new QualifiedTableName(c.SchemaName, c.TableName))
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.NativeOrdinal).ToList());

        var indexesByTable = indexes
            .GroupBy(i => new QualifiedTableName(i.SchemaName, i.TableName))
            .ToDictionary(g => g.Key, g => g.ToList());

        var rowCountByTable = rowCounts
            .GroupBy(r => new QualifiedTableName(r.SchemaName, r.TableName))
            .ToDictionary(g => g.Key, g => g.First().RowCountEstimate);

        var tableDefs = new List<TableDef>(tables.Count);

        foreach (var table in tables)
        {
            var name = new QualifiedTableName(table.SchemaName, table.Name);
            var tableColumns = columnsByTable.TryGetValue(name, out var raw) ? raw : [];
            var builtIndexes = indexesByTable.TryGetValue(name, out var indexRows) ? BuildIndexes(indexRows) : [];

            tableDefs.Add(new TableDef
            {
                Name = name,
                Kind = table.IsView ? TableKind.View : TableKind.Table,
                Owner = table.Owner,
                Comment = table.Comment ?? comments.ForTable(name),
                NativeObjectId = table.NativeObjectId,
                RowCountEstimate = rowCountByTable.TryGetValue(name, out var count) ? count : null,
                Columns = BuildColumns(name, tableColumns, comments),
                PrimaryKey = builtIndexes.FirstOrDefault(i => i.IsPrimaryKey),
                Indexes = builtIndexes.Where(i => !i.IsPrimaryKey).ToList()
            });
        }

        return SchemaSnapshot.Create(
            dataSource.Id,
            engineVersion,
            DateTimeOffset.UtcNow,
            tableDefs,
            BuildForeignKeys(foreignKeys),
            gaps);
    }

    private IReadOnlyList<ColumnDef> BuildColumns(QualifiedTableName table, IReadOnlyList<ColumnRow> rows, CatalogComments comments)
    {
        var columns = new List<ColumnDef>(rows.Count);
        var ordinal = 1;

        // Los ordinales del catálogo tienen huecos (attnum tras DROP COLUMN en PostgreSQL);
        // el snapshot los exige contiguos, así que se reasignan conservando el orden.
        foreach (var row in rows.OrderBy(r => r.NativeOrdinal))
        {
            var descriptor = _typeMapper.Map(new NativeTypeSpec
            {
                TypeName = row.NativeTypeName,
                RawDeclaration = row.RawDeclaration,
                MaxLength = row.MaxLength,
                Precision = row.Precision,
                Scale = row.Scale,
                IsNullable = row.IsNullable,
                CollationName = row.Collation,
                EnumMembers = row.EnumMembers,
                ElementTypeName = row.ElementTypeName,
                UnderlyingTypeName = row.UnderlyingTypeName
            });

            columns.Add(new ColumnDef
            {
                Name = row.Name,
                Ordinal = ordinal++,
                Type = descriptor,
                DefaultExpression = row.DefaultExpression,
                IsAutoIncrement = row.IsAutoIncrement,
                IsComputed = row.IsComputed,
                Comment = row.Comment ?? comments.ForColumn(new ColumnRef(table.Schema, table.Name, row.Name)),
                NativeObjectId = row.NativeObjectId
            });
        }

        return columns;
    }

    private static List<IndexDef> BuildIndexes(IReadOnlyList<IndexRow> rows) =>
        rows.GroupBy(r => r.IndexName, StringComparer.Ordinal)
            .Select(g => new IndexDef
            {
                Name = g.Key,
                IsUnique = g.First().IsUnique,
                IsPrimaryKey = g.First().IsPrimaryKey,
                IsClustered = g.First().IsClustered,
                Columns = g.OrderBy(r => r.Position)
                           .Select(r => new IndexColumn(r.ColumnName, r.Position, r.IsDescending))
                           .ToList()
            })
            .ToList();

    private static List<DeclaredForeignKey> BuildForeignKeys(IReadOnlyList<ForeignKeyRow> rows) =>
        rows.GroupBy(r => new { r.ConstraintName, r.ChildSchema, r.ChildTable })
            .Select(g =>
            {
                var first = g.First();
                return new DeclaredForeignKey
                {
                    ConstraintName = first.ConstraintName,
                    ChildTable = new QualifiedTableName(first.ChildSchema, first.ChildTable),
                    ParentTable = new QualifiedTableName(first.ParentSchema, first.ParentTable),
                    OnDelete = first.OnDelete,
                    OnUpdate = first.OnUpdate,
                    Columns = g.OrderBy(r => r.Position)
                               .Select(r => new ForeignKeyColumnPair(r.Position, r.ChildColumn, r.ParentColumn))
                               .ToList()
                };
            })
            .ToList();
}

/// <summary>Comentarios leídos de un catálogo aparte (extended properties, pg_description).</summary>
public sealed class CatalogComments
{
    private readonly Dictionary<QualifiedTableName, string> _tables = [];
    private readonly Dictionary<ColumnRef, string> _columns = [];

    public void AddTable(QualifiedTableName table, string comment) => _tables[table] = comment;

    public void AddColumn(ColumnRef column, string comment) => _columns[column] = comment;

    public string? ForTable(QualifiedTableName table) => _tables.GetValueOrDefault(table);

    public string? ForColumn(ColumnRef column) => _columns.GetValueOrDefault(column);
}
