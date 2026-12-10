using System.Text;
using JustyBase.Common.Contracts;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.Services.Documents;

namespace JustyBase.Services.Schema;

/// <summary>One table/view definition collected for a schema comparison.</summary>
public sealed record SchemaComparedObject(string Name, string Kind, string Ddl);

/// <summary>Result of a schema compare dialog: the generated script and where it should run.</summary>
public sealed record SchemaCompareDialogResult(
    string Script,
    string TargetConnectionName,
    string TargetDatabase,
    string TargetSchema);

/// <summary>
/// Compares two schemas on the same engine and writes a reviewable migration
/// script: CREATE statements for objects missing on the target, commented DROP
/// statements for objects only present on the target, and both definitions
/// (commented) for objects whose DDL differs. The script is opened in an
/// editor tab for review — nothing runs until the user executes it there.
/// </summary>
public sealed class SchemaCompareService
{
    private readonly IDatabaseServiceResolver _resolver;
    private readonly IGeneralApplicationData _generalApplicationData;

    public SchemaCompareService(
        IDatabaseServiceResolver resolver,
        IGeneralApplicationData generalApplicationData)
    {
        _resolver = resolver;
        _generalApplicationData = generalApplicationData;
    }

    public async Task<SchemaCompareDialogResult> CompareAsync(
        string sourceConnectionName,
        string sourceDatabase,
        string sourceSchema,
        string targetConnectionName,
        string targetDatabase,
        string targetSchema)
    {
        IDatabaseService? source = _resolver.GetDatabaseService(_generalApplicationData, sourceConnectionName);
        if (source is null)
        {
            throw new InvalidOperationException($"Source connection '{sourceConnectionName}' is not available.");
        }

        IDatabaseService? target = _resolver.GetDatabaseService(_generalApplicationData, targetConnectionName);
        if (target is null)
        {
            throw new InvalidOperationException($"Target connection '{targetConnectionName}' is not available.");
        }

        if (source.DatabaseType != target.DatabaseType)
        {
            throw new InvalidOperationException(
                $"Schema compare needs both connections on the same engine (source: {source.DatabaseType}, target: {target.DatabaseType}).");
        }

        IReadOnlyList<SchemaComparedObject> sourceObjects = await CollectAsync(source, sourceDatabase, sourceSchema);
        IReadOnlyList<SchemaComparedObject> targetObjects = await CollectAsync(target, targetDatabase, targetSchema);

        var targetByKey = targetObjects.ToDictionary(
            static o => Key(o.Kind, o.Name),
            StringComparer.OrdinalIgnoreCase);
        var dropByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (SchemaComparedObject extra in targetObjects.Where(o => !sourceObjects.Any(s => KeysEqual(s, o))))
        {
            dropByName[Key(extra.Kind, extra.Name)] = extra.Kind == "VIEW"
                ? target.GetDropView(extra.Name, targetDatabase, targetSchema)
                : target.GetDrop(extra.Name, targetDatabase, targetSchema);
        }

        string script = SchemaCompareScriptBuilder.Build(
            $"{sourceConnectionName} ({sourceDatabase}.{sourceSchema})",
            $"{targetConnectionName} ({targetDatabase}.{targetSchema})",
            sourceObjects,
            targetObjects,
            dropByName);

        return new SchemaCompareDialogResult(script, targetConnectionName, targetDatabase, targetSchema);
    }

    private static async Task<IReadOnlyList<SchemaComparedObject>> CollectAsync(
        IDatabaseService service,
        string database,
        string schema)
    {
        var objects = new List<SchemaComparedObject>();
        foreach (var table in service.GetDbObjects(database, schema, string.Empty, TypeInDatabaseEnum.Table))
        {
            objects.Add(new SchemaComparedObject(table.Name, "TABLE", await SafeDdlAsync(
                () => service.GetCreateTableText(database, schema, table.Name), table.Name)));
        }

        foreach (var view in service.GetDbObjects(database, schema, string.Empty, TypeInDatabaseEnum.View))
        {
            objects.Add(new SchemaComparedObject(view.Name, "VIEW", await SafeDdlAsync(
                () => service.GetCreateViewText(database, schema, view.Name), view.Name)));
        }

        return objects;
    }

    private static async Task<string> SafeDdlAsync(Func<ValueTask<string>> create, string objectName)
    {
        try
        {
            return await create();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return $"-- DDL unavailable for {objectName}: {ex.Message}";
        }
    }

    private static string Key(string kind, string name) => $"{kind}:{name}";

    private static bool KeysEqual(SchemaComparedObject left, SchemaComparedObject right)
        => string.Equals(Key(left.Kind, left.Name), Key(right.Kind, right.Name), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Pure script builder behind <see cref="SchemaCompareService"/> (unit-testable without a database).</summary>
public static class SchemaCompareScriptBuilder
{
    public static string Build(
        string sourceLabel,
        string targetLabel,
        IReadOnlyList<SchemaComparedObject> sourceObjects,
        IReadOnlyList<SchemaComparedObject> targetObjects,
        IReadOnlyDictionary<string, string> targetDropByKey)
    {
        ArgumentNullException.ThrowIfNull(sourceObjects);
        ArgumentNullException.ThrowIfNull(targetObjects);
        ArgumentNullException.ThrowIfNull(targetDropByKey);

        var targetByKey = targetObjects.ToDictionary(
            static o => KeyOf(o), StringComparer.OrdinalIgnoreCase);
        var sourceByKey = sourceObjects.ToDictionary(
            static o => KeyOf(o), StringComparer.OrdinalIgnoreCase);

        var missing = sourceObjects.Where(o => !targetByKey.ContainsKey(KeyOf(o))).ToArray();
        var extra = targetObjects.Where(o => !sourceByKey.ContainsKey(KeyOf(o))).ToArray();
        var changed = sourceObjects
            .Where(o => targetByKey.TryGetValue(KeyOf(o), out SchemaComparedObject? targetObject)
                        && !DdlEquals(o.Ddl, targetObject.Ddl))
            .ToArray();
        int unchanged = sourceObjects.Count - missing.Length - changed.Length;

        var builder = new StringBuilder();
        builder.AppendLine($"-- Schema compare: {sourceLabel} -> {targetLabel}");
        builder.AppendLine($"-- Generated {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}. Review before running.");
        builder.AppendLine(
            $"-- Summary: {missing.Length} to create, {extra.Length} extra on target, {changed.Length} changed, {unchanged} unchanged.");
        builder.AppendLine();

        builder.AppendLine("-- === CREATE objects missing on the target (source DDL) ===");
        if (missing.Length == 0)
        {
            builder.AppendLine("-- (none)");
        }

        foreach (SchemaComparedObject created in missing)
        {
            builder.AppendLine($"-- --- {created.Kind} {created.Name} ---");
            builder.AppendLine(created.Ddl.Trim());
            builder.AppendLine();
        }

        builder.AppendLine("-- === EXTRA objects on the target (DROP statements commented out) ===");
        if (extra.Length == 0)
        {
            builder.AppendLine("-- (none)");
        }

        foreach (SchemaComparedObject extraObject in extra)
        {
            builder.AppendLine($"-- --- {extraObject.Kind} {extraObject.Name} (exists only on target) ---");
            string drop = targetDropByKey.TryGetValue(KeyOf(extraObject), out string? dropSql)
                ? dropSql
                : $"DROP {extraObject.Kind} {extraObject.Name};";
            AppendCommented(builder, drop);
            builder.AppendLine();
        }

        builder.AppendLine("-- === CHANGED objects (both definitions, commented — merge manually) ===");
        if (changed.Length == 0)
        {
            builder.AppendLine("-- (none)");
        }

        foreach (SchemaComparedObject changedObject in changed)
        {
            SchemaComparedObject targetObject = targetByKey[KeyOf(changedObject)];
            builder.AppendLine($"-- --- {changedObject.Kind} {changedObject.Name} ---");
            builder.AppendLine("-- SOURCE DDL:");
            AppendCommented(builder, changedObject.Ddl);
            builder.AppendLine("-- TARGET DDL:");
            AppendCommented(builder, targetObject.Ddl);
            builder.AppendLine();
        }

        return builder.ToString();
    }

    public static bool DdlEquals(string? left, string? right)
        => string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string? ddl)
    {
        if (string.IsNullOrWhiteSpace(ddl))
        {
            return string.Empty;
        }

        return string.Join("\n", ddl.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n').Select(static line => line.TrimEnd())).Trim();
    }

    private static void AppendCommented(StringBuilder builder, string text)
    {
        foreach (string line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            builder.Append("-- ").AppendLine(line);
        }
    }

    private static string KeyOf(SchemaComparedObject schemaObject) => $"{schemaObject.Kind}:{schemaObject.Name}";
}
