using JustyBase.Common.Contracts;
using JustyBase.Helpers.Shared;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.Services;
using JustyBase.Services.Audit;
using JustyBase.Services.Documents;
using Moq;

namespace JustyBase.Tests;

public sealed class SqlRunOrchestrationServiceTests
{
    [Fact]
    public async Task ExecuteAsync_WhenDatabaseServiceIsMissing_DispatchesWarningAndSkipsExecution()
    {
        var runPreparationService = new Mock<ISqlRunPreparationService>();
        runPreparationService
            .Setup(x => x.InitializeDatabaseServiceAsync("main"))
            .ReturnsAsync((IDatabaseService?)null);

        var executionService = new Mock<ISqlExecutionService>(MockBehavior.Strict);
        var executionStateService = new Mock<ISqlExecutionStateService>();
        executionStateService.SetupProperty(x => x.GlobalAbortUpperBound, 0);

        var resultDispatcherService = new Mock<ISqlResultDispatcherService>();
        var request = CreateRequest();
        var sut = CreateService(
            runPreparationService,
            executionService,
            executionStateService,
            resultDispatcherService);

        var result = await sut.ExecuteAsync(request);

        Assert.Equal(SqlRunOrchestrationStatus.MissingConnection, result.Status);
        resultDispatcherService.Verify(
            x => x.DispatchWarningResult(
                request.InstanceId,
                request.ResultManager,
                request.ExecutionSettings.LocalTitle,
                request.GlobalQueryNumber,
                ref It.Ref<int>.IsAny,
                null),
            Times.Once);
        executionService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_WhenDatabaseServiceIsAvailable_SynchronizesDatabasesAndExecutesQuery()
    {
        var databaseService = new Mock<IDatabaseService>();
        databaseService.Setup(x => x.GetDatabases("")).Returns(["MAIN"]);

        var runPreparationService = new Mock<ISqlRunPreparationService>();
        runPreparationService
            .Setup(x => x.InitializeDatabaseServiceAsync("main"))
            .ReturnsAsync(databaseService.Object);

        var executionStateService = new Mock<ISqlExecutionStateService>();
        executionStateService.SetupProperty(x => x.GlobalAbortUpperBound, 0);

        string? selectedDatabasePassedToExecution = null;
        var executionService = new Mock<ISqlExecutionService>();
        executionService
            .Setup(x => x.ExecuteSqlAsync(
                It.IsAny<ISqlExecutionBridge>(),
                It.IsAny<SqlDocumentViewModelHelper.SqlExecutionPlan>(),
                5,
                0,
                "Run 1",
                "Grid",
                "SELECT 1",
                false,
                false,
                string.Empty,
                databaseService.Object,
                "main",
                It.IsAny<string>(),
                It.IsAny<Action<string>>(),
                17))
            .Callback<ISqlExecutionBridge, SqlDocumentViewModelHelper.SqlExecutionPlan, int, int, string, string, string, bool, bool, string, IDatabaseService, string, string, Action<string>, int>(
                (_, _, _, _, _, _, _, _, _, _, _, _, selectedDatabase, _, _) => selectedDatabasePassedToExecution = selectedDatabase)
            .Returns(Task.CompletedTask);

        var addedDatabases = new List<string>();
        string? selectedDatabase = null;
        var request = CreateRequest(
            selectedDatabase: string.Empty,
            currentDatabases: [],
            addDatabase: addedDatabases.Add,
            updateSelectedDatabase: databaseName => selectedDatabase = databaseName);
        var sut = CreateService(
            runPreparationService,
            executionService,
            executionStateService);

        var result = await sut.ExecuteAsync(request);

        Assert.Equal(SqlRunOrchestrationStatus.Completed, result.Status);
        Assert.Equal(["MAIN"], addedDatabases);
        Assert.Equal("MAIN", selectedDatabase);
        Assert.Equal("MAIN", selectedDatabasePassedToExecution);
        executionService.VerifyAll();
    }

    [Fact]
    public async Task ExecuteAsync_WhenExecutionThrows_DispatchesRuntimeErrorAndReturnsFailed()
    {
        var databaseService = new Mock<IDatabaseService>();
        databaseService.Setup(x => x.GetDatabases("")).Returns([]);

        var runPreparationService = new Mock<ISqlRunPreparationService>();
        runPreparationService
            .Setup(x => x.InitializeDatabaseServiceAsync("main"))
            .ReturnsAsync(databaseService.Object);

        var executionStateService = new Mock<ISqlExecutionStateService>();
        executionStateService.SetupProperty(x => x.GlobalAbortUpperBound, 0);

        var exception = new InvalidOperationException("boom");
        var executionService = new Mock<ISqlExecutionService>();
        executionService
            .Setup(x => x.ExecuteSqlAsync(
                It.IsAny<ISqlExecutionBridge>(),
                It.IsAny<SqlDocumentViewModelHelper.SqlExecutionPlan>(),
                It.IsAny<int>(),
                It.IsAny<int>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool>(),
                It.IsAny<bool>(),
                It.IsAny<string>(),
                It.IsAny<IDatabaseService>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Action<string>>(),
                It.IsAny<int>()))
            .ThrowsAsync(exception);

        var resultDispatcherService = new Mock<ISqlResultDispatcherService>();
        var simpleLogger = new Mock<ISimpleLogger>();
        var messageForUserTools = new Mock<IMessageForUserTools>();
        var request = CreateRequest();
        var sut = CreateService(
            runPreparationService,
            executionService,
            executionStateService,
            resultDispatcherService,
            simpleLogger: simpleLogger,
            messageForUserTools: messageForUserTools);

        var result = await sut.ExecuteAsync(request);

        Assert.Equal(SqlRunOrchestrationStatus.Failed, result.Status);
        simpleLogger.Verify(x => x.TrackError(exception, false), Times.Once);
        messageForUserTools.Verify(x => x.ShowSimpleMessageBoxInstance(exception), Times.Once);
        resultDispatcherService.Verify(
            x => x.DispatchRuntimeErrorResult(
                request.InstanceId,
                request.ResultManager,
                request.ExecutionSettings.LocalTitle,
                request.GlobalQueryNumber,
                ref It.Ref<int>.IsAny,
                exception),
            Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_ReadOnlyConnection_BlocksMutatingStatementBeforeExecution()
    {
        var databaseService = new Mock<IDatabaseService>();
        var runPreparationService = new Mock<ISqlRunPreparationService>();
        runPreparationService
            .Setup(x => x.InitializeDatabaseServiceAsync("main"))
            .ReturnsAsync(databaseService.Object);

        var executionService = new Mock<ISqlExecutionService>(MockBehavior.Strict);
        var executionStateService = new Mock<ISqlExecutionStateService>();
        executionStateService.SetupProperty(x => x.GlobalAbortUpperBound, 0);

        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupGet(x => x.LoginDataDic).Returns(new Dictionary<string, LoginDataModel>
        {
            ["MAIN"] = new LoginDataModel
            {
                ConnectionName = "MAIN",
                Driver = "NetezzaSQL",
                SafetyMode = ConnectionSafetyMode.ReadOnly
            }
        });
        var audit = new Mock<IAuditService>();
        var messageForUserTools = new Mock<IMessageForUserTools>();

        var sut = new SqlRunOrchestrationService(
            runPreparationService.Object,
            executionService.Object,
            executionStateService.Object,
            Mock.Of<ISqlResultDispatcherService>(),
            new DatabaseListSyncService(),
            new SqlRunLifecycleService(),
            Mock.Of<ISimpleLogger>(),
            messageForUserTools.Object,
            appData.Object,
            audit.Object);

        SqlRunOrchestrationRequest request = CreateRequest() with
        {
            ExecutionPlan = new SqlDocumentViewModelHelper.SqlExecutionPlan(
                SingleCommand: false,
                TabsWithRows: true,
                TimeoutOverride: false,
                ForcedTimeout: 30,
                ContinueOnError: false,
                SqlStatements: ["DELETE FROM t WHERE id = 1"]),
            Query = "DELETE FROM t WHERE id = 1"
        };

        SqlRunOrchestrationResult result = await sut.ExecuteAsync(request);

        Assert.Equal(SqlRunOrchestrationStatus.Skipped, result.Status);
        executionService.VerifyNoOtherCalls();
        audit.Verify(a => a.Record(It.Is<AuditEventDraft>(d =>
            d.Outcome == AuditOutcomes.Blocked && d.Actor == AuditActors.User)), Times.Once);
        messageForUserTools.Verify(m => m.ShowSimpleMessageBoxInstance(
            It.Is<string>(s => s.Contains("read-only", StringComparison.OrdinalIgnoreCase)),
            "Execution blocked"), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_SingleCommandBatch_BlocksWriteHiddenBehindRead()
    {
        var databaseService = new Mock<IDatabaseService>();
        var runPreparationService = new Mock<ISqlRunPreparationService>();
        runPreparationService
            .Setup(x => x.InitializeDatabaseServiceAsync("main"))
            .ReturnsAsync(databaseService.Object);

        var executionService = new Mock<ISqlExecutionService>(MockBehavior.Strict);
        var executionStateService = new Mock<ISqlExecutionStateService>();
        executionStateService.SetupProperty(x => x.GlobalAbortUpperBound, 0);

        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupGet(x => x.LoginDataDic).Returns(new Dictionary<string, LoginDataModel>
        {
            ["MAIN"] = new LoginDataModel
            {
                ConnectionName = "MAIN",
                Driver = "NetezzaSQL",
                SafetyMode = ConnectionSafetyMode.ReadOnly
            }
        });
        var audit = new Mock<IAuditService>();
        var messageForUserTools = new Mock<IMessageForUserTools>();

        var sut = new SqlRunOrchestrationService(
            runPreparationService.Object,
            executionService.Object,
            executionStateService.Object,
            Mock.Of<ISqlResultDispatcherService>(),
            new DatabaseListSyncService(),
            new SqlRunLifecycleService(),
            Mock.Of<ISimpleLogger>(),
            messageForUserTools.Object,
            appData.Object,
            audit.Object);

        // Single-command mode sends the whole batch as one item; the gate must
        // split it, otherwise the leading SELECT hides the DELETE.
        SqlRunOrchestrationRequest request = CreateRequest() with
        {
            ExecutionPlan = new SqlDocumentViewModelHelper.SqlExecutionPlan(
                SingleCommand: true,
                TabsWithRows: true,
                TimeoutOverride: false,
                ForcedTimeout: 30,
                ContinueOnError: false,
                SqlStatements: ["SELECT 1; DELETE FROM t"]),
            Query = "SELECT 1; DELETE FROM t"
        };

        SqlRunOrchestrationResult result = await sut.ExecuteAsync(request);

        Assert.Equal(SqlRunOrchestrationStatus.Skipped, result.Status);
        executionService.VerifyNoOtherCalls();
        audit.Verify(a => a.Record(It.Is<AuditEventDraft>(d =>
            d.Outcome == AuditOutcomes.Blocked && d.Actor == AuditActors.User)), Times.Once);
        messageForUserTools.Verify(m => m.ShowSimpleMessageBoxInstance(
            It.Is<string>(s => s.Contains("read-only", StringComparison.OrdinalIgnoreCase)),
            "Execution blocked"), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_ProductionConfirmation_CoversWholeRun()
    {
        var databaseService = new Mock<IDatabaseService>();
        databaseService.Setup(x => x.GetDatabases("")).Returns([]);
        var runPreparationService = new Mock<ISqlRunPreparationService>();
        runPreparationService
            .Setup(x => x.InitializeDatabaseServiceAsync("main"))
            .ReturnsAsync(databaseService.Object);

        SqlDocumentViewModelHelper.SqlExecutionPlan? executedPlan = null;
        var executionService = new Mock<ISqlExecutionService>();
        executionService
            .Setup(x => x.ExecuteSqlAsync(
                It.IsAny<ISqlExecutionBridge>(),
                It.IsAny<SqlDocumentViewModelHelper.SqlExecutionPlan>(),
                It.IsAny<int>(),
                It.IsAny<int>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool>(),
                It.IsAny<bool>(),
                It.IsAny<string>(),
                It.IsAny<IDatabaseService>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Action<string>>(),
                It.IsAny<int>()))
            .Callback<ISqlExecutionBridge, SqlDocumentViewModelHelper.SqlExecutionPlan, int, int, string, string, string, bool, bool, string, IDatabaseService, string, string, Action<string>, int>(
                (_, plan, _, _, _, _, _, _, _, _, _, _, _, _, _) => executedPlan = plan)
            .Returns(Task.CompletedTask);

        var executionStateService = new Mock<ISqlExecutionStateService>();
        executionStateService.SetupProperty(x => x.GlobalAbortUpperBound, 0);

        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupGet(x => x.LoginDataDic).Returns(new Dictionary<string, LoginDataModel>
        {
            ["MAIN"] = new LoginDataModel
            {
                ConnectionName = "MAIN",
                Driver = "NetezzaSQL",
                SafetyMode = ConnectionSafetyMode.Production
            }
        });
        var messageForUserTools = new Mock<IMessageForUserTools>();
        messageForUserTools
            .Setup(x => x.ShowConfirmationDialogAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(true);

        var sut = new SqlRunOrchestrationService(
            runPreparationService.Object,
            executionService.Object,
            executionStateService.Object,
            Mock.Of<ISqlResultDispatcherService>(),
            new DatabaseListSyncService(),
            new SqlRunLifecycleService(),
            Mock.Of<ISimpleLogger>(),
            messageForUserTools.Object,
            appData.Object,
            Mock.Of<IAuditService>());

        SqlRunOrchestrationRequest request = CreateRequest() with
        {
            ExecutionPlan = new SqlDocumentViewModelHelper.SqlExecutionPlan(
                SingleCommand: false,
                TabsWithRows: true,
                TimeoutOverride: false,
                ForcedTimeout: 30,
                ContinueOnError: false,
                SqlStatements: ["UPDATE t SET a = 1 WHERE id = 2"]),
            Query = "UPDATE t SET a = 1 WHERE id = 2"
        };

        SqlRunOrchestrationResult result = await sut.ExecuteAsync(request);

        Assert.Equal(SqlRunOrchestrationStatus.Completed, result.Status);
        messageForUserTools.Verify(
            x => x.ShowConfirmationDialogAsync(
                It.Is<string>(s => s.Contains("production", StringComparison.OrdinalIgnoreCase)),
                "Production connection — confirm execution"),
            Times.Once);
        Assert.NotNull(executedPlan);
        Assert.Equal("main", executedPlan.SafetyConfirmedConnectionName);
        Assert.False(string.IsNullOrEmpty(executedPlan.CorrelationId));
    }

    private static SqlRunOrchestrationService CreateService(
        Mock<ISqlRunPreparationService>? runPreparationService = null,
        Mock<ISqlExecutionService>? executionService = null,
        Mock<ISqlExecutionStateService>? executionStateService = null,
        Mock<ISqlResultDispatcherService>? resultDispatcherService = null,
        Mock<ISimpleLogger>? simpleLogger = null,
        Mock<IMessageForUserTools>? messageForUserTools = null)
    {
        return new SqlRunOrchestrationService(
            (runPreparationService ?? new Mock<ISqlRunPreparationService>()).Object,
            (executionService ?? new Mock<ISqlExecutionService>()).Object,
            (executionStateService ?? new Mock<ISqlExecutionStateService>()).Object,
            (resultDispatcherService ?? new Mock<ISqlResultDispatcherService>()).Object,
            new DatabaseListSyncService(),
            new SqlRunLifecycleService(),
            (simpleLogger ?? new Mock<ISimpleLogger>()).Object,
            (messageForUserTools ?? new Mock<IMessageForUserTools>()).Object);
    }

    private static SqlRunOrchestrationRequest CreateRequest(
        string selectedDatabase = "MAIN",
        IReadOnlyCollection<string>? currentDatabases = null,
        Action<string>? addDatabase = null,
        Action<string>? updateSelectedDatabase = null)
    {
        return new SqlRunOrchestrationRequest(
            InstanceId: "doc-1",
            ResultManager: Mock.Of<ISqlResultManager>(),
            ExecutionBridge: Mock.Of<ISqlExecutionBridge>(),
            ExecutionSettings: new SqlRunExecutionSettings("Run 1", false, false, false),
            ExecutionPlan: new SqlDocumentViewModelHelper.SqlExecutionPlan(
                SingleCommand: false,
                TabsWithRows: true,
                TimeoutOverride: false,
                ForcedTimeout: 30,
                ContinueOnError: false,
                SqlStatements: ["SELECT 1"]),
            GlobalQueryNumber: 5,
            Option: "Grid",
            Query: "SELECT 1",
            FilePathToExport: string.Empty,
            SelectedConnectionName: "main",
            SelectedDatabase: selectedDatabase,
            CurrentSqlPositionInEditor: 17,
            CurrentDatabases: currentDatabases ?? ["ARCHIVE"],
            AddDatabase: addDatabase ?? (_ => { }),
            UpdateSelectedDatabase: updateSelectedDatabase ?? (_ => { }),
            CurrentLogMessage: null);
    }
}
