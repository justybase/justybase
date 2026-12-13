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
        DriverExtensions.Clear();
        foreach (var entry in DatabaseExtensionCatalog.Entries)
        {
            var row = new DriverExtensionRow(entry);
            row.ApplyState(_databaseExtensions.GetState(entry.Id));
            DriverExtensions.Add(row);
        }
    }

    [RelayCommand]
    private async Task InstallDriverExtensionAsync(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var row = DriverExtensions.FirstOrDefault(r => r.Id == id);
        if (row is null || !row.CanInstall) return;
        row.IsBusy = true;
        DriverExtensionError = "";
        try
        {
            SidecarClient.Release(new DriverLaunchInfo(_databaseExtensions.GetInstalledExePath(id)));
            await _databaseExtensions.InstallAsync(id).ConfigureAwait(false);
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
        if (row is null) return;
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
