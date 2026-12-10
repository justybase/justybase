using JustyBase.PluginCommon.Models;

namespace JustyBase.ViewModels.Documents;

/// <summary>One table box on the schema diagram, with absolute canvas coordinates.</summary>
public sealed class SchemaDiagramTable
{
    public required string Name { get; init; }
    public required IReadOnlyList<string> Columns { get; init; }

    /// <summary>Catalog type name per column (aligned with <see cref="Columns"/>; empty when unknown).</summary>
    public IReadOnlyList<string> ColumnTypes { get; init; } = [];

    public required IReadOnlyList<string> PrimaryKeyColumns { get; init; }
    public required IReadOnlyList<string> ForeignKeyColumns { get; init; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width => SchemaDiagramLayout.TableWidth;
    public double Height => SchemaDiagramLayout.HeaderHeight + (Columns.Count * SchemaDiagramLayout.RowHeight) + 8;

    /// <summary>True for a referenced table that lives in another schema or database.</summary>
    public bool IsExternal { get; init; }

    /// <summary>
    /// Aliases that let a <see cref="DatabaseForeignKey"/> target resolve to this box:
    /// local tables accept their bare, schema-qualified and database-qualified names,
    /// external boxes accept the qualified display name and the full target key.
    /// </summary>
    public IReadOnlyList<string> ReferenceKeys { get; init; } = [];
}

/// <summary>
/// Deterministic layered layout for the schema diagram: a table's level is one plus
/// the deepest level among the tables it references (0 when it references none), so
/// referenced tables sit left of referencing ones. FK cycles are broken by falling
/// back to the current path depth. Targets in another schema/database become
/// qualified external boxes instead of being dropped or matched to a same-named
/// local table.
/// </summary>
public static class SchemaDiagramLayout
{
    public const double TableWidth = 230;
    public const double HeaderHeight = 26;
    public const double RowHeight = 19;
    private const double ColumnGap = 90;
    private const double RowGap = 26;

    public static (IReadOnlyList<SchemaDiagramTable> Tables, double Width, double Height) Compute(
        IReadOnlyList<(string Name, IReadOnlyList<string> Columns, IReadOnlyList<string> PrimaryKeyColumns)> tables,
        IReadOnlyList<DatabaseForeignKey> foreignKeys) =>
        ComputeWithTypes(
            tables.Select(static t => (t.Name, t.Columns, (IReadOnlyList<string>)t.Columns.Select(static _ => string.Empty).ToArray(), t.PrimaryKeyColumns)).ToArray(),
            foreignKeys,
            string.Empty,
            string.Empty);

    public static (IReadOnlyList<SchemaDiagramTable> Tables, double Width, double Height) Compute(
        IReadOnlyList<(string Name, IReadOnlyList<string> Columns, IReadOnlyList<string> PrimaryKeyColumns)> tables,
        IReadOnlyList<DatabaseForeignKey> foreignKeys,
        string database,
        string schema) =>
        ComputeWithTypes(
            tables.Select(static t => (t.Name, t.Columns, (IReadOnlyList<string>)t.Columns.Select(static _ => string.Empty).ToArray(), t.PrimaryKeyColumns)).ToArray(),
            foreignKeys,
            database,
            schema);

    /// <summary>Layout with catalog column types preserved on each table (used by DBML export).</summary>
    public static (IReadOnlyList<SchemaDiagramTable> Tables, double Width, double Height) ComputeWithTypes(
        IReadOnlyList<(string Name, IReadOnlyList<string> Columns, IReadOnlyList<string> ColumnTypes, IReadOnlyList<string> PrimaryKeyColumns)> tables,
        IReadOnlyList<DatabaseForeignKey> foreignKeys,
        string database,
        string schema)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(foreignKeys);

        var byName = new Dictionary<string, SchemaDiagramTable>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, IReadOnlyList<string> columns, IReadOnlyList<string> columnTypes, IReadOnlyList<string> primaryKeys) in tables)
        {
            var fkColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DatabaseForeignKey fk in foreignKeys)
            {
                if (string.Equals(fk.Table, name, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string column in fk.Columns)
                    {
                        fkColumns.Add(column);
                    }
                }
            }

            byName[name] = new SchemaDiagramTable
            {
                Name = name,
                Columns = columns,
                ColumnTypes = columnTypes.Count == columns.Count
                    ? columnTypes
                    : columns.Select((_, index) => index < columnTypes.Count ? columnTypes[index] : string.Empty).ToArray(),
                PrimaryKeyColumns = primaryKeys,
                ForeignKeyColumns = fkColumns.ToList(),
                ReferenceKeys = BuildLocalKeys(name, database, schema),
            };
        }

        // Referenced tables outside the diagram's schema cannot be expanded, but they
        // can still be drawn as qualified ghost boxes so the relationship is not lost.
        var externalColumns = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var externalSamples = new Dictionary<string, DatabaseForeignKey>(StringComparer.OrdinalIgnoreCase);
        foreach (DatabaseForeignKey fk in foreignKeys)
        {
            if (!IsExternal(fk, database, schema))
            {
                continue;
            }

            string targetName = BuildExternalName(fk, database, schema);
            if (!externalColumns.TryGetValue(targetName, out List<string>? columns))
            {
                columns = [];
                externalColumns[targetName] = columns;
                externalSamples[targetName] = fk;
            }

            foreach (string column in fk.ReferencedColumns)
            {
                if (!columns.Contains(column, StringComparer.OrdinalIgnoreCase))
                {
                    columns.Add(column);
                }
            }
        }

        foreach ((string targetName, List<string> columns) in externalColumns)
        {
            DatabaseForeignKey sample = externalSamples[targetName];
            var keys = new List<string> { targetName };
            string targetKey = ReferenceKey(sample);
            if (!keys.Contains(targetKey, StringComparer.OrdinalIgnoreCase))
            {
                keys.Add(targetKey);
            }

            byName[targetName] = new SchemaDiagramTable
            {
                Name = targetName,
                Columns = columns,
                PrimaryKeyColumns = [],
                ForeignKeyColumns = [],
                IsExternal = true,
                ReferenceKeys = keys,
            };
        }

        var references = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (DatabaseForeignKey fk in foreignKeys)
        {
            string targetName = IsExternal(fk, database, schema)
                ? BuildExternalName(fk, database, schema)
                : fk.ReferencedTable;
            if (!byName.ContainsKey(fk.Table) || !byName.ContainsKey(targetName))
            {
                continue;
            }

            if (!references.TryGetValue(fk.Table, out List<string>? targets))
            {
                targets = [];
                references[fk.Table] = targets;
            }

            if (!targets.Contains(targetName, StringComparer.OrdinalIgnoreCase))
            {
                targets.Add(targetName);
            }
        }

        var levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in byName.Keys)
        {
            ComputeLevel(name, references, levels, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }

        var result = new List<SchemaDiagramTable>(byName.Values);
        double width = 0;
        double height = 0;
        foreach (IGrouping<int, SchemaDiagramTable> levelGroup in result.GroupBy(table => levels[table.Name]).OrderBy(static group => group.Key))
        {
            double x = levelGroup.Key * (TableWidth + ColumnGap);
            double y = 0;
            foreach (SchemaDiagramTable table in levelGroup.OrderBy(static table => table.Name, StringComparer.OrdinalIgnoreCase))
            {
                table.X = x;
                table.Y = y;
                y += table.Height + RowGap;
                width = Math.Max(width, x + table.Width);
            }

            height = Math.Max(height, y - RowGap);
        }

        return (result, width, Math.Max(height, 0));
    }

    /// <summary>
    /// Key a foreign key uses to find its referenced box. Engines with schema-qualified
    /// catalogs produce the full name; engines that only expose a table name keep the
    /// bare name and therefore resolve locally.
    /// </summary>
    public static string ReferenceKey(DatabaseForeignKey foreignKey)
    {
        ArgumentNullException.ThrowIfNull(foreignKey);

        bool hasDatabase = !string.IsNullOrWhiteSpace(foreignKey.ReferencedDatabase);
        bool hasSchema = !string.IsNullOrWhiteSpace(foreignKey.ReferencedSchema);
        if (hasDatabase && hasSchema)
        {
            return $"{foreignKey.ReferencedDatabase}.{foreignKey.ReferencedSchema}.{foreignKey.ReferencedTable}";
        }

        if (hasSchema)
        {
            return $"{foreignKey.ReferencedSchema}.{foreignKey.ReferencedTable}";
        }

        if (hasDatabase)
        {
            return $"{foreignKey.ReferencedDatabase}.{foreignKey.ReferencedTable}";
        }

        return foreignKey.ReferencedTable;
    }

    /// <summary>True when the referenced catalog/schema differs from the diagram's own.</summary>
    public static bool IsExternal(DatabaseForeignKey foreignKey, string database, string schema)
    {
        ArgumentNullException.ThrowIfNull(foreignKey);

        bool databaseDiffers = Differs(foreignKey.ReferencedDatabase, database);
        bool schemaDiffers = Differs(foreignKey.ReferencedSchema, schema);
        return databaseDiffers || schemaDiffers;

        static bool Differs(string? referenced, string current) =>
            !string.IsNullOrWhiteSpace(referenced)
            && !string.IsNullOrWhiteSpace(current)
            && !string.Equals(referenced, current, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildExternalName(DatabaseForeignKey foreignKey, string database, string schema)
    {
        string name = foreignKey.ReferencedTable;
        if (!string.IsNullOrWhiteSpace(foreignKey.ReferencedSchema))
        {
            name = $"{foreignKey.ReferencedSchema}.{name}";
        }

        bool databaseDiffers = !string.IsNullOrWhiteSpace(foreignKey.ReferencedDatabase)
            && !string.IsNullOrWhiteSpace(database)
            && !string.Equals(foreignKey.ReferencedDatabase, database, StringComparison.OrdinalIgnoreCase);
        if (databaseDiffers)
        {
            name = $"{foreignKey.ReferencedDatabase}.{name}";
        }

        return name;
    }

    private static IReadOnlyList<string> BuildLocalKeys(string name, string database, string schema)
    {
        var keys = new List<string> { name };
        string? schemaKey = string.IsNullOrWhiteSpace(schema) ? null : $"{schema}.{name}";
        string? databaseKey = string.IsNullOrWhiteSpace(database) ? null : $"{database}.{name}";
        string? fullKey = string.IsNullOrWhiteSpace(database) || string.IsNullOrWhiteSpace(schema)
            ? null
            : $"{database}.{schema}.{name}";

        Add(schemaKey);
        Add(databaseKey);
        Add(fullKey);
        return keys;

        void Add(string? key)
        {
            if (key is not null && !keys.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                keys.Add(key);
            }
        }
    }

    private static int ComputeLevel(
        string name,
        Dictionary<string, List<string>> references,
        Dictionary<string, int> memo,
        HashSet<string> visiting)
    {
        if (memo.TryGetValue(name, out int cached))
        {
            return cached;
        }

        if (!visiting.Add(name))
        {
            // FK cycle: break it at the current path depth.
            return visiting.Count;
        }

        int level = 0;
        if (references.TryGetValue(name, out List<string>? targets) && targets.Count > 0)
        {
            level = 1 + targets.Max(target => ComputeLevel(target, references, memo, visiting));
        }

        visiting.Remove(name);
        memo[name] = level;
        return level;
    }
}
