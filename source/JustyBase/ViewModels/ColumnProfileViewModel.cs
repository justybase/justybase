using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustyBase.Services.Schema;

namespace JustyBase.ViewModels;

/// <summary>Dialog model for the per-column profile of one table.</summary>
public sealed partial class ColumnProfileViewModel : ObservableObject
{
    private readonly ColumnProfileService _profileService;

    public ColumnProfileViewModel(
        ColumnProfileService profileService,
        string connectionName,
        string database,
        string schema,
        string table)
    {
        _profileService = profileService;
        ConnectionName = connectionName;
        Database = database;
        Schema = schema;
        Table = table;
    }

    public string ConnectionName { get; }

    public string Database { get; }

    public string Schema { get; }

    public string Table { get; }

    public string TitleText => $"Column profile — {Schema}.{Table}";

    public ObservableCollection<ColumnProfileRow> Rows { get; } = [];

    public ObservableCollection<ColumnProfileTopValue> TopValues { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedColumnText))]
    public partial ColumnProfileRow? SelectedRow { get; set; }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public string StatusText => IsLoading ? "Profiling…" : $"{Rows.Count} columns";

    public string SelectedColumnText => SelectedRow is null
        ? "Select a column, then load its top values."
        : $"Top values of {SelectedRow.ColumnName}";

    public async Task LoadAsync()
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        ErrorMessage = string.Empty;
        try
        {
            IReadOnlyList<ColumnProfileRow> rows = await _profileService.LoadProfileAsync(
                ConnectionName, Database, Schema, Table);
            Rows.Clear();
            foreach (ColumnProfileRow row in rows)
            {
                Rows.Add(row);
            }

            SelectedRow = Rows.FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadTopValues))]
    private async Task LoadTopValuesAsync()
    {
        if (SelectedRow is null)
        {
            return;
        }

        IsLoading = true;
        ErrorMessage = string.Empty;
        try
        {
            IReadOnlyList<ColumnProfileTopValue> values = await _profileService.LoadTopValuesAsync(
                ConnectionName, Database, Schema, Table, SelectedRow.ColumnName);
            TopValues.Clear();
            foreach (ColumnProfileTopValue value in values)
            {
                TopValues.Add(value);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool CanLoadTopValues() => !IsLoading && SelectedRow is not null;

    partial void OnSelectedRowChanged(ColumnProfileRow? value)
    {
        TopValues.Clear();
        (LoadTopValuesCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
    }

    partial void OnIsLoadingChanged(bool value)
        => (LoadTopValuesCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
}
