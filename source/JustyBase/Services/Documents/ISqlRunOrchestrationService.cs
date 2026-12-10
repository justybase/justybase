using JustyBase.Common.Contracts;
using JustyBase.Helpers;
using JustyBase.Helpers.Shared;
using JustyBase.Models.Tools;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Safety;
using JustyBase.Services.Audit;
using JustyBase.Services.Logging;

namespace JustyBase.Services.Documents;

public enum SqlRunOrchestrationStatus
{
    Completed,
    MissingConnection,
    Cancelled,
    Failed,
    Skipped
}

public sealed record SqlRunOrchestrationRequest(
    string InstanceId,
    ISqlResultManager ResultManager,
    ISqlExecutionBridge ExecutionBridge,
    SqlRunExecutionSettings ExecutionSettings,
    SqlDocumentViewModelHelper.SqlExecutionPlan ExecutionPlan,
    int GlobalQueryNumber,
    string Option,
    string Query,
    string FilePathToExport,
    string SelectedConnectionName,
    string SelectedDatabase,
    int CurrentSqlPositionInEditor,
    IReadOnlyCollection<string> CurrentDatabases,
    Action<string> AddDatabase,
    Action<string> UpdateSelectedDatabase,
    LogMessage? CurrentLogMessage);

public sealed record SqlRunOrchestrationResult(SqlRunOrchestrationStatus Status);

public interface ISqlRunOrchestrationService
{
    Task<SqlRunOrchestrationResult> ExecuteAsync(SqlRunOrchestrationRequest request);
}

public sealed class SqlRunOrchestrationService : ISqlRunOrchestrationService
{
    private readonly ISqlRunPreparationService _runPreparationService;
    private readonly ISqlExecutionService _executionService;
    private readonly ISqlExecutionStateService _executionStateService;
    private readonly ISqlResultDispatcherService _resultDispatcherService;
    private readonly IDatabaseListSyncService _databaseListSyncService;
    private readonly ISqlRunLifecycleService _runLifecycleService;
    private readonly ISimpleLogger _simpleLogger;
    private readonly IMessageForUserTools _messageForUserTools;
    private readonly IGeneralApplicationData? _generalApplicationData;
    private readonly IAuditService _auditService;

    public SqlRunOrchestrationService(
        ISqlRunPreparationService runPreparationService,
        ISqlExecutionService executionService,
        ISqlExecutionStateService executionStateService,
        ISqlResultDispatcherService resultDispatcherService,
        IDatabaseListSyncService databaseListSyncService,
        ISqlRunLifecycleService runLifecycleService,
        ISimpleLogger simpleLogger,
        IMessageForUserTools messageForUserTools,
        IGeneralApplicationData? generalApplicationData = null,
        IAuditService? auditService = null)
    {
        _runPreparationService = runPreparationService;
        _executionService = executionService;
        _executionStateService = executionStateService;
        _resultDispatcherService = resultDispatcherService;
        _databaseListSyncService = databaseListSyncService;
        _runLifecycleService = runLifecycleService;
        _simpleLogger = simpleLogger;
        _messageForUserTools = messageForUserTools;
        _generalApplicationData = generalApplicationData;
        _auditService = auditService ?? SqliteAuditService.Shared;
    }

    public async Task<SqlRunOrchestrationResult> ExecuteAsync(SqlRunOrchestrationRequest request)
    {
        try
        {
            IDatabaseService? actualDatabaseService = await _runPreparationService.InitializeDatabaseServiceAsync(
                request.SelectedConnectionName);

            if (actualDatabaseService is null)
            {
                HandleMissingConnection(request);
                return new(SqlRunOrchestrationStatus.MissingConnection);
            }

            string correlationId = Guid.NewGuid().ToString("N");
            var dialect = SqlDialectResolver.ForDatabaseType(actualDatabaseService.DatabaseType);
            var classifications = new List<SqlStatementClassification>();
            if (request.ExecutionPlan.SingleCommand)
            {
                // Single-command runs (Ctrl+F5, XLSX, export modes) send the whole
                // batch as one item; split it for classification so a leading
                // SELECT cannot hide a later DROP.
                classifications.AddRange(SqlSafetyGate.ClassifyStatements(request.Query, dialect));
            }
            else
            {
                foreach (string statement in request.ExecutionPlan.SqlStatements)
                {
                    classifications.AddRange(SqlSafetyGate.ClassifyStatements(statement, dialect));
                }
            }

            var safetySettings = SqlSafetyGate.Resolve(_generalApplicationData, request.SelectedConnectionName);
            var safetyDecision = SqlSafetyGate.Evaluate(safetySettings, classifications);
            string safetyConfirmedConnection = string.Empty;

            void AuditBlocked(string reason)
            {
                _auditService.Record(new AuditEventDraft(
                    AuditActors.User,
                    request.SelectedConnectionName,
                    request.SelectedDatabase,
                    actualDatabaseService.DatabaseType.ToString(),
                    SqlStatementClassifier.MaxClass(classifications),
                    request.Query,
                    DurationMs: 0,
                    AuditOutcomes.Blocked,
                    ErrorMessage: reason,
                    CorrelationId: correlationId));
            }

            // The orchestration layer owns the selected, resolved connection.
            // Running the shared policy here avoids stale/null VM service state.
            string? riskDriver = IsNetezza(actualDatabaseService)
                ? "NetezzaSQL"
                : null;
            var risks = new JustyBase.Core.Risk.SqlRiskAnalysisService().Analyze(request.Query, riskDriver);

            if (safetyDecision.Kind == SqlSafetyDecisionKind.Blocked)
            {
                AuditBlocked(safetyDecision.Message);
                _messageForUserTools.ShowSimpleMessageBoxInstance(safetyDecision.Message, "Execution blocked");
                return new(SqlRunOrchestrationStatus.Skipped);
            }

            if (safetyDecision.Kind == SqlSafetyDecisionKind.ConfirmationRequired)
            {
                // One confirmation covers both the production guard and the
                // dialect risk warnings, so a DROP on a production Netezza
                // connection does not prompt twice.
                string message = safetyDecision.Message;
                if (risks.Count > 0)
                {
                    message += Environment.NewLine + string.Join(Environment.NewLine, risks.Select(risk => $"• {risk.Message}"));
                }

                message += Environment.NewLine + Environment.NewLine + BuildSqlPreview(request.Query);
                bool confirmed = await _messageForUserTools.ShowConfirmationDialogAsync(
                    message,
                    "Production connection — confirm execution");
                if (!confirmed)
                {
                    AuditBlocked("User declined the production confirmation.");
                    return new(SqlRunOrchestrationStatus.Skipped);
                }

                safetyConfirmedConnection = request.SelectedConnectionName;
            }
            else if (risks.Count > 0)
            {
                string warning = string.Join(Environment.NewLine, risks.Select(risk => $"• {risk.Message}"));
                bool confirmed = await _messageForUserTools.ShowConfirmationDialogAsync(
                    warning,
                    "SQL risk confirmation");
                if (!confirmed)
                {
                    AuditBlocked("User declined the SQL risk confirmation.");
                    return new(SqlRunOrchestrationStatus.Skipped);
                }
            }

            string selectedDatabase = request.SelectedDatabase;

            void UpdateSelectedDatabase(string databaseName)
            {
                selectedDatabase = databaseName;
                request.UpdateSelectedDatabase(databaseName);
            }

            SyncDatabaseList(actualDatabaseService, request, UpdateSelectedDatabase);

            if (request.GlobalQueryNumber < _executionStateService.GlobalAbortUpperBound)
            {
                return new(SqlRunOrchestrationStatus.Skipped);
            }

            await _executionService.ExecuteSqlAsync(
                request.ExecutionBridge,
                request.ExecutionPlan with
                {
                    CorrelationId = correlationId,
                    SafetyConfirmedConnectionName = safetyConfirmedConnection
                },
                request.GlobalQueryNumber,
                _executionStateService.GlobalAbortUpperBound,
                request.ExecutionSettings.LocalTitle,
                request.Option,
                request.Query,
                request.ExecutionSettings.DoPooling,
                request.ExecutionSettings.KeepConnectionOpen,
                request.FilePathToExport,
                actualDatabaseService,
                request.SelectedConnectionName,
                selectedDatabase,
                UpdateSelectedDatabase,
                request.CurrentSqlPositionInEditor);

            return new(SqlRunOrchestrationStatus.Completed);
        }
        catch (OperationCanceledException)
        {
            return new(SqlRunOrchestrationStatus.Cancelled);
        }
        catch (Exception ex)
        {
            _simpleLogger.LogAndShowError(ex, _messageForUserTools);

            int abortUpperBound = _executionStateService.GlobalAbortUpperBound;
            _resultDispatcherService.DispatchRuntimeErrorResult(
                request.InstanceId,
                request.ResultManager,
                request.ExecutionSettings.LocalTitle,
                request.GlobalQueryNumber,
                ref abortUpperBound,
                ex);
            _executionStateService.GlobalAbortUpperBound = abortUpperBound;

            return new(SqlRunOrchestrationStatus.Failed);
        }
    }

    private void HandleMissingConnection(SqlRunOrchestrationRequest request)
    {
        int abortUpperBound = _executionStateService.GlobalAbortUpperBound;
        _resultDispatcherService.DispatchWarningResult(
            request.InstanceId,
            request.ResultManager,
            request.ExecutionSettings.LocalTitle,
            request.GlobalQueryNumber,
            ref abortUpperBound,
            null);
        _executionStateService.GlobalAbortUpperBound = abortUpperBound;

        if (request.CurrentLogMessage is null)
        {
            return;
        }

        var missingConnectionPlan = _runLifecycleService.CreateMissingConnectionPlan();
        request.CurrentLogMessage.AddInnerMessageInUiThread(missingConnectionPlan.InnerLogMessage, DateTime.Now);
    }

    private static string BuildSqlPreview(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return "(no SQL text)";
        }

        string preview = LogMessageRedactor.Redact(query.Trim());
        return preview.Length <= 1000 ? preview : preview[..1000] + "…";
    }

    private static bool IsNetezza(IDatabaseService service)
        => service.DatabaseType is DatabaseTypeEnum.NetezzaSQL
           || service.GetType().Name.Contains("Netezza", StringComparison.OrdinalIgnoreCase);

    private void SyncDatabaseList(IDatabaseService actualDatabaseService, SqlRunOrchestrationRequest request, Action<string> updateSelectedDatabase)
    {
        var syncPlan = _databaseListSyncService.BuildSyncPlan(
            actualDatabaseService.GetDatabases(""),
            request.CurrentDatabases,
            request.SelectedDatabase);

        foreach (var databaseName in syncPlan.DatabasesToAdd)
        {
            request.AddDatabase(databaseName);
        }

        if (!string.IsNullOrWhiteSpace(syncPlan.UpdatedSelectedDatabase)
            && !string.Equals(request.SelectedDatabase, syncPlan.UpdatedSelectedDatabase, StringComparison.Ordinal))
        {
            updateSelectedDatabase(syncPlan.UpdatedSelectedDatabase);
        }
    }
}
