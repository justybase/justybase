using CommunityToolkit.Mvvm.ComponentModel;
using JustyBase.Common.Contracts;
using JustyBase.Helpers;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.Services;
using JustyBase.Services.Documents;

namespace JustyBase.ViewModels.Documents;

/// <summary>
/// Schema (ERD) diagram document: tables and foreign keys of one schema, laid out
/// by FK dependency depth. Loaded on demand from the schema tree context menu.
/// </summary>
public sealed partial class SchemaDiagramDocumentViewModel : DocumentBaseVM
{
    public const string DocumentId = "SchemaDiagram";

    private readonly IGeneralApplicationData _generalApplicationData;
    private readonly IDatabaseServiceResolver _resolver;
    private int _loadGeneration;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<SchemaDiagramTable> Tables { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<DatabaseForeignKey> ForeignKeys { get; private set; } = [];

    [ObservableProperty]
    public partial double CanvasWidth { get; private set; }

    [ObservableProperty]
    public partial double CanvasHeight { get; private set; }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public SchemaDiagramDocumentViewModel(
        IGeneralApplicationData generalApplicationData,
        IMessageForUserTools messageForUserTools,
        IDocumentCloseDecisionService documentCloseDecisionService,
        IActiveDocumentManager activeDocumentManager,
        IDatabaseServiceResolver resolver)
        : base(generalApplicationData, messageForUserTools, documentCloseDecisionService, activeDocumentManager)
    {
        _generalApplicationData = generalApplicationData;
        _resolver = resolver;
        Id = DocumentId;
        Title = "Diagram";
        CanClose = true;
        CanFloat = false;
        DockCapabilityHelper.SyncOverridesFromFlags(this);
    }

    public async Task LoadAsync(string connectionName, string database, string schema)
    {
        // One document instance serves every schema, so a slow load must never overwrite
        // the results of a newer request.
        int generation = ++_loadGeneration;
        Title = $"Diagram: {database}.{schema}";
        ErrorMessage = string.Empty;
        IsLoading = true;
        try
        {
            IDatabaseService? service = _resolver.GetDatabaseService(_generalApplicationData, connectionName);
            if (service is null)
            {
                ErrorMessage = $"Connection '{connectionName}' is not available.";
                return;
            }

            (IReadOnlyList<SchemaDiagramTable> tables, double width, double height, IReadOnlyList<DatabaseForeignKey> foreignKeys) = await Task.Run(() =>
            {
                List<(string, IReadOnlyList<string>, IReadOnlyList<string>)> tableInputs = [];
                foreach (DatabaseObject table in service.GetDbObjects(database, schema, "", TypeInDatabaseEnum.Table))
                {
                    List<DatabaseColumn> columns = service.GetColumns(database, schema, table.Name, "").ToList();
                    tableInputs.Add((
                        table.Name,
                        columns.Select(static column => column.Name).ToList(),
                        columns.Where(static column => column.IsPrimaryKey).Select(static column => column.Name).ToList()));
                }

                List<DatabaseForeignKey> keys = service.GetForeignKeys(database, schema, null).ToList();
                (IReadOnlyList<SchemaDiagramTable> computedTables, double computedWidth, double computedHeight) =
                    SchemaDiagramLayout.Compute(tableInputs, keys, database, schema);
                return (computedTables, computedWidth, computedHeight, (IReadOnlyList<DatabaseForeignKey>)keys);
            });

            if (generation != _loadGeneration)
            {
                return;
            }

            await UiThreadMarshal.InvokeAsync(() =>
            {
                if (generation != _loadGeneration)
                {
                    return;
                }

                Tables = tables;
                ForeignKeys = foreignKeys;
                CanvasWidth = width;
                CanvasHeight = height;
                if (tables.Count == 0)
                {
                    ErrorMessage = $"No tables found in {database}.{schema}.";
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (generation == _loadGeneration)
            {
                await UiThreadMarshal.InvokeAsync(() => ErrorMessage = ex.Message);
            }
        }
        finally
        {
            if (generation == _loadGeneration)
            {
                await UiThreadMarshal.InvokeAsync(() => IsLoading = false);
            }
        }
    }
}
