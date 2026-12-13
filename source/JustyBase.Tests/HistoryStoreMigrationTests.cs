using System.Text.Json;
using JustyBase.Common.Contracts;
using JustyBase.Common.Models;
using JustyBase.Common.Services;
using Moq;

namespace JustyBase.Tests;

/// <summary>
/// Covers the one-time migration of the legacy framed history file
/// (<c>history.dat.zst</c> + favorites/runs sidecars) into the shared JSON-lines
/// store, and that the Avalonia <see cref="HistoryService"/> surface behaves the same
/// on top of the store.
/// </summary>
public sealed class HistoryStoreMigrationTests : IDisposable
{
    private readonly string _dir;
    private readonly string _datPath;
    private readonly string _favPath;
    private readonly string _runsPath;
    private readonly string _jsonlPath;

    public HistoryStoreMigrationTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "JustyBase-HistoryMigration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _datPath = Path.Combine(_dir, "history.dat.zst");
        _favPath = Path.Combine(_dir, "history.favorites.json");
        _runsPath = Path.Combine(_dir, "history.runs.json");
        _jsonlPath = Path.Combine(_dir, "history.jsonl");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private HistoryService CreateService()
        => new(Mock.Of<IGeneralApplicationData>(), null, _datPath, _favPath, _runsPath, _jsonlPath);

    private void SeedLegacy(out DateTime favDate, out DateTime plainDate)
    {
        favDate = DateTime.Now.AddMinutes(-10);
        plainDate = DateTime.Now.AddMinutes(-5);
        var legacy = new HistoryFileStore(_datPath, _favPath, _runsPath);
        legacy.Append(new HistoryFileRecord
        {
            DateBinary = favDate.ToBinary(),
            Sql = "select fav",
            Database = "db1",
            Connection = "conn1",
        });
        legacy.Append(new HistoryFileRecord
        {
            DateBinary = plainDate.ToBinary(),
            Sql = "select plain",
            Database = "db1",
            Connection = "conn1",
        });

        var probe = new HistoryEntry
        {
            Date = favDate,
            Database = "db1",
            Connection = "conn1",
            SQL = "select fav",
        };
        File.WriteAllText(_favPath, JsonSerializer.Serialize(new[] { probe.FavoriteKey }));
        File.WriteAllText(_runsPath, JsonSerializer.Serialize(new[]
        {
            new HistoryService.HistoryRunMetaRecord
            {
                Key = probe.FavoriteKey,
                Status = HistoryRunStatus.Failed,
                DurationMs = 1234,
                ErrorMessage = "boom",
            },
        }));
    }

    [Fact]
    public void LegacyFramedHistory_MigratesOnceToJsonLines_WithFavoritesAndRunMeta()
    {
        SeedLegacy(out var favDate, out _);
        var datBefore = File.ReadAllBytes(_datPath);
        var favBefore = File.ReadAllBytes(_favPath);
        var runsBefore = File.ReadAllBytes(_runsPath);

        var service = CreateService();
        var items = service.HistoryItemsCollection!;

        Assert.Equal(2, items.Count);
        var favorite = items[0];
        Assert.Equal("select fav", favorite.SQL);
        Assert.True(favorite.IsFavorite);
        Assert.Equal(HistoryRunStatus.Failed, favorite.Status);
        Assert.Equal(1234, favorite.DurationMs);
        Assert.Equal("boom", favorite.ErrorMessage);
        Assert.Equal(favDate.ToBinary(), favorite.Date.ToBinary());
        Assert.False(items[1].IsFavorite);

        Assert.True(File.Exists(_jsonlPath));
        Assert.Equal(datBefore, File.ReadAllBytes(_datPath)); // legacy files stay untouched as backup
        Assert.Equal(favBefore, File.ReadAllBytes(_favPath));
        Assert.Equal(runsBefore, File.ReadAllBytes(_runsPath));

        // Second instance reads from JSONL only, even with the legacy file gone.
        File.Delete(_datPath);
        var reopened = CreateService();
        Assert.Equal(2, reopened.HistoryItemsCollection!.Count);
        Assert.True(reopened.HistoryItemsCollection![0].IsFavorite);

        // Add after load raises HistoryChanged and persists across instances.
        var fired = false;
        service.HistoryChanged += (_, _) => fired = true;
        service.AddHistoryEntry("select new", "db1", "conn1", HistoryRunStatus.Success, 42);
        Assert.True(fired);
        Assert.Equal("select new", service.GetLatest()?.SQL);

        var afterAdd = CreateService();
        Assert.Equal(3, afterAdd.HistoryItemsCollection!.Count);
        Assert.Equal(HistoryRunStatus.Success, afterAdd.HistoryItemsCollection![^1].Status);
        Assert.Equal(42, afterAdd.HistoryItemsCollection![^1].DurationMs);

        // Favorite toggle persists through the store.
        afterAdd.SetFavorite(afterAdd.HistoryItemsCollection![1], true);
        var afterToggle = CreateService();
        Assert.True(afterToggle.HistoryItemsCollection![1].IsFavorite);
    }

    [Fact]
    public void AddHistoryEntry_BeforeFirstLoad_MigratesLegacyWithoutRaisingChanged()
    {
        SeedLegacy(out _, out _);
        var service = CreateService();

        var fired = false;
        service.HistoryChanged += (_, _) => fired = true;
        service.AddHistoryEntry("select added-first", "db1", "conn1");

        // Legacy semantics: the event fires only for a store that was already loaded.
        Assert.False(fired);

        var reopened = CreateService();
        Assert.Equal(3, reopened.HistoryItemsCollection!.Count);
        Assert.Equal("select added-first", reopened.HistoryItemsCollection![^1].SQL);
    }

    [Fact]
    public void FreshInstall_WithoutLegacyFile_StartsEmptyAndPersists()
    {
        var service = CreateService();
        Assert.Empty(service.HistoryItemsCollection!);

        service.AddHistoryEntry("select 1", "db1", "conn1", HistoryRunStatus.Success, 5);
        Assert.False(File.Exists(_datPath)); // the framed legacy file is never created anymore

        var reopened = CreateService();
        var item = Assert.Single(reopened.HistoryItemsCollection!);
        Assert.Equal("select 1", item.SQL);
        Assert.Equal(HistoryRunStatus.Success, item.Status);
    }
}
