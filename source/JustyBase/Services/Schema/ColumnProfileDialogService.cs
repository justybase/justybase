using JustyBase.Helpers;
using JustyBase.ViewModels;
using JustyBase.Views.OtherDialogs;

namespace JustyBase.Services.Schema;

public interface IColumnProfileDialogService
{
    Task ShowAsync(
        string connectionName,
        string database,
        string schema,
        string table);
}

public sealed class ColumnProfileDialogService : IColumnProfileDialogService
{
    private readonly ColumnProfileService _profileService;
    private readonly IAvaloniaSpecificHelpers _avaloniaSpecificHelpers;

    public ColumnProfileDialogService(
        ColumnProfileService profileService,
        IAvaloniaSpecificHelpers avaloniaSpecificHelpers)
    {
        _profileService = profileService;
        _avaloniaSpecificHelpers = avaloniaSpecificHelpers;
    }

    public async Task ShowAsync(
        string connectionName,
        string database,
        string schema,
        string table)
    {
        var viewModel = new ColumnProfileViewModel(
            _profileService,
            connectionName,
            database,
            schema,
            table);

        var window = new ColumnProfileWindow(viewModel)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        await window.ShowDialogOrShow(_avaloniaSpecificHelpers.GetMainWindow());
    }
}
