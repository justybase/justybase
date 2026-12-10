using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustyBase.Common.Contracts;
using JustyBase.Services.Schema;

namespace JustyBase.ViewModels;

/// <summary>Dialog model for comparing one schema against another connection's schema.</summary>
public sealed partial class SchemaCompareViewModel : ObservableObject
{
    private readonly SchemaCompareService _compareService;
    private readonly IMessageForUserTools _messageForUserTools;

    public SchemaCompareViewModel(
        SchemaCompareService compareService,
        IGeneralApplicationData generalApplicationData,
        IMessageForUserTools messageForUserTools,
        string sourceConnectionName,
        string sourceDatabase,
        string sourceSchema)
    {
        _compareService = compareService;
        _messageForUserTools = messageForUserTools;
        SourceConnectionName = sourceConnectionName;
        SourceDatabase = sourceDatabase;
        SourceSchema = sourceSchema;
        TargetSchema = sourceSchema;

        foreach (string connection in generalApplicationData.LoginDataDic.Keys.OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            ConnectionNames.Add(connection);
        }

        SelectedTargetConnection = ConnectionNames.FirstOrDefault(
            name => !string.Equals(name, sourceConnectionName, StringComparison.OrdinalIgnoreCase))
            ?? ConnectionNames.FirstOrDefault();
        if (SelectedTargetConnection is not null
            && generalApplicationData.LoginDataDic.TryGetValue(SelectedTargetConnection, out var target))
        {
            TargetDatabase = target.Database ?? sourceDatabase;
        }
        else
        {
            TargetDatabase = sourceDatabase;
        }
    }

    public ObservableCollection<string> ConnectionNames { get; } = [];

    public string SourceConnectionName { get; }

    public string SourceDatabase { get; }

    public string SourceSchema { get; }

    public string SourceDescription => $"{SourceConnectionName} ({SourceDatabase}.{SourceSchema})";

    [ObservableProperty]
    public partial string? SelectedTargetConnection { get; set; }

    [ObservableProperty]
    public partial string TargetDatabase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TargetSchema { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCompare))]
    public partial bool IsComparing { get; private set; }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool CanCompare => !IsComparing && !string.IsNullOrWhiteSpace(SelectedTargetConnection);

    /// <summary>Set by the window; invoked after a successful compare so the dialog closes.</summary>
    public Action? CloseAction { get; set; }

    /// <summary>The compare outcome, available after the dialog closes successfully.</summary>
    public SchemaCompareDialogResult? Result { get; private set; }

    [RelayCommand(CanExecute = nameof(CanCompare))]
    private async Task CompareAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedTargetConnection))
        {
            ErrorMessage = "Select a target connection.";
            return;
        }

        IsComparing = true;
        ErrorMessage = string.Empty;
        try
        {
            Result = await _compareService.CompareAsync(
                SourceConnectionName,
                SourceDatabase,
                SourceSchema,
                SelectedTargetConnection,
                TargetDatabase,
                TargetSchema);
            CloseAction?.Invoke();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            ErrorMessage = ex.Message;
            _messageForUserTools.ShowSimpleMessageBoxInstance(ex.Message, "Schema compare");
        }
        finally
        {
            IsComparing = false;
        }
    }

    [RelayCommand]
    private void Cancel() => CloseAction?.Invoke();
}
