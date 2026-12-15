using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustyBase.Common.Contracts;
using JustyBase.DriverIpc;

namespace JustyBase.ViewModels.Documents;

/// <summary>One row of the Settings → Database extensions page.</summary>
public sealed partial class DriverExtensionRow(DatabaseExtensionEntry entry) : ObservableObject
{
    private readonly DatabaseExtensionEntry _entry = entry;

    /// <summary>Extension id (mysql, duckdb, ...).</summary>
    public string Id => _entry.Id;

    /// <summary>Display name.</summary>
    public string DisplayName => _entry.DisplayName;

    /// <summary>Catalog description.</summary>
    public string Description => _entry.Description;

    /// <summary>True when a downloadable package exists in the catalog.</summary>
    public bool CanInstall => DatabaseExtensionCatalog.PackageUrl(_entry) is not null;

    [ObservableProperty]
    private string _stateText = "";

    [ObservableProperty]
    private bool _isInstalled;

    [ObservableProperty]
    private bool _isBusy;

    internal void ApplyState(DatabaseExtensionState state)
    {
        IsInstalled = state.Installed;
        StateText = state.Installed
            ? $"Installed ({state.Version ?? "?"})"
            : CanInstall ? "Not installed" : "Planned — not available yet";
    }
}

/// <summary>
/// Settings → Database extensions: heavy drivers (MySQL, DuckDB) run in
/// separate NativeAOT sidecar processes and are downloaded on demand instead
/// of being linked into the installer. Installation state is file-based
/// (<c>&lt;config&gt;/extensions/&lt;id&gt;/</c>), so this page is a thin shell over
/// <see cref="DatabaseExtensionService"/>.
/// </summary>
public partial class SettingsViewModel
{
    private readonly DatabaseExtensionService _databaseExtensions = new(
        Path.Combine(IGeneralApplicationData.ConfigDirectoryEvo, "extensions"));

    /// <summary>Extension rows shown on the Database extensions page.</summary>
    public ObservableCollection<DriverExtensionRow> DriverExtensions { get; } = [];

    [ObservableProperty]
    private string _driverExtensionError = "";

    private void RefreshDriverExtensions()
    {
        // ObservableCollection must only be mutated on the UI thread: a Reset
        // raised from a thread-pool continuation (after ConfigureAwait(false)
        // in the install command) corrupted Avalonia's container realization
        // and showed every row twice.
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshDriverExtensions);
            return;
        }
        SyncExtensionRows(DriverExtensions, DatabaseExtensionCatalog.Entries, _databaseExtensions.GetState);
    }

    /// <summary>
    /// Synchronizes <paramref name="rows"/> with the catalog in place (same row
    /// objects updated via <see cref="DriverExtensionRow.ApplyState"/>, missing
    /// inserted, stale removed) — never clears, so repeated calls are idempotent
    /// and cannot duplicate rows. Must run on the UI thread when bound to a view.
    /// </summary>
    internal static void SyncExtensionRows(
        ObservableCollection<DriverExtensionRow> rows,
        IReadOnlyList<DatabaseExtensionEntry> entries,
        Func<string, DatabaseExtensionState> stateOf)
    {
        var desiredIds = new HashSet<string>(entries.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            if (!desiredIds.Contains(rows[i].Id))
                rows.RemoveAt(i);
        }

        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            var existing = rows.FirstOrDefault(r => string.Equals(r.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                var row = new DriverExtensionRow(entry);
                row.ApplyState(stateOf(entry.Id));
                rows.Insert(Math.Min(index, rows.Count), row);
            }
            else
            {
                existing.ApplyState(stateOf(entry.Id));
            }
        }
    }

    [RelayCommand]
    private async Task InstallDriverExtensionAsync(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var row = DriverExtensions.FirstOrDefault(r => r.Id == id);
        if (row is null || !row.CanInstall || row.IsBusy) return;
        row.IsBusy = true;
        DriverExtensionError = "";
        try
        {
            SidecarClient.Release(new DriverLaunchInfo(_databaseExtensions.GetInstalledExePath(id)));
            // No ConfigureAwait(false): the finally block refreshes the
            // ObservableCollection and must resume on the UI thread.
            await _databaseExtensions.InstallAsync(id);
        }
        catch (Exception ex)
        {
            DriverExtensionError = ex.Message;
        }
        finally
        {
            row.IsBusy = false;
            RefreshDriverExtensions();
        }
    }

    [RelayCommand]
    private void RemoveDriverExtension(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var row = DriverExtensions.FirstOrDefault(r => r.Id == id);
        if (row is null || row.IsBusy) return;
        row.IsBusy = true;
        DriverExtensionError = "";
        try
        {
            SidecarClient.Release(new DriverLaunchInfo(_databaseExtensions.GetInstalledExePath(id)));
            _databaseExtensions.Remove(id);
        }
        catch (Exception ex)
        {
            DriverExtensionError = ex.Message;
        }
        finally
        {
            row.IsBusy = false;
            RefreshDriverExtensions();
        }
    }
}
