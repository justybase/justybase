using System.Text.Json;
using System.Text.Json.Serialization;
using JustyBase.Common.Contracts;
using JustyBase.Common.Models;
using JustyBase.PluginCommon.Contracts;
// Type aliases (not the namespace import): the Core HistoryEntry would clash
// with the Avalonia HistoryEntry model used by the public surface below.
using CoreHistoryEntry = JustyBase.Core.History.HistoryEntry;
using HistoryEntryIds = JustyBase.Core.History.HistoryEntryIds;
using HistoryRunStatusValues = JustyBase.Core.History.HistoryRunStatusValues;
using JsonLinesHistoryStore = JustyBase.Core.History.JsonLinesHistoryStore;

namespace JustyBase.Common.Services;

/// <summary>
/// SQL execution history over the shared <see cref="JsonLinesHistoryStore"/>
/// (<c>history.jsonl</c> next to the legacy files). On first load, when the JSON-lines
/// file does not exist yet, the legacy framed file (<c>history.dat.zst</c>) plus its
/// favorites/runs sidecars are migrated once (age-filtered by
/// <c>Config.LimitHistoryMonths</c>, deterministic ids, run meta merged); the legacy
/// files are left untouched as a backup. The public surface (entries, filtering,
/// favorites, <see cref="HistoryChanged"/>) is unchanged from the framed-file era.
/// </summary>
public sealed class HistoryService
{
    private readonly IGeneralApplicationData _generalApplicationData;
    private readonly ISimpleLogger _simpleLogger;
    private readonly HistoryFileStore _legacyStore;
    private readonly string _legacyDatPath;
    private readonly string _favoritesPath;
    private readonly string _runsPath;
    private readonly JsonLinesHistoryStore _store;

    private List<HistoryEntry>? _historyEntries;
    private readonly Dictionary<HistoryEntry, Guid> _idsByEntry = new(ReferenceEqualityComparer.Instance);

    /// <summary>Monotonic timestamps so entry identity stays unique under coarse DateTime.Now resolution.</summary>
    private DateTime _lastHistoryDateTime = DateTime.MinValue;

    private readonly Lock _sync = new();

    public HistoryService(
        IGeneralApplicationData generalApplicationData,
        ISimpleLogger? simpleLogger = null)
        : this(
            generalApplicationData,
            simpleLogger,
            IGeneralApplicationData.HistoryDatFilePath,
            Path.Combine(Path.GetDirectoryName(IGeneralApplicationData.HistoryDatFilePath)!, "history.favorites.json"),
            Path.Combine(Path.GetDirectoryName(IGeneralApplicationData.HistoryDatFilePath)!, "history.runs.json"),
            Path.Combine(Path.GetDirectoryName(IGeneralApplicationData.HistoryDatFilePath)!, "history.jsonl"))
    {
    }

    internal HistoryService(
        IGeneralApplicationData generalApplicationData,
        ISimpleLogger? simpleLogger,
        string historyDatPath,
        string favoritesPath,
        string runsPath,
        string jsonlPath)
    {
        _generalApplicationData = generalApplicationData ?? throw new ArgumentNullException(nameof(generalApplicationData));
        _simpleLogger = simpleLogger ?? ISimpleLogger.EmptyLogger;
        _legacyDatPath = historyDatPath;
        _favoritesPath = favoritesPath;
        _runsPath = runsPath;
        _legacyStore = new HistoryFileStore(historyDatPath, favoritesPath, runsPath);
        _store = new JsonLinesHistoryStore(jsonlPath);
    }

    private string JsonlPath => _store.FilePath;

    public event EventHandler? HistoryChanged;

    /// <summary>The newest history row, or null when the store is empty. Safe to call while a query
    /// finishes on a background thread.</summary>
    public HistoryEntry? GetLatest()
    {
        List<HistoryEntry>? items = HistoryItemsCollection;
        if (items is null)
        {
            return null;
        }

        lock (_sync)
        {
            return items.Count == 0 ? null : items[^1];
        }
    }

    /// <summary>A snapshot of the newest <paramref name="count"/> rows, taken under the same lock
    /// that guards the store so a query finishing in the background cannot mutate it mid-read.</summary>
    public IReadOnlyList<HistoryEntry> GetRecent(int count)
    {
        if (count <= 0)
        {
            return [];
        }

        List<HistoryEntry>? items = HistoryItemsCollection;
        if (items is null)
        {
            return [];
        }

        lock (_sync)
        {
            int start = Math.Max(0, items.Count - count);
            return items.Skip(start).ToArray();
        }
    }

    public List<HistoryEntry>? HistoryItemsCollection
    {
        get
        {
            lock (_sync)
            {
                EnsureLoadedLocked();
                return _historyEntries;
            }
        }
    }

    private bool Loaded => _historyEntries is not null;

    private void EnsureLoadedLocked()
    {
        if (Loaded) // load only one time
        {
            return;
        }

        _historyEntries = [];

        try
        {
            MigrateLegacyIfNeededLocked();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
        }

        foreach (var core in _store.Entries)
        {
            var entry = ToAvaloniaEntry(core);
            _historyEntries.Add(entry);
            _idsByEntry[entry] = core.Id;
            if (entry.Date > _lastHistoryDateTime)
            {
                _lastHistoryDateTime = entry.Date;
            }
        }
    }

    /// <summary>
    /// One-time migration of the framed legacy file + sidecars into the JSON-lines store.
    /// Runs only while <c>history.jsonl</c> does not exist; the legacy files stay untouched.
    /// </summary>
    private void MigrateLegacyIfNeededLocked()
    {
        if (File.Exists(JsonlPath))
        {
            return;
        }

        if (!File.Exists(_legacyDatPath))
        {
            return;
        }

        IReadOnlyList<HistoryFileRecord> records = _legacyStore.Load();
        if (records.Count == 0)
        {
            return;
        }

        var favoriteKeys = LoadFavoriteKeysUnlocked();
        var runMeta = LoadRunMetaUnlocked();
        var cutoff = DateTime.Now.AddMonths(-ReadLimitHistoryMonths());

        var migrated = new List<CoreHistoryEntry>();
        foreach (HistoryFileRecord record in records)
        {
            try
            {
                var logDateTime = DateTime.FromBinary(record.DateBinary);
                if (logDateTime < cutoff)
                {
                    continue;
                }

                // Legacy favorite/run-meta keys were derived in-process; recompute the same
                // key (FavoriteKey formula) to match the sidecars during this one migration.
                string favoriteKey = $"{record.DateBinary}|{record.Connection}|{record.Database}|{record.Sql.GetHashCode(StringComparison.Ordinal)}";
                runMeta.TryGetValue(favoriteKey, out var meta);

                migrated.Add(new CoreHistoryEntry(
                    HistoryEntryIds.FromStableKey($"{record.DateBinary}|{record.Connection}|{record.Database}|{record.Sql}"),
                    new DateTimeOffset(logDateTime),
                    record.Sql,
                    ConnectionName: record.Connection,
                    DatabaseName: record.Database,
                    IsFavorite: favoriteKeys.Contains(favoriteKey),
                    DurationMs: meta?.DurationMs,
                    Status: meta is null ? null : ToCoreStatus(meta.Status),
                    ErrorMessage: meta?.ErrorMessage));
            }
            catch (ArgumentException)
            {
                // Ignore an invalid record while keeping all other records available.
            }
        }

        if (migrated.Count > 0)
        {
            _store.Import(migrated);
        }
    }

    private int ReadLimitHistoryMonths()
    {
        // Defensive: test doubles may leave Config null; production always sets it.
        var config = _generalApplicationData.Config;
        return config is null ? 6 : Math.Max(0, config.LimitHistoryMonths);
    }

    public void AddHistoryEntry(
        string sql,
        string baza,
        string connectioName,
        HistoryRunStatus status = HistoryRunStatus.Unknown,
        long? durationMs = null,
        string? errorMessage = null)
    {
        bool raiseChanged;
        lock (_sync)
        {
            bool wasLoaded = Loaded;
            EnsureLoadedLocked();

            var currentDateTime = NextUniqueHistoryTimestampUnlocked();
            var entry = new HistoryEntry()
            {
                Date = currentDateTime,
                Database = baza,
                Connection = connectioName,
                SQL = sql,
                Status = status,
                DurationMs = durationMs,
                ErrorMessage = errorMessage,
            };

            var id = IdForEntry(entry);
            _store.Add(ToCoreEntry(entry, id));
            _historyEntries!.Add(entry);
            _idsByEntry[entry] = id;

            raiseChanged = wasLoaded;
        }

        if (raiseChanged)
        {
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public IEnumerable<HistoryEntry> Filter(
        string? searchTxt,
        bool favoritesOnly = false,
        HistoryRunStatus? statusFilter = null,
        HistoryDurationPreset durationPreset = HistoryDurationPreset.All)
    {
        var items = HistoryItemsCollection;
        if (items is null)
        {
            return [];
        }

        return items.Where(e => e.FiltrerRow(searchTxt ?? "", favoritesOnly, statusFilter, durationPreset));
    }

    public void SetFavorite(HistoryEntry entry, bool isFavorite)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_sync)
        {
            EnsureLoadedLocked();
            entry.IsFavorite = isFavorite;

            if (_idsByEntry.TryGetValue(entry, out var id)
                && _store.SetFavorite(id, isFavorite))
            {
                return;
            }

            // Entry not tracked by this service (constructed elsewhere): persist it by its
            // deterministic id so the flag survives, mirroring the old sidecar behavior.
            id = IdForEntry(entry);
            if (_store.Entries.Any(e => e.Id == id))
            {
                _store.SetFavorite(id, isFavorite);
            }
            else
            {
                _store.Add(ToCoreEntry(entry, id));
                InsertSortedLocked(entry);
            }

            _idsByEntry[entry] = id;
        }
    }

    public void ToggleFavorite(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        SetFavorite(entry, !entry.IsFavorite);
    }

    /// <summary>
    /// Ensures each new history row gets a DateTime strictly greater than the previous one,
    /// so entry identity (derived from Date) cannot collide when DateTime.Now resolution is coarse.
    /// </summary>
    private DateTime NextUniqueHistoryTimestampUnlocked()
    {
        var now = DateTime.Now;
        if (now <= _lastHistoryDateTime)
        {
            now = _lastHistoryDateTime.AddTicks(1);
        }

        _lastHistoryDateTime = now;
        return now;
    }

    private void InsertSortedLocked(HistoryEntry entry)
    {
        int index = _historyEntries!.FindLastIndex(e => e.Date <= entry.Date) + 1;
        _historyEntries.Insert(index, entry);
    }

    /// <summary>Stable identity for one entry: the migration formula over its legacy fields.</summary>
    private static Guid IdForEntry(HistoryEntry entry)
        => HistoryEntryIds.FromStableKey($"{entry.Date.ToBinary()}|{entry.Connection}|{entry.Database}|{entry.SQL}");

    private static CoreHistoryEntry ToCoreEntry(HistoryEntry entry, Guid id) => new(
        id,
        new DateTimeOffset(entry.Date),
        entry.SQL,
        ConnectionName: entry.Connection,
        DatabaseName: entry.Database,
        IsFavorite: entry.IsFavorite,
        DurationMs: entry.DurationMs,
        Status: ToCoreStatus(entry.Status),
        ErrorMessage: entry.ErrorMessage);

    private static HistoryEntry ToAvaloniaEntry(CoreHistoryEntry core) => new()
    {
        Date = core.CreatedAt.LocalDateTime,
        Database = core.DatabaseName ?? string.Empty,
        Connection = core.ConnectionName ?? string.Empty,
        SQL = core.Sql,
        IsFavorite = core.IsFavorite,
        Status = FromCoreStatus(core.Status),
        DurationMs = core.DurationMs,
        ErrorMessage = core.ErrorMessage,
    };

    private static string? ToCoreStatus(HistoryRunStatus status) => status switch
    {
        HistoryRunStatus.Success => HistoryRunStatusValues.Success,
        HistoryRunStatus.Failed => HistoryRunStatusValues.Failed,
        HistoryRunStatus.Cancelled => HistoryRunStatusValues.Cancelled,
        _ => null,
    };

    private static HistoryRunStatus FromCoreStatus(string? status) => status?.ToLowerInvariant() switch
    {
        HistoryRunStatusValues.Success => HistoryRunStatus.Success,
        HistoryRunStatusValues.Failed => HistoryRunStatus.Failed,
        HistoryRunStatusValues.Cancelled => HistoryRunStatus.Cancelled,
        _ => HistoryRunStatus.Unknown,
    };

    private HashSet<string> LoadFavoriteKeysUnlocked()
    {
        try
        {
            if (!File.Exists(_favoritesPath))
            {
                return new HashSet<string>(StringComparer.Ordinal);
            }

            var json = File.ReadAllText(_favoritesPath);
            var list = JsonSerializer.Deserialize(json, HistoryJsonContext.Default.ListString) ?? [];
            return new HashSet<string>(list, StringComparer.Ordinal);
        }
        catch
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    private Dictionary<string, HistoryRunMeta> LoadRunMetaUnlocked()
    {
        try
        {
            if (!File.Exists(_runsPath))
            {
                return new Dictionary<string, HistoryRunMeta>(StringComparer.Ordinal);
            }

            var json = File.ReadAllText(_runsPath);
            var list = JsonSerializer.Deserialize(json, HistoryJsonContext.Default.ListHistoryRunMetaRecord) ?? [];
            var dict = new Dictionary<string, HistoryRunMeta>(StringComparer.Ordinal);
            foreach (var record in list)
            {
                if (string.IsNullOrWhiteSpace(record.Key))
                {
                    continue;
                }

                dict[record.Key] = new HistoryRunMeta
                {
                    Status = record.Status,
                    DurationMs = record.DurationMs,
                    ErrorMessage = record.ErrorMessage,
                };
            }

            return dict;
        }
        catch
        {
            return new Dictionary<string, HistoryRunMeta>(StringComparer.Ordinal);
        }
    }

    private sealed class HistoryRunMeta
    {
        public HistoryRunStatus Status { get; set; }
        public long? DurationMs { get; set; }
        public string? ErrorMessage { get; set; }
    }

    internal sealed class HistoryRunMetaRecord
    {
        [JsonPropertyName("Key")]
        public string Key { get; set; } = "";

        [JsonPropertyName("Status")]
        public HistoryRunStatus Status { get; set; }

        [JsonPropertyName("DurationMs")]
        public long? DurationMs { get; set; }

        [JsonPropertyName("ErrorMessage")]
        public string? ErrorMessage { get; set; }
    }
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(List<HistoryService.HistoryRunMetaRecord>))]
internal partial class HistoryJsonContext : JsonSerializerContext
{
}
