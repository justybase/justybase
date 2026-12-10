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
    private readonly Services.Schema.SchemaDiagramLayoutStore _layoutStore;
    private int _loadGeneration;
    private string _layoutKey = string.Empty;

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
        IDatabaseServiceResolver resolver,
        Services.Schema.SchemaDiagramLayoutStore? layoutStore = null)
        : base(generalApplicationData, messageForUserTools, documentCloseDecisionService, activeDocumentManager)
    {
        _generalApplicationData = generalApplicationData;
        _resolver = resolver;
        _layoutStore = layoutStore ?? Services.Schema.SchemaDiagramLayoutStore.Shared;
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
        _layoutKey = Services.Schema.SchemaDiagramLayoutStore.BuildKey(connectionName, database, schema);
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

            string layoutKey = _layoutKey;
            (IReadOnlyList<SchemaDiagramTable> tables, double width, double height, IReadOnlyList<DatabaseForeignKey> foreignKeys) = await Task.Run(() =>
            {
                List<(string, IReadOnlyList<string>, IReadOnlyList<string>, IReadOnlyList<string>)> tableInputs = [];
                foreach (DatabaseObject table in service.GetDbObjects(database, schema, "", TypeInDatabaseEnum.Table))
                {
                    List<DatabaseColumn> columns = service.GetColumns(database, schema, table.Name, "").ToList();
                    tableInputs.Add((
                        table.Name,
                        columns.Select(static column => column.Name).ToList(),
                        columns.Select(static column => column.FullTypeName).ToList(),
                        columns.Where(static column => column.IsPrimaryKey).Select(static column => column.Name).ToList()));
                }

                List<DatabaseForeignKey> keys = service.GetForeignKeys(database, schema, null).ToList();
                (IReadOnlyList<SchemaDiagramTable> computedTables, double computedWidth, double computedHeight) =
                    SchemaDiagramLayout.ComputeWithTypes(tableInputs, keys, database, schema);

                // Restore a previously arranged layout when one was saved.
                IReadOnlyDictionary<string, Services.Schema.SchemaDiagramTablePosition> savedPositions = _layoutStore.Load(layoutKey);
                if (savedPositions.Count > 0 && computedTables.Count > 0)
                {
                    foreach (SchemaDiagramTable computedTable in computedTables)
                    {
                        if (savedPositions.TryGetValue(computedTable.Name, out Services.Schema.SchemaDiagramTablePosition? position))
                        {
                            computedTable.X = position.X;
                            computedTable.Y = position.Y;
                        }
                    }

                    computedWidth = Math.Max(computedWidth, computedTables.Max(static t => t.X + t.Width));
                    computedHeight = Math.Max(computedHeight, computedTables.Max(static t => t.Y + t.Height));
                }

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

    /// <summary>Persists the current table positions for this diagram's schema (called by the view after a drag).</summary>
    public void SaveLayout()
    {
        if (string.IsNullOrEmpty(_layoutKey) || Tables.Count == 0)
        {
            return;
        }

        _layoutStore.Save(_layoutKey, Tables.Select(static t => (t.Name, t.X, t.Y)));
    }

    public override bool OnClose()
    {
        SaveLayout();
        return base.OnClose();
    }
}
