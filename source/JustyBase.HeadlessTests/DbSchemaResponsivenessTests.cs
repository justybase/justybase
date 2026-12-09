using Avalonia.Threading;
using JustyBase.Models.Tools;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginDatabaseBase.Database;
using Moq;
using Xunit.Abstractions;

namespace JustyBase.HeadlessTests;

public sealed class DbSchemaResponsivenessTests : HeadlessSessionTestBase
{
    private readonly ITestOutputHelper _output;

    public DbSchemaResponsivenessTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public Task DbSchema_ExpandableNode_ShowsPlaceholderOnlyWhenLoadIsSlow() => RunOnUi(() =>
    {
        const string connectionName = "SCHEMA_EXPAND_PLACEHOLDER";
        var appData = HeadlessProductHost.CreateAppData(connectionName);
        var fakeService = DelayedDatabaseServiceMock.Create(
            delayMs: DelayedDatabaseServiceMock.DefaultInjectedDelayMs,
            tablesPerSchema: 5,
            schemas: 2,
            delayGetDatabases: true,
            delayGetSchemas: false,
            delayGetDbObjects: false);
        // Already connected: the preload branch is skipped, which is the state a
        // normal desktop session is in when the user expands the tree root.
        fakeService.SetupProperty(s => s.ConnectedLevel, DatabaseConnectedLevel.ConnectedDatabaseObjects);

        // Hold the database call on a gate instead of relying on a sleep: on a
        // loaded CI agent the load result could reach the UI thread before the
        // placeholder delay elapsed, making the assertion below flaky. With the
        // gate the load cannot finish until the placeholder has been observed.
        using var loadStarted = new ManualResetEventSlim(false);
        using var releaseLoad = new ManualResetEventSlim(false);
        fakeService
            .Setup(s => s.GetDatabases(It.IsAny<string>()))
            .Returns(() =>
            {
                loadStarted.Set();
                releaseLoad.Wait(TimeSpan.FromSeconds(30));
                return ["main"];
            });

        DatabaseServiceHelpers.RemoveCachedConnection(connectionName);
        _ = DatabaseServiceHelpers.GetDatabaseService(null, connectionName, ownDatabaseService: fakeService.Object);

        var node = new DbSchemaModel(TypeInDatabaseEnum.Connection, DatabaseTypeEnum.Sqlite, appData.Object)
        {
            Name = connectionName,
            Info = "connection",
            ConnectionName = connectionName
        };

        try
        {
            // Collapsed: reading Children must not start a load (or a connection
            // attempt). Only the seeded placeholder is present, for the chevron.
            _ = node.Children;
            Assert.Single(node.Children);
            Assert.Equal("Loading…", node.Children[0].Name);
            Assert.False(node.IsLoading);
            Assert.False(node.AreChildrenLoaded);
            Assert.False(loadStarted.Wait(TimeSpan.FromMilliseconds(200)),
                "GetDatabases was called before the node was expanded");

            node.IsExpanded = true;

            Assert.True(loadStarted.Wait(TimeSpan.FromSeconds(10)), "GetDatabases was never called after expand");

            // The "Loading" flag appears only after the placeholder delay, so a fast
            // load never flashes it; the gated load cannot finish before we observe it.
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && !node.IsLoading)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(20);
            }

            Dispatcher.UIThread.RunJobs();
            Assert.Single(node.Children);
            Assert.Equal("Loading…", node.Children[0].Name);
            Assert.True(node.IsLoading);

            releaseLoad.Set();

            deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && !node.AreChildrenLoaded)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(20);
            }

            Dispatcher.UIThread.RunJobs();
            Assert.True(node.AreChildrenLoaded);
            Assert.DoesNotContain(node.Children, c => c.Name == "Loading…");
            Assert.Contains(node.Children, c => c.Name == "main");
        }
        finally
        {
            releaseLoad.Set();
            DatabaseServiceHelpers.RemoveCachedConnection(connectionName);
        }
    });

    [Fact]
    public Task DbSchema_ConnectedNode_ReplacesPlaceholderAndRaisesChildrenLoaded() => RunOnUi(() =>
    {
        const string connectionName = "SCHEMA_EXPAND_CONNECTED";
        var appData = HeadlessProductHost.CreateAppData(connectionName);
        var fakeService = DelayedDatabaseServiceMock.Create(
            delayMs: 50,
            tablesPerSchema: 5,
            schemas: 2,
            delayGetDatabases: false,
            delayGetSchemas: false,
            delayGetDbObjects: false);
        fakeService.SetupProperty(s => s.ConnectedLevel, DatabaseConnectedLevel.ConnectedDatabaseObjects);

        DatabaseServiceHelpers.RemoveCachedConnection(connectionName);
        _ = DatabaseServiceHelpers.GetDatabaseService(null, connectionName, ownDatabaseService: fakeService.Object);

        var node = new DbSchemaModel(TypeInDatabaseEnum.Connection, DatabaseTypeEnum.Sqlite, appData.Object)
        {
            Name = connectionName,
            Info = "connection",
            ConnectionName = connectionName
        };

        var raised = 0;
        node.ChildrenLoaded += (_, _) => raised++;

        // Only expanding the node starts the load; the seeded placeholder is
        // present from construction but must not count as loaded children.
        Assert.False(node.AreChildrenLoaded);
        node.IsExpanded = true;

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline
            && (!node.AreChildrenLoaded || node.Children.Any(c => c.Name == "Loading…")))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }

        Dispatcher.UIThread.RunJobs();

        Assert.True(node.AreChildrenLoaded);
        Assert.Equal(1, raised);
        Assert.Contains(node.Children, c => c.Name == "main");
        Assert.DoesNotContain(node.Children, c => c.Name == "Loading…");

        DatabaseServiceHelpers.RemoveCachedConnection(connectionName);
    });

    [Fact]
    public Task DbSchema_ConnectionExpand_WithDelayedGetDatabases_StaysWithinStallBudget() => RunOnUi(() =>
    {
        const string connectionName = "SCHEMA_EXPAND_CONNECTION";
        const int injectedDelayMs = DelayedDatabaseServiceMock.DefaultInjectedDelayMs;

        var appData = HeadlessProductHost.CreateAppData(connectionName);
        var fakeService = DelayedDatabaseServiceMock.Create(
            delayMs: injectedDelayMs,
            tablesPerSchema: 10,
            schemas: 2,
            delayGetDatabases: true,
            delayGetSchemas: false,
            delayGetDbObjects: false);
        fakeService.SetupProperty(s => s.ConnectedLevel, DatabaseConnectedLevel.ConnectedDatabaseObjects);

        DatabaseServiceHelpers.RemoveCachedConnection(connectionName);
        _ = DatabaseServiceHelpers.GetDatabaseService(null, connectionName, ownDatabaseService: fakeService.Object);

        var node = new DbSchemaModel(TypeInDatabaseEnum.Connection, DatabaseTypeEnum.Sqlite, appData.Object)
        {
            Name = connectionName,
            Info = "connection",
            ConnectionName = connectionName
        };

        var probe = new UiResponsivenessProbe(_output);
        var snapshot = probe.RunDuring(
            "DbSchema.LoadChildrenAsync.Connection",
            () => node.LoadChildrenAsync(),
            TimeSpan.FromSeconds(15),
            injectedDelayMs: injectedDelayMs);

        ResponsivenessMetricsWriter.Append(nameof(DbSchema_ConnectionExpand_WithDelayedGetDatabases_StaysWithinStallBudget), snapshot);
        UiResponsivenessProbe.AssertWithinBudget(snapshot);

        Dispatcher.UIThread.RunJobs();
        Assert.NotEmpty(node.Children);
        Assert.DoesNotContain(node.Children, c => c.Name == "Loading…");
        Assert.Contains(node.Children, c => c.Name == "main");

        DatabaseServiceHelpers.RemoveCachedConnection(connectionName);
    });
}
