using JustyBase.Common.Contracts;
using JustyBase.Helpers;
using JustyBase.ViewModels;
using JustyBase.Views.OtherDialogs;

namespace JustyBase.Services.Schema;

public interface ISchemaCompareDialogService
{
    Task<SchemaCompareDialogResult?> ShowAsync(
        string sourceConnectionName,
        string sourceDatabase,
        string sourceSchema);
}

public sealed class SchemaCompareDialogService : ISchemaCompareDialogService
{
    private readonly SchemaCompareService _compareService;
    private readonly IGeneralApplicationData _generalApplicationData;
    private readonly IMessageForUserTools _messageForUserTools;
    private readonly IAvaloniaSpecificHelpers _avaloniaSpecificHelpers;

    public SchemaCompareDialogService(
        SchemaCompareService compareService,
        IGeneralApplicationData generalApplicationData,
        IMessageForUserTools messageForUserTools,
        IAvaloniaSpecificHelpers avaloniaSpecificHelpers)
    {
        _compareService = compareService;
        _generalApplicationData = generalApplicationData;
        _messageForUserTools = messageForUserTools;
        _avaloniaSpecificHelpers = avaloniaSpecificHelpers;
    }

    public async Task<SchemaCompareDialogResult?> ShowAsync(
        string sourceConnectionName,
        string sourceDatabase,
        string sourceSchema)
    {
        var viewModel = new SchemaCompareViewModel(
            _compareService,
            _generalApplicationData,
            _messageForUserTools,
            sourceConnectionName,
            sourceDatabase,
            sourceSchema);

        var window = new SchemaCompareWindow(viewModel)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        await window.ShowDialogOrShow(_avaloniaSpecificHelpers.GetMainWindow());
        return viewModel.Result;
    }
}
