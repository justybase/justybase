using System.Text.Json;
using System.Text.Json.Serialization;
using JustyBase.Common.Contracts;

namespace JustyBase.Services.Schema;

/// <summary>Saved canvas position of one diagram table.</summary>
public sealed record SchemaDiagramTablePosition(double X, double Y);

/// <summary>
/// Persists schema-diagram table positions per connection/database/schema in
/// <c>schema-diagram-layouts.json</c> next to the other application data, so a
/// hand-arranged ERD survives restarts. Best-effort like the favorites sidecar:
/// a broken file disables saving instead of breaking the diagram.
/// </summary>
public sealed class SchemaDiagramLayoutStore
{
    private static readonly Lazy<SchemaDiagramLayoutStore> SharedInstance = new(
        () => new SchemaDiagramLayoutStore(
            Path.Combine(IGeneralApplicationData.ConfigDirectoryEvo, "schema-diagram-layouts.json")));

    public static SchemaDiagramLayoutStore Shared => SharedInstance.Value;

    private readonly string _filePath;
    private readonly Lock _sync = new();
    private Dictionary<string, Dictionary<string, SchemaDiagramTablePosition>>? _layouts;

    public SchemaDiagramLayoutStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    public static string BuildKey(string connectionName, string database, string schema)
        => $"{connectionName}|{database}|{schema}";

    public IReadOnlyDictionary<string, SchemaDiagramTablePosition> Load(string key)
    {
        lock (_sync)
        {
            EnsureLoadedUnlocked();
            return _layouts!.TryGetValue(key, out Dictionary<string, SchemaDiagramTablePosition>? positions)
                ? positions
                : new Dictionary<string, SchemaDiagramTablePosition>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public void Save(string key, IEnumerable<(string Table, double X, double Y)> positions)
    {
        ArgumentNullException.ThrowIfNull(positions);
        lock (_sync)
        {
            EnsureLoadedUnlocked();
            if (!_layouts!.TryGetValue(key, out Dictionary<string, SchemaDiagramTablePosition>? stored))
            {
                stored = new Dictionary<string, SchemaDiagramTablePosition>(StringComparer.OrdinalIgnoreCase);
                _layouts[key] = stored;
            }

            foreach ((string table, double x, double y) in positions)
            {
                stored[table] = new SchemaDiagramTablePosition(x, y);
            }

            try
            {
                string? directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string json = JsonSerializer.Serialize(_layouts, SchemaDiagramLayoutJsonContext.Default.DictionaryStringDictionaryStringSchemaDiagramTablePosition);
                File.WriteAllText(_filePath, json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Layout persistence is a convenience sidecar — never fail the diagram for it.
            }
        }
    }

    private void EnsureLoadedUnlocked()
    {
        if (_layouts is not null)
        {
            return;
        }

        _layouts = new Dictionary<string, Dictionary<string, SchemaDiagramTablePosition>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(_filePath))
            {
                return;
            }

            string json = File.ReadAllText(_filePath);
            Dictionary<string, Dictionary<string, SchemaDiagramTablePosition>>? loaded =
                JsonSerializer.Deserialize(json, SchemaDiagramLayoutJsonContext.Default.DictionaryStringDictionaryStringSchemaDiagramTablePosition);
            if (loaded is not null)
            {
                // JSON deserialization loses the case-insensitive comparers;
                // rebuild so table/key lookups stay case-insensitive after reload.
                _layouts = loaded.ToDictionary(
                    static entry => entry.Key,
                    static entry => new Dictionary<string, SchemaDiagramTablePosition>(entry.Value, StringComparer.OrdinalIgnoreCase),
                    StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _layouts = new Dictionary<string, Dictionary<string, SchemaDiagramTablePosition>>(StringComparer.OrdinalIgnoreCase);
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, SchemaDiagramTablePosition>>))]
internal partial class SchemaDiagramLayoutJsonContext : JsonSerializerContext
{
}
