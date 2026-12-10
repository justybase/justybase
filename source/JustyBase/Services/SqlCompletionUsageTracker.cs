using System.Text.Json;
using System.Text.Json.Serialization;
using JustyBase.Common.Contracts;
using JustyBase.Editor.CompletionProviders;
using JustyBase.NetezzaSqlParser.Completion;

namespace JustyBase.Services;

/// <summary>
/// Records which completion items the user accepts and exposes a bounded
/// frequency/recency rank back to <see cref="CompletionOrchestrator"/>.
/// Counts live in <c>completion-usage.json</c> next to the other application
/// data; a broken file disables ranking instead of breaking completion.
/// </summary>
public sealed class SqlCompletionUsageTracker : ICompletionUsageTracker, IDisposable
{
    public const string FileName = "completion-usage.json";

    private const int MaxEntries = 4000;
    private const int MaxCount = 500;
    private const int RecencyRange = 100;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromDays(365);
    private static readonly TimeSpan DefaultSaveDelay = TimeSpan.FromSeconds(2);

    private readonly string _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _saveDelay;
    private readonly Lock _sync = new();
    private readonly Dictionary<string, CompletionUsageRecord> _entries = new(StringComparer.OrdinalIgnoreCase);
    private bool _loaded;
    private bool _disposed;
    private CancellationTokenSource? _pendingSave;

    public SqlCompletionUsageTracker(
        string filePath,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? saveDelay = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _saveDelay = saveDelay ?? DefaultSaveDelay;
        if (_saveDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(saveDelay));
        }
    }

    /// <summary>Default location beside the other application data files.</summary>
    public static string DefaultFilePath =>
        Path.Combine(IGeneralApplicationData.ConfigDirectoryEvo, FileName);

    public int GetUsageRank(CompletionKind kind, string label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return 0;
        }

        lock (_sync)
        {
            EnsureLoadedUnlocked();
            if (!_entries.TryGetValue(Key(kind, label), out CompletionUsageRecord? entry))
            {
                return 0;
            }

            int ageDays = Math.Max(0, (int)(_clock() - entry.LastUsedUtc).TotalDays);
            int recency = Math.Max(0, RecencyRange - ageDays);
            return (Math.Min(entry.Count, MaxCount) * 100) + recency;
        }
    }

    public void RecordAcceptance(CompletionKind kind, string label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            EnsureLoadedUnlocked();
            string key = Key(kind, label);
            if (_entries.TryGetValue(key, out CompletionUsageRecord? entry))
            {
                entry.Count = Math.Min(entry.Count + 1, MaxCount);
                entry.LastUsedUtc = _clock();
            }
            else
            {
                _entries[key] = new CompletionUsageRecord
                {
                    Kind = kind.ToString(),
                    Label = label,
                    Count = 1,
                    LastUsedUtc = _clock()
                };
            }
        }

        ScheduleSave();
    }

    /// <summary>Cancels the debounce and writes the current snapshot synchronously.</summary>
    public void Flush()
    {
        CompletionUsageRecord[] snapshot;
        lock (_sync)
        {
            EnsureLoadedUnlocked();
            CancelPendingSaveUnlocked();
            snapshot = _entries.Values.Select(static entry => new CompletionUsageRecord
            {
                Kind = entry.Kind,
                Label = entry.Label,
                Count = entry.Count,
                LastUsedUtc = entry.LastUsedUtc
            }).ToArray();
        }

        SaveSnapshot(snapshot);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelPendingSaveUnlocked();
        }
    }

    public static CompletionKind? ParseKind(string? value)
        => Enum.TryParse(value, ignoreCase: true, out CompletionKind kind) ? kind : null;

    private static string Key(CompletionKind kind, string label)
        => $"{kind}\u001f{label}";

    private void EnsureLoadedUnlocked()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        try
        {
            if (!File.Exists(_filePath))
            {
                return;
            }

            string json = File.ReadAllText(_filePath);
            CompletionUsageFile? file = JsonSerializer.Deserialize(
                json, CompletionUsageJsonContext.Default.CompletionUsageFile);
            if (file?.Entries is not { Count: > 0 })
            {
                return;
            }

            DateTimeOffset staleBefore = _clock() - StaleAfter;
            foreach (CompletionUsageRecord record in file.Entries)
            {
                if (record.Count <= 0
                    || string.IsNullOrWhiteSpace(record.Label)
                    || ParseKind(record.Kind) is not { } kind
                    || record.LastUsedUtc < staleBefore)
                {
                    continue;
                }

                record.Count = Math.Min(record.Count, MaxCount);
                _entries[Key(kind, record.Label)] = record;
            }

            PruneUnlocked();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A corrupt sidecar must never break completion; start from scratch.
            _entries.Clear();
        }
    }

    private void PruneUnlocked()
    {
        if (_entries.Count <= MaxEntries)
        {
            return;
        }

        foreach (string key in _entries
                     .OrderBy(static pair => pair.Value.Count)
                     .ThenBy(static pair => pair.Value.LastUsedUtc)
                     .Take(_entries.Count - MaxEntries)
                     .Select(static pair => pair.Key)
                     .ToArray())
        {
            _entries.Remove(key);
        }
    }

    private void ScheduleSave()
    {
        CancellationTokenSource cts;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _pendingSave?.Cancel();
            cts = new CancellationTokenSource();
            _pendingSave = cts;
        }

        _ = SaveAfterDelayAsync(cts);
    }

    private async Task SaveAfterDelayAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(_saveDelay, cts.Token).ConfigureAwait(false);

            CompletionUsageRecord[] snapshot;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                snapshot = _entries.Values.Select(static entry => new CompletionUsageRecord
                {
                    Kind = entry.Kind,
                    Label = entry.Label,
                    Count = entry.Count,
                    LastUsedUtc = entry.LastUsedUtc
                }).ToArray();
            }

            SaveSnapshot(snapshot);
        }
        catch (OperationCanceledException)
        {
            // A newer acceptance rescheduled the write.
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_pendingSave, cts))
                {
                    _pendingSave = null;
                }
            }

            cts.Dispose();
        }
    }

    private void CancelPendingSaveUnlocked()
    {
        if (_pendingSave is not null)
        {
            _pendingSave.Cancel();
            _pendingSave.Dispose();
            _pendingSave = null;
        }
    }

    private void SaveSnapshot(IReadOnlyList<CompletionUsageRecord> snapshot)
    {
        try
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var file = new CompletionUsageFile { Entries = [.. snapshot] };
            string json = JsonSerializer.Serialize(
                file, CompletionUsageJsonContext.Default.CompletionUsageFile);

            // Write beside the target and swap, so a crash never leaves a
            // half-written sidecar behind.
            string tempPath = _filePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Usage ranking is a convenience signal; persistence is best-effort.
        }
    }
}

public sealed class CompletionUsageFile
{
    public int Version { get; set; } = 1;

    public List<CompletionUsageRecord> Entries { get; set; } = [];
}

public sealed class CompletionUsageRecord
{
    public string Kind { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public int Count { get; set; }

    public DateTimeOffset LastUsedUtc { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(CompletionUsageFile))]
internal sealed partial class CompletionUsageJsonContext : JsonSerializerContext;
