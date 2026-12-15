using System.Collections.ObjectModel;
using JustyBase.DriverIpc;
using JustyBase.ViewModels.Documents;

namespace JustyBase.Tests;

/// <summary>
/// Regression for the duplicated rows in Settings → Database extensions:
/// refreshing after an install used to clear/rebuild the ObservableCollection
/// from a thread-pool continuation, which duplicated every row in the view.
/// The in-place sync must be idempotent and preserve row identities.
/// </summary>
public sealed class DriverExtensionRowsTests
{
    private static DatabaseExtensionState State(string id, bool installed) =>
        new(id, installed, installed ? $"/ext/{id}/host" : null, installed ? "0.9.0" : null);

    [Fact]
    public void SyncTwiceKeepsSingleRowsInCatalogOrderAndUpdatesStateInPlace()
    {
        var rows = new ObservableCollection<DriverExtensionRow>();
        var installed = new HashSet<string>();

        SettingsViewModel.SyncExtensionRows(rows, DatabaseExtensionCatalog.Entries,
            id => State(id, installed.Contains(id)));
        Assert.Equal(3, rows.Count);
        Assert.Equal(["mysql", "duckdb", "oracle"], rows.Select(r => r.Id).ToArray());
        var firstMySqlRow = rows[0];
        Assert.False(firstMySqlRow.IsInstalled);

        // Simulate the post-install refresh: mysql now installed.
        installed.Add("mysql");
        SettingsViewModel.SyncExtensionRows(rows, DatabaseExtensionCatalog.Entries,
            id => State(id, installed.Contains(id)));

        Assert.Equal(3, rows.Count);
        Assert.Equal(["mysql", "duckdb", "oracle"], rows.Select(r => r.Id).ToArray());
        Assert.Same(firstMySqlRow, rows[0]);
        Assert.True(rows[0].IsInstalled);
        Assert.Contains("Installed (0.9.0)", rows[0].StateText);
        Assert.False(rows[1].IsInstalled);
    }

    [Fact]
    public void SyncRemovesStaleRowsAndAddsMissingOnes()
    {
        var rows = new ObservableCollection<DriverExtensionRow>();
        SettingsViewModel.SyncExtensionRows(rows, DatabaseExtensionCatalog.Entries,
            id => State(id, installed: false));
        Assert.Equal(3, rows.Count);

        var subset = DatabaseExtensionCatalog.Entries.Where(e => e.Id == "duckdb").ToList();
        SettingsViewModel.SyncExtensionRows(rows, subset, id => State(id, installed: true));

        Assert.Single(rows);
        Assert.Equal("duckdb", rows[0].Id);
        Assert.True(rows[0].IsInstalled);
    }
}
