using CommunityToolkit.Mvvm.ComponentModel;
using JustyBase.Common.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginDatabaseBase.Database;
using System.Collections.ObjectModel;

namespace JustyBase.Models.Tools;

public sealed partial class DbSchemaModel
{
    [ObservableProperty]
    public partial DbSchemaModel Self { get; set; }

    [ObservableProperty]
    public partial string Info { get; set; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial bool IsExpandedable { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string? LoadError { get; set; }

    private readonly IGeneralApplicationData _generalApplicationData;
    private readonly Services.Documents.IDatabaseServiceResolver? _resolver;

    /// <summary>
    /// F1: Global fallback so manually-constructed models (new DbSchemaModel(...))
    /// can resolve via DI without threading the resolver through every call site.
    /// Set once from the composition root; per-instance ctor param takes precedence.
    /// </summary>
    public static Func<Services.Documents.IDatabaseServiceResolver?>? ResolverProvider { get; set; }

    public DbSchemaModel(TypeInDatabaseEnum typeInDatabase, DatabaseTypeEnum databaseTypeEnum, IGeneralApplicationData generalApplicationData, Services.Documents.IDatabaseServiceResolver? resolver = null)
    {
        _generalApplicationData = generalApplicationData;
        _resolver = resolver ?? ResolverProvider?.Invoke();
        DatabaseTypeEnumValue = databaseTypeEnum;
        ActualTypeInDatabase = typeInDatabase;
        IsExpandedable = GetExpInfo();
        Self = this;
        if (IsExpandedable)
        {
            // Seed a placeholder so the tree shows the expand chevron without loading
            // (and, for connection roots, without connecting). Real children replace it
            // when the node is first expanded; see OnIsExpandedChanged.
            _children.Add(CreateLoadingPlaceholder());
        }
    }

    private DbSchemaModel CreateLoadingPlaceholder() => new(
        TypeInDatabaseEnum.otherNoneEntry, DatabaseTypeEnumValue, _generalApplicationData, _resolver)
    {
        Name = "Loading…",
        Parent = this,
        ConnectionName = ConnectionName,
        IsExpandedable = false,
    };

    private bool GetExpInfo()
    {
        return ActualTypeInDatabase switch
        {
            TypeInDatabaseEnum.ColumnDataType => false,
            TypeInDatabaseEnum.ColumnDataTypeNullInfo => false,
            TypeInDatabaseEnum.ColumnComment => false,
            TypeInDatabaseEnum.otherNoneEntry => false,
            _ => true
        };
    }

    private bool _childrenLoaded;
    private Task? _loadChildrenTask;
    private CancellationTokenSource? _loadCts;
    private int _loadGeneration;
    private const int MaxChildrenBeforeTruncation = 500;
    private const int MaxErrorMessageLength = 200;

    /// <summary>
    /// Fast schema loads finish in a few milliseconds. Showing the loading row
    /// immediately made those expansions push an extra "Loading…" row and the
    /// user had to click again after it vanished, so it is shown only when the
    /// load is actually slow.
    /// </summary>
    internal static TimeSpan LoadingPlaceholderDelay { get; set; } = TimeSpan.FromMilliseconds(120);

    public void ClearChildren()
    {
        // Bump the generation first so an in-flight load cannot resurrect its
        // results (or null out a newer task) after this reset.
        _loadGeneration++;

        var cts = _loadCts;
        _loadCts = null;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already finished; the owning load disposes it.
            }
        }

        _children.Clear();
        if (IsExpandedable)
        {
            _children.Add(CreateLoadingPlaceholder());
        }

        _childrenLoaded = false;
        _loadChildrenTask = null;
        LoadError = null;
        IsLoading = false;
    }

    private readonly ObservableCollection<DbSchemaModel> _children = [];

    /// <summary>
    /// F1: Prefer DI resolver; fall back to static helpers for legacy paths.
    /// </summary>
    internal JustyBase.PluginCommon.Contracts.IDatabaseService? ResolveService(string? connectionName, bool forceRefresh = false)
    {
        if (string.IsNullOrWhiteSpace(connectionName))
        {
            return null;
        }

        if (_resolver is not null)
        {
            return _resolver.GetDatabaseService(_generalApplicationData, connectionName, forceRefresh: forceRefresh);
        }

        return DatabaseServiceHelpers.GetDatabaseService(_generalApplicationData, connectionName, forceRefresh: forceRefresh);
    }

    internal Services.Documents.IDatabaseServiceResolver? Resolver => _resolver;

    /// <summary>True once children were loaded. Reading <see cref="Children"/> never starts a load.</summary>
    public bool AreChildrenLoaded => _childrenLoaded;

    /// <summary>Children without the side effect of starting a load.</summary>
    public IReadOnlyList<DbSchemaModel> LoadedChildren => _children;

    /// <summary>Raised on the UI thread after a node's children were replaced.</summary>
    public event EventHandler? ChildrenLoaded;

    /// <summary>
    /// Side-effect-free: the tree binds this for every realized item, so starting a load
    /// here would connect to every database at startup. Expandable nodes carry a seeded
    /// "Loading…" placeholder (see constructor) so the chevron shows without loading;
    /// the real load starts when the node is expanded (<see cref="OnIsExpandedChanged(bool)"/>)
    /// or when a caller explicitly awaits <see cref="LoadChildrenAsync(CancellationToken)"/>.
    /// </summary>
    public ObservableCollection<DbSchemaModel> Children => _children;

    partial void OnIsExpandedChanged(bool value)
    {
        if (!value || !IsExpandedable || _childrenLoaded || _loadChildrenTask is not null)
        {
            return;
        }

        // The constructor-seeded placeholder captured ConnectionName before the object
        // initializer ran; refresh it so context actions on the placeholder row resolve.
        if (_children.Count == 1 && _children[0].ActualTypeInDatabase == TypeInDatabaseEnum.otherNoneEntry)
        {
            _children[0].ConnectionName = ConnectionName;
        }

        _ = LoadChildrenAsync();
    }

    public Task LoadChildrenAsync(CancellationToken cancellationToken = default)
    {
        if (_childrenLoaded)
            return Task.CompletedTask;

        if (_loadChildrenTask is not null)
            return _loadChildrenTask;

        var previousCts = _loadCts;
        if (previousCts is not null)
        {
            try
            {
                previousCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The owning load already released it.
            }
        }

        var generation = ++_loadGeneration;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loadCts = cts;
        _loadChildrenTask = LoadChildrenCoreAsync(cts, generation);
        return _loadChildrenTask;
    }

    private async Task LoadChildrenCoreAsync(CancellationTokenSource cts, int generation)
    {
        var cancellationToken = cts.Token;
        bool expandedWhenLoadStarted = IsExpanded;
        IsLoading = false;
        LoadError = null;
        _ = ShowLoadingPlaceholderAfterDelayAsync(cts, generation);
        try
        {

            // F1: connected-level check prefers resolver when available.
            var connectedLevel = _resolver is not null && !string.IsNullOrWhiteSpace(Name)
                ? _resolver.GetCachedServices().FirstOrDefault(s => s.Name == Name)?.ConnectedLevel
                    ?? DatabaseConnectedLevel.NotConnected
                : DatabaseServiceHelpers.GetDatabaseConnectedLevel(Name);
            if (ActualTypeInDatabase == TypeInDatabaseEnum.Connection
                && connectedLevel < DatabaseConnectedLevel.ConnectedDatabaseObjects)
            {
                try
                {
                    await Task.Run(() => ResolveService(Name))
                        .ConfigureAwait(false);
                }
                catch
                {
                    // Database connection preload failed - will retry on demand when user expands nodes
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            var loadedChildren = await Task.Run(() =>
            {
                var collection = new ObservableCollection<DbSchemaModel>();
                LoadChildren(collection);
                return collection;
            }, cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (generation != _loadGeneration)
                {
                    // A reset or newer load superseded this one; drop the results.
                    return;
                }

                _children.Clear();
                if (loadedChildren.Count > MaxChildrenBeforeTruncation)
                {
                    for (var i = 0; i < MaxChildrenBeforeTruncation; i++)
                    {
                        _children.Add(loadedChildren[i]);
                    }

                    _children.Add(new DbSchemaModel(TypeInDatabaseEnum.otherNoneEntry, DatabaseTypeEnumValue, _generalApplicationData, _resolver)
                    {
                        Name = $"… +{loadedChildren.Count - MaxChildrenBeforeTruncation} more (use search)",
                        Parent = this,
                        ConnectionName = ConnectionName,
                        IsExpandedable = false,
                    });
                }
                else
                {
                    foreach (var child in loadedChildren)
                    {
                        _children.Add(child);
                    }
                }

                _childrenLoaded = true;
                IsLoading = false;
                if (expandedWhenLoadStarted && !IsExpanded)
                {
                    // The user asked to expand this node; the hierarchical model can
                    // drop the state while the placeholder rows are replaced, so the
                    // original intent is applied again as soon as data is available.
                    IsExpanded = true;
                }

                ChildrenLoaded?.Invoke(this, EventArgs.Empty);
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // Keep previous children on cancel; a newer load superseded this one.
                if (generation == _loadGeneration)
                {
                    RemovePlaceholder();
                    IsLoading = false;
                }
            });
        }
        catch (Exception ex)
        {
            // Never swallow schema-load failures silently: in trimmed/AOT
            // builds the first symptom of an incompatible API is an empty
            // tree, and without this log entry there is nothing to diagnose.
            _generalApplicationData.GlobalLoggerObject.TrackError(ex, isCrash: false);
            if (generation == _loadGeneration)
            {
                _loadChildrenTask = null;
            }

            var rawMessage = ex.Message;
            var message = SummarizeError(rawMessage);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (generation != _loadGeneration)
                {
                    return;
                }

                _children.Clear();
                _children.Add(new DbSchemaModel(TypeInDatabaseEnum.otherNoneEntry, DatabaseTypeEnumValue, _generalApplicationData, _resolver)
                {
                    Name = $"⚠ {message}",
                    Parent = this,
                    ConnectionName = ConnectionName,
                    IsExpandedable = false,
                });
                LoadError = rawMessage;
                IsLoading = false;
                ChildrenLoaded?.Invoke(this, EventArgs.Empty);
            });
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
            }

            cts.Dispose();
        }
    }

    /// <summary>
    /// Flags the node as loading only when the load is still running after
    /// <see cref="LoadingPlaceholderDelay"/>, so fast loads never flash the "Loading"
    /// label. The seeded placeholder child already keeps the row present (and the
    /// expand chevron visible); a missing one is added here for safety.
    /// </summary>
    private async Task ShowLoadingPlaceholderAfterDelayAsync(CancellationTokenSource cts, int generation)
    {
        try
        {
            await Task.Delay(LoadingPlaceholderDelay, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (generation != _loadGeneration
                || _childrenLoaded
                || LoadError is not null
                || !IsExpandedable)
            {
                return;
            }

            IsLoading = true;
            if (_children.Count == 0)
            {
                _children.Add(CreateLoadingPlaceholder());
            }
        });
    }

    private void RemovePlaceholder()
    {
        // Keep the seeded placeholder so a cancelled load does not collapse the node
        // (it needs its chevron back); a successful load clears the whole collection
        // before adding the real children.
        if (_children.Count == 0 && IsExpandedable)
        {
            _children.Add(CreateLoadingPlaceholder());
        }
    }

    /// <summary>
    /// Provider messages can be multi-line and echo server details; keep the tree
    /// node readable and let the full text live in the log / <see cref="LoadError"/>.
    /// </summary>
    private static string SummarizeError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "Failed to load schema";
        }

        var firstLine = message
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(line => !string.IsNullOrWhiteSpace(line))?
            .Trim();

        if (string.IsNullOrEmpty(firstLine))
        {
            return "Failed to load schema";
        }

        return firstLine.Length <= MaxErrorMessageLength
            ? firstLine
            : firstLine[..MaxErrorMessageLength] + "…";
    }
}
