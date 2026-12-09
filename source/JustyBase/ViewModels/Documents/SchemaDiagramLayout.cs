using JustyBase.PluginCommon.Models;

namespace JustyBase.ViewModels.Documents;

/// <summary>One table box on the schema diagram, with absolute canvas coordinates.</summary>
public sealed class SchemaDiagramTable
{
    public required string Name { get; init; }
    public required IReadOnlyList<string> Columns { get; init; }
    public required IReadOnlyList<string> PrimaryKeyColumns { get; init; }
    public required IReadOnlyList<string> ForeignKeyColumns { get; init; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width => SchemaDiagramLayout.TableWidth;
    public double Height => SchemaDiagramLayout.HeaderHeight + (Columns.Count * SchemaDiagramLayout.RowHeight) + 8;
}

/// <summary>
/// Deterministic layered layout for the schema diagram: a table's level is one plus
/// the deepest level among the tables it references (0 when it references none), so
/// referenced tables sit left of referencing ones. FK cycles are broken by falling
/// back to the current path depth.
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
        IReadOnlyList<DatabaseForeignKey> foreignKeys)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(foreignKeys);

        var byName = new Dictionary<string, SchemaDiagramTable>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, IReadOnlyList<string> columns, IReadOnlyList<string> primaryKeys) in tables)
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
                PrimaryKeyColumns = primaryKeys,
                ForeignKeyColumns = fkColumns.ToList(),
            };
        }

        var references = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (DatabaseForeignKey fk in foreignKeys)
        {
            if (!byName.ContainsKey(fk.Table) || !byName.ContainsKey(fk.ReferencedTable))
            {
                continue;
            }

            if (!references.TryGetValue(fk.Table, out List<string>? targets))
            {
                targets = [];
                references[fk.Table] = targets;
            }

            if (!targets.Contains(fk.ReferencedTable, StringComparer.OrdinalIgnoreCase))
            {
                targets.Add(fk.ReferencedTable);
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
