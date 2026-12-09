using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Core;
using Dock.Model.Mvvm.Controls;
using JustyBase.Common.Contracts;
using JustyBase.Common.Models;
using JustyBase.Models;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Database;
using JustyBase.Services.Schema;
using System.Collections.ObjectModel;

namespace JustyBase.ViewModels.Tools;

public sealed partial class SchemaSearchViewModel : Tool, IDisposable
{
    /// <summary>
    /// Objects are grouped by type in the tree. The order puts the objects developers reach
    /// for first (tables, views, columns) above the more specialised object kinds.
    /// </summary>
    private static readonly string[] TypeOrder =
    [
        "Table",
        "View",
        "Column",
        "Procedure",
        "Function",
        "Trigger",
        "Index",
        "Partition",
        "Synonym",
        "Fluid",
        "External table",
    ];

    private static readonly Dictionary<string, int> TypeRanks = TypeOrder
        .Select((type, index) => (type, index))
        .ToDictionary(pair => pair.type, pair => pair.index, StringComparer.OrdinalIgnoreCase);

    private static int TypeRank(string type)
        => TypeRanks.TryGetValue(type, out int rank) ? rank : TypeOrder.Length;

    private static void SortSchemaItemsByTypeAndName(List<SchemaSearchItem> items)
    {
        items.Sort(static (a, b) =>
        {
            int typeOrder = TypeRank(a.Type).CompareTo(TypeRank(b.Type));
            if (typeOrder == 0)
            {
                typeOrder = string.Compare(a.Type, b.Type, StringComparison.OrdinalIgnoreCase);
            }

            if (typeOrder != 0)
            {
                return typeOrder;
            }

            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static ObservableCollection<SchemaSearchItem> ToDisplayCollection(IReadOnlyList<SchemaSearchItem> items)
    {
        var bulk = new BulkObservableCollection<SchemaSearchItem>();
        bulk.AddRange(items);
        return bulk;
    }

    /// <summary>Publishes a new result set to the bound list.</summary>
    private void PublishGridItems(ObservableCollection<SchemaSearchItem> items)
    {
        SelectedSearchItem = null;
        SchemaSearchItemCollections = items;

        OnPropertyChanged(nameof(SchemaSearchItemCollections));
        RebuildGroups();
    }

    private readonly Dictionary<string, SchemaSearchGroup> _groupsByType = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Rebuilds the type buckets used by the grouped schema tree. The item list is already
    /// sorted by type then name, so one pass is enough. Existing group instances are updated
    /// in place so the tree keeps the expansion state of a group across a new search.
    /// </summary>
    private void RebuildGroups()
    {
        var buckets = new Dictionary<string, List<SchemaSearchItem>>(StringComparer.OrdinalIgnoreCase);
        var orderedTypes = new List<string>();
        foreach (SchemaSearchItem item in SchemaSearchItemCollections)
        {
            if (!buckets.TryGetValue(item.Type, out List<SchemaSearchItem>? bucket))
            {
                bucket = [];
                buckets[item.Type] = bucket;
                orderedTypes.Add(item.Type);
            }

            bucket.Add(item);
        }

        for (int i = SchemaSearchGroups.Count - 1; i >= 0; i--)
        {
            if (!buckets.ContainsKey(SchemaSearchGroups[i].Type))
            {
                SchemaSearchGroups.RemoveAt(i);
            }
        }

        for (int i = 0; i < orderedTypes.Count; i++)
        {
            string type = orderedTypes[i];
            SchemaSearchItem[] items = buckets[type].ToArray();

            if (!_groupsByType.TryGetValue(type, out SchemaSearchGroup? group))
            {
                group = new SchemaSearchGroup(type, items);
                _groupsByType[type] = group;
            }
            else
            {
                group.UpdateItems(items);
            }

            int existingIndex = IndexOfGroup(type);
            if (existingIndex < 0)
            {
                SchemaSearchGroups.Insert(Math.Min(i, SchemaSearchGroups.Count), group);
            }
            else if (existingIndex != i)
            {
                SchemaSearchGroups.Move(existingIndex, i);
            }
        }
    }

    private int IndexOfGroup(string type)
    {
        for (int i = 0; i < SchemaSearchGroups.Count; i++)
        {
            if (string.Equals(SchemaSearchGroups[i].Type, type, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private string _statusText = "Refresh to load the schema";
    private int _resultCount;
    private int _totalCount;
    private int _definitionMatchCount;
    private bool _hasNoResults;

    /// <summary>Result/status line under the search box.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public int ResultCount
    {
        get => _resultCount;
        private set => SetProperty(ref _resultCount, value);
    }

    public int TotalCount
    {
        get => _totalCount;
        private set => SetProperty(ref _totalCount, value);
    }

    public int DefinitionMatchCount
    {
        get => _definitionMatchCount;
        private set => SetProperty(ref _definitionMatchCount, value);
    }

    /// <summary>True when a search produced no rows, used by the empty-state hint.</summary>
    public bool HasNoResults
    {
        get => _hasNoResults;
        private set => SetProperty(ref _hasNoResults, value);
    }

    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);

    private void UpdateStatusText()
    {
        if (TotalCount == 0)
        {
            StatusText = "Refresh to load the schema";
        }
        else if (string.IsNullOrWhiteSpace(SearchText))
        {
            StatusText = $"{ResultCount:N0} objects · {TotalCount:N0} indexed · search to see columns";
        }
        else if (DefinitionMatchCount > 0)
        {
            StatusText = $"{ResultCount:N0} matches · {DefinitionMatchCount:N0} in definitions";
        }
        else
        {
            StatusText = $"{ResultCount:N0} matches · {TotalCount:N0} indexed";
        }
    }

    private readonly IMessageForUserTools _messageForUserTools;
    private readonly LogToolViewModel _logToolViewModel;
    private readonly Services.Documents.IDatabaseServiceResolver? _resolver;
    private readonly SourceIndexService? _sourceIndexService;
    private ObservableCollection<SchemaSearchItem> _allItems;
    public SchemaSearchViewModel(IFactory factory, IGeneralApplicationData generalApplicationData, IMessageForUserTools messageForUserTools,
        LogToolViewModel logToolViewModel, Services.Documents.IDatabaseServiceResolver? resolver = null,
        SourceIndexService? sourceIndexService = null)
    {
        _generalApplicationData = generalApplicationData;
        _messageForUserTools = messageForUserTools;
        _logToolViewModel = logToolViewModel;
        _resolver = resolver;
        _sourceIndexService = sourceIndexService;
        this.Factory = factory;

        SchemaSearchItemCollections = new ObservableCollection<SchemaSearchItem>();
        _allItems = new ObservableCollection<SchemaSearchItem>();
        RefreshDbCmd = new AsyncRelayCommand(RefreshDb);
        GridEnabled = true;

        ConnectionName = _generalApplicationData.Config.ConnectionNameInSchemaSearch ?? string.Empty;
        SearchText = string.Empty;
        CaseSensitive = _generalApplicationData.Config.CaseSensitive;
        SearchInSource = _generalApplicationData.Config.SearchInSource;
        WholeWord = _generalApplicationData.Config.WholeWords;
        RegexMode = _generalApplicationData.Config.RegexMode;
        RefreshStartup = _generalApplicationData.Config.RefreshOnStartupInSchemaSearch;
    }

    public async Task DoubleTappedAction(SchemaSearchItem searchItem)
    {
        string[] toExpandPath = searchItem.GetPath(ConnectionName);

        if (toExpandPath.Length == 0)
        {
            return;
        }

        // A reveal is a user navigation request, not a queue of independent jobs.
        // Cancel the previous request so rapid double-clicks cannot later restore
        // stale selection/focus after the newest request has completed.
        _revealCancellationTokenSource?.Cancel();
        var revealCancellation = new CancellationTokenSource();
        _revealCancellationTokenSource = revealCancellation;

        try
        {
            DbSchemaViewModel? dbChemaViewModel = Factory?.Find(a => a is DbSchemaViewModel).FirstOrDefault() as DbSchemaViewModel;
            if (dbChemaViewModel is not null)
            {
                await dbChemaViewModel.ExpandToNodeFull(toExpandPath, revealCancellation.Token);
            }
        }
        catch (OperationCanceledException) when (revealCancellation.IsCancellationRequested)
        {
            // Expected when a newer Schema Search double-click supersedes this one.
        }
        finally
        {
            if (ReferenceEquals(_revealCancellationTokenSource, revealCancellation))
            {
                _revealCancellationTokenSource = null;
            }

            revealCancellation.Dispose();
        }
    }


    public object GridItemsSource => SchemaSearchItemCollections;
    public ObservableCollection<SchemaSearchItem> SchemaSearchItemCollections { get; set; }

    /// <summary>Result rows grouped by object type for the tree view.</summary>
    public ObservableCollection<SchemaSearchGroup> SchemaSearchGroups { get; } = [];
    public AsyncRelayCommand RefreshDbCmd { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RevealSelectedCommand))]
    public partial SchemaSearchItem? SelectedSearchItem { get; set; }

    [RelayCommand]
    private void CloseSearchDetails()
    {
        SelectedSearchItem = null;
    }

    private bool CanRevealSelected() => SelectedSearchItem is not null;

    /// <summary>Opens the selected result in the schema tree (same action as double-click).</summary>
    [RelayCommand(CanExecute = nameof(CanRevealSelected))]
    private async Task RevealSelected()
    {
        if (SelectedSearchItem is { } item)
        {
            await DoubleTappedAction(item);
        }
    }

    private async Task RefreshDb()
    {
        if (ConnectionName is null)
        {
            ConnectionName = "ENTER NAME";
            return;
        }
        RefreshEnabled = false;
        GridEnabled = false;
        StatusText = "Refreshing schema…";
        HasNoResults = false;

        try
        {
            if (_generalApplicationData.LoginDataDic.ContainsKey(ConnectionName))
            {
                // F1: prefer DI resolver; fall back to static helpers for legacy paths.
                _service = _resolver is not null
                    ? await Task.Run(() => _resolver.GetDatabaseService(_generalApplicationData, ConnectionName))
                    : await Task.Run(() => DatabaseServiceHelpers.GetDatabaseService(_generalApplicationData, ConnectionName));
                if (_service is { } service)
                {
                    var newAllItems = await Task.Run(async () =>
                    {
                        var localTempItems = new List<SchemaSearchItem>();
                        var databases = service.GetDatabases("");

                        foreach (var database in databases)
                        {
                            var schemas = service.GetSchemas(database, "");
                            foreach (var schema in schemas)
                            {
                                var obejctType = new TypeInDatabaseEnum[]
                                {
                                    TypeInDatabaseEnum.Table,
                                    TypeInDatabaseEnum.View,
                                    TypeInDatabaseEnum.Procedure,
                                    TypeInDatabaseEnum.ExternalTable,
                                    TypeInDatabaseEnum.Synonym,
                                    TypeInDatabaseEnum.Function,
                                    TypeInDatabaseEnum.Fluid,
                                    TypeInDatabaseEnum.Index,
                                    TypeInDatabaseEnum.Partition,
                                    TypeInDatabaseEnum.Trigger
                                };

                                for (int i = 0; i < obejctType.Length; i++)
                                {
                                    var tpe = obejctType[i];
                                    var objects = service.GetDbObjects(database, schema, "", tpe);
                                    foreach (DatabaseObject item in objects)
                                    {
                                        if (tpe == TypeInDatabaseEnum.Procedure)
                                        {
                                            var ll = await service.GetProceduresSignaturesFromName(database, schema, item.Name);
                                            foreach (var item2 in ll)
                                            {
                                                localTempItems.Add(new SchemaSearchItem()
                                                {
                                                    Id = item.Id,
                                                    Type = tpe.ToStringEx(),
                                                    Name = string.IsNullOrEmpty(item2.ProcedureSignature) ? item.Name : item2.ProcedureSignature,
                                                    Db = database,
                                                    Desc = item.Desc ?? string.Empty,
                                                    Schema = schema,
                                                    Owner = item.Owner,
                                                    CreationDateTime = item.CreateDateTime
                                                });
                                            }
                                        }
                                        else
                                        {
                                            localTempItems.Add(new SchemaSearchItem()
                                            {
                                                Id = item.Id,
                                                Type = tpe.ToStringEx(),
                                                Name = item.Name,
                                                Db = database,
                                                Desc = item.Desc ?? string.Empty,
                                                Schema = schema,
                                                Owner = item.Owner,
                                                CreationDateTime = item.CreateDateTime
                                            });
                                        }
                                    }
                                }

                                var columnItems = service.GetColumnsFromAllTablesAndSchemas(database, schema);
                                foreach (var (column, databaseObject) in columnItems)
                                {
                                    localTempItems.Add(new SchemaSearchItem()
                                    {
                                        Id = -1,
                                        Type = "Column",
                                        Name = column.Name,
                                        Db = database,
                                        Desc = column.Desc ?? string.Empty,
                                        Schema = schema,
                                        Owner = databaseObject.Owner,
                                        ParentType = databaseObject.TypeInDatabase.ToStringEx(),
                                        ParentName = databaseObject.Name,
                                        MoreInfo = $"column from {databaseObject.Name}({databaseObject.TypeInDatabase.ToStringEx()})",
                                        CreationDateTime = databaseObject.CreateDateTime
                                    });
                                }
                            }
                        }

                        SortSchemaItemsByTypeAndName(localTempItems);

                        return new ObservableCollection<SchemaSearchItem>(localTempItems);
                    });

                    _allItems = newAllItems;
                    await ApplyFilter();

                    await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);

                    if (SearchInSource)
                    {
                        // The definition index loads its own source snapshot; a schema
                        // refresh must invalidate it instead of re-reading the old cache.
                        _sourceIndexService?.Invalidate(ConnectionName);

                        // Re-run the filter now that the source index can see the fresh
                        // snapshot; otherwise source-only matches appear only after a later edit.
                        await ApplyFilter();
                    }
                }
                else
                {
                    _messageForUserTools.ShowSimpleMessageBoxInstance("cannot connect to database", "Warning");
                }
            }
        }
        catch (Exception e)
        {
            _generalApplicationData.GlobalLoggerObject.TrackError(e, isCrash: false);
            _logToolViewModel.AddLog(e.Message, LogMessageType.error, "Error", DateTime.Now, "schema search");
        }
        finally
        {
            RefreshEnabled = true;
            GridEnabled = true;
            if (TotalCount == 0)
            {
                StatusText = "No schema loaded — check the connection and press Refresh";
            }
        }
    }


    public void TryGoupResults(int groupLimit = GROUP_LIMIT)
    {
        // Rows are grouped by object type in the tree; the limit only guarded the old
        // flat-grid grouping experiment and stays for source compatibility.
        _ = groupLimit;
        RebuildGroups();
    }

    public string SearchText
    {
        get;
        set
        {
            SetProperty(ref field, value);
            OnPropertyChanged(nameof(HasSearchText));
            if (searchTimer is null)
            {
                searchTimer = new Avalonia.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(300)
                };
                searchTimer.Tick += Timer_Tick;
            }
            searchTimer.Stop();
            searchTimer.Start();
        }
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
        // Clearing should restore the unfiltered list immediately, not after the debounce.
        searchTimer?.Stop();
        RefreshRegex();
        AfterOptionsChange();
    }

    private Avalonia.Threading.DispatcherTimer? searchTimer;
    private const int GROUP_LIMIT = 20;
    public const int GIANT_GROUP_LIMIT = 100;

    public ISchemaSearchViewBridge? ViewBridge { get; set; }
    private void Timer_Tick(object? sender, EventArgs e)
    {
        searchTimer?.Stop();
        //GridEnabled = false;
        RefreshRegex();
        AfterOptionsChange();
        //GridEnabled = true;
    }

    [ObservableProperty]
    public partial bool RefreshEnabled { get; set; } = true;

    partial void AfterOptionsChange()
    {
        // Apply filter asynchronously to avoid UI blocking
        _ = ApplyFilter();
        TryGoupResults();
    }

    public void ForceRefreshFilter()
    {
        _ = ApplyFilter();
    }

    private CancellationTokenSource? _filterCancellationTokenSource;
    private CancellationTokenSource? _revealCancellationTokenSource;

    private async Task ApplyFilter()
    {
        // Cancel previous filter operation, but only the newest one may release the grid.
        _filterCancellationTokenSource?.Cancel();
        var filterCancellation = new CancellationTokenSource();
        _filterCancellationTokenSource = filterCancellation;
        var token = filterCancellation.Token;

        GridEnabled = false;
        string query = SearchText?.Trim() ?? string.Empty;
        string[] tokens = query.Length == 0 || WholeWord || RegexMode
            ? []
            : query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        try
        {
            Dictionary<SourceMatchKey, SourceTextHit>? sourceMatches = null;
            if (SearchInSource
                && _sourceIndexService is not null
                && _service is not null
                && !string.IsNullOrWhiteSpace(ConnectionName)
                && query.Length > 0)
            {
                try
                {
                    var result = await _sourceIndexService.SearchAsync(
                        ConnectionName,
                        new SourceTextQuery
                        {
                            Term = query,
                            CaseSensitive = CaseSensitive,
                            WholeWord = WholeWord,
                            Regex = RegexMode,
                            IgnoreComments = false,
                            ObjectTypes = ["PROCEDURE", "VIEW", "EXTERNAL TABLE", "FUNCTION", "TRIGGER"],
                            Limit = 2000,
                        },
                        refresh: false,
                        cancellationToken: token);
                    sourceMatches = new Dictionary<SourceMatchKey, SourceTextHit>();
                    foreach (var hit in result.Hits)
                    {
                        sourceMatches[SourceMatchKey.Create(hit.Object)] = hit;
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ArgumentException ex)
                {
                    // Invalid regular expression: the name/description filters already
                    // use a never-match regex in this case.
                    _generalApplicationData.GlobalLoggerObject.TrackError(ex, isCrash: false);
                    sourceMatches = [];
                }
                catch (InvalidOperationException ex)
                {
                    _generalApplicationData.GlobalLoggerObject.TrackError(ex, isCrash: false);
                    sourceMatches = [];
                }
            }

            var matches = sourceMatches;
            // Run filtering in background thread
            var filteredItems = await Task.Run(() =>
            {
                var result = new List<SchemaSearchItem>();
                foreach (var item in _allItems)
                {
                    if (token.IsCancellationRequested)
                        return null;

                    if (!IsFilterOk(item, matches, tokens))
                    {
                        continue;
                    }

                    if (matches is not null
                        && matches.TryGetValue(SourceMatchKey.Create(item), out SourceTextHit? hit))
                    {
                        result.Add(item with
                        {
                            MatchQuery = query,
                            SourceLine = hit.Line,
                            SourceSnippet = hit.Snippet,
                            SourceMatches = hit.Matches,
                        });
                    }
                    else if (query.Length > 0)
                    {
                        result.Add(item with { MatchQuery = query });
                    }
                    else
                    {
                        result.Add(item);
                    }
                }
                return result;
            }, token);

            // Check if operation was cancelled
            if (filteredItems == null || token.IsCancellationRequested)
                return;

            SortSchemaItemsByTypeAndName(filteredItems);
            var newCollection = ToDisplayCollection(filteredItems);
            PublishGridItems(newCollection);

            ResultCount = filteredItems.Count;
            TotalCount = _allItems.Count;
            DefinitionMatchCount = filteredItems.Count(static item => item.SourceLine is not null);
            HasNoResults = filteredItems.Count == 0 && query.Length > 0;
            UpdateStatusText();

            // Small delay to allow UI to render
            await Task.Delay(30);

            TryGoupResults();
        }
        catch (OperationCanceledException)
        {
            // Operation was cancelled, ignore
        }
        finally
        {
            if (ReferenceEquals(_filterCancellationTokenSource, filterCancellation))
            {
                GridEnabled = true;
            }
        }
    }

    /// <summary>Stable, case-insensitive lookup key shared by schema rows and source hits.</summary>
    private readonly record struct SourceMatchKey(string Database, string Schema, string Name, string Type)
    {
        public static SourceMatchKey Create(SchemaSearchItem item)
            => new(
                item.Db?.ToUpperInvariant() ?? "",
                item.Schema?.ToUpperInvariant() ?? "",
                SourceNameOf(item).ToUpperInvariant(),
                NormalizeType(item.Type));

        public static SourceMatchKey Create(SourceObjectRef source)
            => new(
                source.Database.ToUpperInvariant(),
                source.Schema.ToUpperInvariant(),
                source.Name.ToUpperInvariant(),
                NormalizeType(source.ObjectType));

        private static string NormalizeType(string type)
            => type.Replace(" ", "", StringComparison.Ordinal)
                .Replace("_", "", StringComparison.Ordinal)
                .ToUpperInvariant();
    }

    public void Dispose()
    {
        _filterCancellationTokenSource?.Cancel();
        _filterCancellationTokenSource?.Dispose();
        _filterCancellationTokenSource = null;

        _revealCancellationTokenSource?.Cancel();
        _revealCancellationTokenSource?.Dispose();
        _revealCancellationTokenSource = null;

        if (searchTimer is not null)
        {
            searchTimer.Tick -= Timer_Tick;
            searchTimer.Stop();
        }

        GC.SuppressFinalize(this);
    }

    [ObservableProperty]
    public partial bool ShowSettings { get; set; }

    [ObservableProperty]
    public partial bool ShowFilters { get; set; }

    private bool IsFilterOk(
        SchemaSearchItem item,
        IReadOnlyDictionary<SourceMatchKey, SourceTextHit>? sourceMatches,
        IReadOnlyList<string> tokens)
    {
        // The type/name/schema boxes are filters in their own right: without this check
        // they only took effect while a free-text search was active, which made the list
        // look far too loose.
        if (!ColumnFilters(item))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(SearchText))
        {
            // Browsing without a query stays readable; columns are reached by searching.
            return item.Type != "Column";
        }

        return MatchesText(item, tokens) || SourceSearchMatches(item, sourceMatches);
    }

    /// <summary>
    /// Free-text matching covers the object name, its parent object (a column's table or view),
    /// comments and the extra schema hint. Multi-word queries require every word to match, so
    /// "dim id" finds the ID column of DIMDATE.
    /// </summary>
    private bool MatchesText(SchemaSearchItem item, IReadOnlyList<string> tokens)
    {
        if (WholeWord || RegexMode)
        {
            return RxWholeWorld.IsMatch(item.Name ?? string.Empty)
                || RxWholeWorld.IsMatch(item.Desc ?? string.Empty)
                || RxWholeWorld.IsMatch(item.ParentName ?? string.Empty)
                || RxWholeWorld.IsMatch(item.MoreInfo ?? string.Empty);
        }

        foreach (string token in tokens)
        {
            if (!FieldContains(item.Name, token)
                && !FieldContains(item.Desc, token)
                && !FieldContains(item.ParentName, token)
                && !FieldContains(item.MoreInfo, token))
            {
                return false;
            }
        }

        return true;
    }

    private bool FieldContains(string? value, string token)
        => value is not null && value.Contains(token, _currentStringComparation);

    private bool SourceSearchMatches(
        SchemaSearchItem item,
        IReadOnlyDictionary<SourceMatchKey, SourceTextHit>? sourceMatches)
    {
        if (!SearchInSource)
        {
            return false;
        }

        if (sourceMatches is not null && item.Type != "Synonym")
        {
            return sourceMatches.ContainsKey(SourceMatchKey.Create(item));
        }

        return SearchInSource
            && item.Type is "Procedure" or "View" or "External table" or "Function" or "Trigger" or "Synonym"
            && _service is not null
            && _service.IsItemSourceContains(
                DatabaseServiceHelpers.FromStringEx(item.Type),
                item.Db,
                item.Schema,
                SourceNameOf(item),
                item.Id,
                _currentStringComparation,
                SearchText,
                null);
    }

    private static string SourceNameOf(SchemaSearchItem item)
    {
        if (item.Type != "Procedure")
        {
            return item.Name;
        }

        int parenthesis = item.Name.IndexOf('(');
        return parenthesis > 0 ? item.Name[..parenthesis].Trim() : item.Name;
    }

    private bool ColumnFilters(SchemaSearchItem item)
    {
        return (string.IsNullOrEmpty(TypeFilterString) || item.Type?.Contains(TypeFilterString, _currentStringComparation) == true)
            && (string.IsNullOrEmpty(NameFilterString) || item.Name?.Contains(NameFilterString, _currentStringComparation) == true)
            && (string.IsNullOrEmpty(ParentFilterString) || item.ParentName?.Contains(ParentFilterString, _currentStringComparation) == true)
            && (string.IsNullOrEmpty(DbFilterString) || item.Db?.Contains(DbFilterString, _currentStringComparation) == true)
            && (string.IsNullOrEmpty(DescFilterString) || item.Desc?.Contains(DescFilterString, _currentStringComparation) == true)
            && (string.IsNullOrEmpty(SchemaFilterString) || item.Schema?.Contains(SchemaFilterString, _currentStringComparation) == true)
            && (string.IsNullOrEmpty(OwnerFilterString) || item.Owner?.Contains(OwnerFilterString, _currentStringComparation) == true)
            ;
    }
}
