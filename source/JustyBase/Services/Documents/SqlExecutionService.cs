using System.Data;
using System.Data.Common;
using System.Diagnostics;
using JustyBase.Ai.Services;
using JustyBase.Core.Execution;
using JustyBase.Common.Models;
using JustyBase.Common.Contracts;
using JustyBase.Helpers.Shared;
using JustyBase.Helpers;
using JustyBase.PluginCommon.Contracts;
using JustyBase.Common.Tools;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Safety;
using JustyBase.PluginCommons;
using JustyBase.Services.Audit;
using JustyBase.Services.Logging;

namespace JustyBase.Services.Documents;

public class SqlExecutionService : ISqlExecutionService
{
    private readonly IGeneralApplicationData _generalApplicationData;
    private readonly ISimpleLogger _simpleLogger;
    private readonly IMessageForUserTools _messageForUserTools;
    private readonly ISqlVariableProcessor _sqlVariableProcessor;
    private readonly IDatabaseServiceResolver _databaseServiceResolver;
    private readonly SqlExecutionErrorStore _sqlExecutionErrorStore;
    private readonly IAuditService _auditService;

    public SqlExecutionService(
        IGeneralApplicationData generalApplicationData,
        ISimpleLogger simpleLogger,
        IMessageForUserTools messageForUserTools,
        ISqlVariableProcessor sqlVariableProcessor,
        IDatabaseServiceResolver databaseServiceResolver,
        SqlExecutionErrorStore sqlExecutionErrorStore,
        IAuditService? auditService = null)
    {
        _generalApplicationData = generalApplicationData;
        _simpleLogger = simpleLogger;
        _messageForUserTools = messageForUserTools;
        _sqlVariableProcessor = sqlVariableProcessor;
        _databaseServiceResolver = databaseServiceResolver;
        _sqlExecutionErrorStore = sqlExecutionErrorStore;
        _auditService = auditService ?? SqliteAuditService.Shared;
    }

    public async Task ExecuteSqlAsync(
        ISqlExecutionBridge bridge,
        SqlDocumentViewModelHelper.SqlExecutionPlan executionPlan,
        int globalQueryNumber,
        int globalAbortUBound,
        string localTitle,
        string option,
        string query,
        bool localDoPooling,
        bool keepConnectionOpenLocal,
        string filePathToExport,
        IDatabaseService actualDatabaseService,
        string selectedConnectionName,
        string selectedDatabase,
        Action<string> updateSelectedDatabase,
        int currentSqlPositionInEditor)
    {
        await Task.Run(async () =>
        {
            _sqlExecutionErrorStore.Clear();
            string correlationId = string.IsNullOrWhiteSpace(executionPlan.CorrelationId)
                ? Guid.NewGuid().ToString("N")
                : executionPlan.CorrelationId;
            string? readOnlyDisableSql = null;
            var confirmedConnections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(executionPlan.SafetyConfirmedConnectionName))
            {
                confirmedConnections.Add(executionPlan.SafetyConfirmedConnectionName);
            }
            DbConnection con = bridge.GetConToGo(localDoPooling, keepConnectionOpenLocal, actualDatabaseService);
            bridge.ResetReconnectCounter();

            // Shared-runner path state (set by the session interceptor, read by the
            // per-statement consumer after the terminal runner event).
            string runnerExecutedSql = "";
            bool runnerSkipped = false;
            bool runnerAbortRecorded = false;
            Exception? runnerInterceptorError = null;

            try
            {
                await SetupConnectionAsync();
                bridge.ClosePreviousResultsIfNeeded();

                for (int currentLocalSqlNumber = 0; currentLocalSqlNumber < executionPlan.SqlStatements.Count; currentLocalSqlNumber++)
                {
                    bridge.ShowProgress(currentLocalSqlNumber, executionPlan.SqlStatements.Count);
                    string sql = executionPlan.SqlStatements[currentLocalSqlNumber];

                    if (ShouldSkipStatement(sql))
                    {
                        continue;
                    }

                    // Export statements stay on the legacy reader path for now
                    // (driver-shaped export helpers expect a live DbDataReader);
                    // everything else runs through the shared runner with the
                    // session interceptor applying special commands + safety gate.
                    bool routeToLegacyExport = SqlDocumentViewModelHelper.rxExportCsvXlsx.IsMatch(sql)
                        || (!string.IsNullOrWhiteSpace(filePathToExport)
                            && (option.Contains(".csv", StringComparison.Ordinal)
                                || option.StartsWith(".xlsx", StringComparison.Ordinal)
                                || option.StartsWith(".xlsb", StringComparison.Ordinal)
                                || option.StartsWith(".parquet", StringComparison.Ordinal)));

                    if (routeToLegacyExport)
                    {
                        if ((await TryHandleSpecialCommandAsync(sql, currentLocalSqlNumber)).Handled)
                        {
                            continue;
                        }

                        // Per-statement safety gate: re-evaluated here (not only in
                        // the orchestration layer) because a script can switch the
                        // active connection mid-run via @change_connection. Batches
                        // (single-command runs) are split so every statement is seen.
                        var safety = await EvaluateSafetyGateAsync(sql);
                        if (!safety.Passed)
                        {
                            return;
                        }

                        await ExecuteSingleStatementAsync(sql, currentLocalSqlNumber);
                    }
                    else if (await ExecuteRunnerStatementAsync(sql, currentLocalSqlNumber))
                    {
                        return;
                    }
                }

                FinalizeExecution();
            }
            catch (OperationCanceledException)
            {
                // A nested SQL_RESULT/SQL_RECORDS_AFFECTED risk can cancel the
                // current script after the user declines confirmation.
            }
            catch (Exception ex)
            {
                _sqlExecutionErrorStore.Record(ex, localTitle, selectedConnectionName, selectedDatabase);
                bridge.AddLogMessage(ex.Message, LogMessageType.error, DateTime.Now, localTitle);
            }
            finally
            {
                if (!keepConnectionOpenLocal)
                {
                    ResetReadOnlySession();
                    con.Close();
                }
            }

            // --- Local functions ---

            async Task SetupConnectionAsync()
            {
                try
                {
                    var res = actualDatabaseService.ChangeDatabaseIfNeeded(con, selectedDatabase);
                    if (!string.IsNullOrWhiteSpace(res))
                    {
                        updateSelectedDatabase(res);
                        selectedDatabase = res;
                    }
                }
                catch (Exception ex)
                {
                    _simpleLogger.LogAndShowError(ex, _messageForUserTools);
                }

                con = SqlDocumentViewModelHelper.OpenConnectionIfNeeded(actualDatabaseService, con, _simpleLogger);

                if (actualDatabaseService is IDatabaseConnectionConfigurator configurator)
                {
                    configurator.ConfigureOpenConnection(con);
                }

                ApplyReadOnlySession();

                actualDatabaseService.DbMessageAction += o =>
                {
                    if (o?.StartsWith("QUERY PLAN:", StringComparison.Ordinal) == true)
                    {
                        _messageForUserTools.ShowSimpleMessageBoxInstance(o);
                    }
                    else
                    {
                        bridge.AddLogMessage(o ?? "", LogMessageType.ok, DateTime.Now, localTitle);
                    }
                };
            }

            static bool ShouldSkipStatement(string sql)
            {
                return string.IsNullOrWhiteSpace(sql) || sql.IsAllSqlComment();
            }

            // Returns the transformed SQL (SAS macro expansion + session-variable
            // replacement) alongside the handled flag: the legacy export path
            // executes the original text as before, while the runner interceptor
            // executes the transformed text (the per-statement replacement the
            // variable processor always intended).
            async Task<(bool Handled, string TransformedSql)> TryHandleSpecialCommandAsync(string sql, int currentLocalSqlNumber)
            {
                var m1 = SqlDocumentViewModelHelper.RxSessionVariableDefine.Match(sql);
                if (m1.Success)
                {
                    await _sqlVariableProcessor.AddSessionVariableAsync(m1, con, localTitle, actualDatabaseService, selectedConnectionName);
                    await Task.Delay(20);
                    return (true, sql);
                }

                if (actualDatabaseService.DatabaseType == DatabaseTypeEnum.Oracle)
                {
                    var defineMatch = SqlDocumentViewModelHelper.RxOracleDefine.Match(sql);
                    if (defineMatch.Success)
                    {
                        await _sqlVariableProcessor.AddSessionVariableAsync(defineMatch, con, localTitle, actualDatabaseService, selectedConnectionName);
                        bridge.AddLogMessage($"DEFINE {defineMatch.Groups["sessionVar"].Value}", LogMessageType.ok, DateTime.Now, localTitle);
                        return (true, sql);
                    }

                    var serverOutputMatch = SqlDocumentViewModelHelper.RxOracleServerOutput.Match(sql);
                    if (serverOutputMatch.Success && actualDatabaseService is IPostStatementProcessor postProcessor)
                    {
                        bool enabled = string.Equals(serverOutputMatch.Groups["state"].Value, "ON", StringComparison.OrdinalIgnoreCase);
                        postProcessor.SetStatementOutputEnabled(enabled);
                        bridge.AddLogMessage($"DBMS_OUTPUT capture {(enabled ? "enabled" : "disabled")} (SET SERVEROUTPUT {(enabled ? "ON" : "OFF")}).", LogMessageType.ok, DateTime.Now, localTitle);
                        return (true, sql);
                    }
                }

                sql = SasMacroPreprocessor.Expand(sql);
                sql = _sqlVariableProcessor.ReplaceSessionVariables(sql);

                var m = SqlDocumentViewModelHelper.SleepRegex.Match(sql);
                if (m.Success && int.TryParse(m.Groups["num"].Value, out var time))
                {
                    await Task.Delay(time);
                    return (true, sql);
                }

                m = SqlDocumentViewModelHelper.ExtractRegex.Match(sql);
                if (m.Success)
                {
                    await AdHocCompressionHelper.Extract(m.Groups["path"].Value, (c, t) => bridge.ShowProgress((int)c, (int)t));
                    return (true, sql);
                }

                m = SqlDocumentViewModelHelper.CompressRegex.Match(sql);
                if (m.Success)
                {
                    await AdHocCompressionHelper.Compress(m.Groups["path"].Value, m.Groups["mode"].Value, (c, t) => bridge.ShowProgress((int)c, (int)t));
                    return (true, sql);
                }

                var connectionChangeMatch = SqlDocumentViewModelHelper.ChangeConnectionRegex.Match(sql);
                if (connectionChangeMatch.Success)
                {
                    await SwitchConnectionAsync(connectionChangeMatch.Groups["connectionName"].Value);
                    return (true, sql);
                }

                return (false, sql);
            }

            // Per-statement safety gate shared by the legacy export path and the
            // runner interceptor. Blocked/declined outcomes are audited, logged
            // and (for blocked) historied here, exactly as the inline gate did.
            async Task<(bool Passed, string? AbortReason)> EvaluateSafetyGateAsync(string sqlText)
            {
                var classifications = SqlSafetyGate.ClassifyStatements(
                    sqlText,
                    SqlDialectResolver.ForDatabaseType(actualDatabaseService.DatabaseType));
                var safetySettings = SqlSafetyGate.Resolve(_generalApplicationData, selectedConnectionName);
                var safetyDecision = SqlSafetyGate.Evaluate(safetySettings, classifications);
                if (safetyDecision.Kind == SqlSafetyDecisionKind.Blocked)
                {
                    AuditStatement(sqlText, AuditOutcomes.Blocked, 0, null, safetyDecision.Message);
                    bridge.AddLogMessage(safetyDecision.Message, LogMessageType.error, DateTime.Now, localTitle);
                    bridge.AddToHistory(actualDatabaseService.Name, con.Database, sqlText, HistoryRunStatus.Failed, 0, safetyDecision.Message);
                    return (false, safetyDecision.Message);
                }

                if (safetyDecision.Kind == SqlSafetyDecisionKind.ConfirmationRequired
                    && !confirmedConnections.Contains(selectedConnectionName))
                {
                    string preview = LogMessageRedactor.Redact(sqlText.Trim());
                    if (preview.Length > 1000)
                    {
                        preview = preview[..1000] + "…";
                    }

                    bool confirmed = await _messageForUserTools.ShowConfirmationDialogAsync(
                        safetyDecision.Message + Environment.NewLine + Environment.NewLine + preview,
                        "Production connection — confirm execution");
                    if (!confirmed)
                    {
                        AuditStatement(sqlText, AuditOutcomes.Blocked, 0, null, "User declined the production confirmation.");
                        bridge.AddLogMessage("Skipped by user (production confirmation declined).", LogMessageType.error, DateTime.Now, localTitle);
                        return (false, "User declined the production confirmation.");
                    }

                    confirmedConnections.Add(selectedConnectionName);
                }

                return (true, null);
            }

            // Runner interceptor: special commands and skip-worthy statements
            // become Skip; the safety gate becomes Abort (already recorded);
            // everything else executes with the transformed SQL.
            async Task<SqlStatementDecision> InterceptSessionStatementAsync(
                SqlStatementContext context, CancellationToken cancellationToken)
            {
                runnerSkipped = false;
                runnerAbortRecorded = false;
                runnerInterceptorError = null;
                string sqlText = context.Sql;
                runnerExecutedSql = sqlText;
                try
                {
                    if (ShouldSkipStatement(sqlText))
                    {
                        runnerSkipped = true;
                        return new SqlStatementDecision.Skip();
                    }

                    var special = await TryHandleSpecialCommandAsync(sqlText, context.StatementIndex);
                    if (special.Handled)
                    {
                        runnerSkipped = true;
                        return new SqlStatementDecision.Skip();
                    }

                    sqlText = special.TransformedSql;
                    runnerExecutedSql = sqlText;

                    var safety = await EvaluateSafetyGateAsync(sqlText);
                    if (!safety.Passed)
                    {
                        runnerAbortRecorded = true;
                        return new SqlStatementDecision.Abort(safety.AbortReason ?? "Blocked by safety gate.");
                    }

                    return new SqlStatementDecision.Execute(sqlText);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Mirrors the old outer-catch behavior for special-command
                    // failures: recorded once, logged, script stops. The
                    // consumer detects runnerInterceptorError and does not go
                    // through the per-statement failure path.
                    runnerInterceptorError = ex;
                    return new SqlStatementDecision.Abort(ex.Message);
                }
            }

            // Executes one statement through the shared runner (session backend +
            // session interceptor) and maps the runner lifecycle onto the legacy
            // log/history/audit surface. Returns true when the script must stop
            // (safety abort or interceptor failure), mirroring the old inline
            // `return`s; per-statement backend failures continue the script, as
            // the legacy ExecuteSingleStatementAsync did for every error.
            async Task<bool> ExecuteRunnerStatementAsync(string sql, int currentLocalSqlNumber)
            {
                int sourceStatementLength = executionPlan.SourceStatementLengths is { } sourceLengths
                    && currentLocalSqlNumber < sourceLengths.Count
                    ? sourceLengths[currentLocalSqlNumber]
                    : sql.Length;
                var statementSw = Stopwatch.StartNew();
                DbCommand? capturedCmd = null;
                DbCommand? dummyCmd = null;
                Exception? lastBroken = null;
                runnerSkipped = false;
                runnerAbortRecorded = false;
                runnerInterceptorError = null;
                runnerExecutedSql = sql;

                DbCommand CreateDummyCommand()
                {
                    var cmd = con.CreateCommand();
                    cmd.CommandText = sql;
                    return cmd;
                }

                try
                {
                    if (globalQueryNumber < globalAbortUBound)
                    {
                        return false;
                    }

                    var backend = new RunnerStatementBackend(
                        connectionFactory: () => con,
                        configureCommand: cmd =>
                        {
                            capturedCmd = cmd;
                            bridge.TrackQueryState(globalQueryNumber, cmd, SqlCommandState.created);
                            SetTimeoutForCommand(bridge, localTitle, actualDatabaseService, cmd, executionPlan.ForcedTimeout);
                            bridge.TrackQueryState(globalQueryNumber, cmd, SqlCommandState.started);
                        },
                        chunkSize: 500,
                        ownsConnection: false,
                        reconnectFactory: () =>
                        {
                            var recovered = bridge.TryReconnectOnce(
                                actualDatabaseService,
                                con,
                                localDoPooling,
                                keepConnectionOpenLocal,
                                isCancelled: false,
                                lastBroken);
                            if (recovered is null)
                            {
                                throw lastBroken ?? new InvalidOperationException("Reconnect failed.");
                            }

                            con = recovered;
                            if (con.State != ConnectionState.Open)
                            {
                                con.Open();
                            }
                            ConfigureConnectionForDriver();
                            ApplyReadOnlySession();
                            bridge.AddLogMessage("Auto-recovery: reconnected once, retrying statement.", LogMessageType.ok, DateTime.Now, localTitle);
                            return Task.FromResult<DbConnection>(con);
                        },
                        isBrokenConnection: ex =>
                        {
                            lastBroken = ex;
                            bool cancelled = globalQueryNumber < globalAbortUBound
                                || ex.Message.StartsWith("ERROR: Query was cancelled", StringComparison.Ordinal);
                            return !cancelled && ConnectionRecoveryPolicy.IsBrokenConnection(ex, con.State);
                        },
                        commandBehavior: CommandBehavior.SequentialAccess);

                    var runner = new SqlExecutionRunner(backend,
                        [new DelegateStatementInterceptor(InterceptSessionStatementAsync)]);
                    var request = new SqlExecutionRequest([sql], ContinueOnError: true);

                    long? rowsAffected = null;
                    bool loggedStarted = false;
                    bool completed = false;
                    Exception? failure = null;

                    var enumerator = runner.RunStreamingAsync(request).GetAsyncEnumerator();
                    try
                    {
                        SqlExecutionEvent? ev = await enumerator.MoveNextAsync() ? enumerator.Current : null;
                        while (ev is not null && failure is null && !completed)
                        {
                            switch (ev)
                            {
                                case SqlExecutionEvent.Started:
                                    ev = await enumerator.MoveNextAsync() ? enumerator.Current : null;
                                    break;

                                case SqlExecutionEvent.Batch batch:
                                {
                                    if (!loggedStarted)
                                    {
                                        int len = Math.Min(runnerExecutedSql.Length, 100);
                                        string shortQuery = runnerExecutedSql[..len].Trim().ReplaceLineEndings(" ");
                                        bridge.AddLogMessage($"started {shortQuery}", LogMessageType.ok, DateTime.Now, localTitle);
                                        if (capturedCmd is not null)
                                        {
                                            bridge.TrackQueryState(globalQueryNumber, capturedCmd, SqlCommandState.executed);
                                        }
                                        loggedStarted = true;
                                    }

                                    dummyCmd ??= CreateDummyCommand();
                                    using var fakeReader = new BatchStreamReader(enumerator, batch);
                                    while (true)
                                    {
                                        if (option.StartsWith("Grid", StringComparison.Ordinal) && fakeReader.FieldCount > 0)
                                        {
                                            bridge.HandleStandardGrid(
                                                actualDatabaseService,
                                                $"{localTitle}_{currentLocalSqlNumber}",
                                                query,
                                                null,
                                                executionPlan.TabsWithRows,
                                                globalQueryNumber,
                                                fakeReader,
                                                capturedCmd ?? dummyCmd,
                                                ShortQueryFor(runnerExecutedSql));
                                        }

                                        if (fakeReader.RecordsAffected >= 0)
                                        {
                                            rowsAffected = (rowsAffected ?? 0) + fakeReader.RecordsAffected;
                                            bridge.HandleAnotherResult(null, fakeReader);
                                        }

                                        if (globalQueryNumber < globalAbortUBound)
                                        {
                                            break;
                                        }
                                        if (!fakeReader.NextResult())
                                        {
                                            break;
                                        }
                                    }

                                    ev = fakeReader.EndEvent;
                                    break;
                                }

                                case SqlExecutionEvent.Completed:
                                    completed = true;
                                    break;

                                case SqlExecutionEvent.Failed failed:
                                    failure = failed.Error;
                                    break;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        // Includes driver cancellation exceptions from an abort
                        // (cmd.Cancel via command tracking): the failure path
                        // below maps them to a Cancelled history/audit outcome,
                        // as the legacy per-statement catch did.
                        failure ??= ex;
                    }
                    finally
                    {
                        await enumerator.DisposeAsync();
                    }

                    if (runnerSkipped)
                    {
                        return false;
                    }

                    if (failure is SqlStatementAbortedException && runnerAbortRecorded)
                    {
                        return true;
                    }

                    if (runnerInterceptorError is not null)
                    {
                        _sqlExecutionErrorStore.Record(runnerInterceptorError, localTitle, selectedConnectionName, selectedDatabase);
                        bridge.AddLogMessage(runnerInterceptorError.Message, LogMessageType.error, DateTime.Now, localTitle);
                        return true;
                    }

                    if (failure is not null)
                    {
                        bool isCancelled = globalQueryNumber < globalAbortUBound
                            || failure.Message.StartsWith("ERROR: Query was cancelled", StringComparison.Ordinal);
                        var errorCmd = dummyCmd ?? capturedCmd ?? CreateDummyCommand();
                        HandleStatementError(failure, errorCmd, sql, currentLocalSqlNumber);
                        bridge.AddToHistory(
                            actualDatabaseService.Name,
                            con.Database,
                            sql,
                            isCancelled ? HistoryRunStatus.Cancelled : HistoryRunStatus.Failed,
                            statementSw.ElapsedMilliseconds,
                            failure.Message);
                        AuditStatement(
                            sql,
                            isCancelled ? AuditOutcomes.Cancelled : AuditOutcomes.Failed,
                            statementSw.ElapsedMilliseconds,
                            null,
                            failure.Message);
                        return false;
                    }

                    if (actualDatabaseService is IPostStatementProcessor postProcessor)
                    {
                        try
                        {
                            postProcessor.OnStatementExecuted(con, sql);
                        }
                        catch (Exception hookEx) when (hookEx is not OutOfMemoryException)
                        {
                            _simpleLogger.TrackError(hookEx, isCrash: false);
                        }
                    }

                    int finishLen = Math.Min(runnerExecutedSql.Length, 100);
                    bridge.AddLogMessage($"finished [{runnerExecutedSql[..finishLen].Trim().Replace('\n', ' ').Replace('\r', ' ')} ...]", LogMessageType.ok, DateTime.Now, localTitle);
                    bridge.AddToHistory(
                        actualDatabaseService.Name,
                        con.Database,
                        sql,
                        HistoryRunStatus.Success,
                        statementSw.ElapsedMilliseconds,
                        errorMessage: null);
                    AuditStatement(sql, AuditOutcomes.Success, statementSw.ElapsedMilliseconds, rowsAffected, null);
                    return false;
                }
                finally
                {
                    if (capturedCmd is not null)
                    {
                        try
                        {
                            bridge.TrackQueryState(globalQueryNumber, capturedCmd, SqlCommandState.finished);
                        }
                        catch (Exception trackEx) when (trackEx is not OutOfMemoryException)
                        {
                            _simpleLogger.TrackError(trackEx, isCrash: false);
                        }
                    }

                    dummyCmd?.Dispose();
                    currentSqlPositionInEditor += sourceStatementLength + 1;
                }

                static string ShortQueryFor(string text)
                {
                    int len = Math.Min(text.Length, 100);
                    return text[..len].Trim().ReplaceLineEndings(" ");
                }
            }

            async Task SwitchConnectionAsync(string connectionToSwitch)
            {
                int index = SqlDocumentViewModelHelper.ConnectionsList.Select(o => o.Name).ToList().IndexOf(connectionToSwitch);
                if (index == -1)
                {
                    return;
                }

                ResetReadOnlySession();
                con.Close();
                selectedConnectionName = connectionToSwitch;
                IDatabaseService switchedService = await Task.Run(() => _databaseServiceResolver.GetDatabaseService(_generalApplicationData, selectedConnectionName, delayCache: true))
                    ?? throw new InvalidOperationException($"Connection '{selectedConnectionName}' is not configured.");
                actualDatabaseService = switchedService;
                con = bridge.GetConToGo(localDoPooling, keepConnectionOpenLocal, actualDatabaseService);
                if (con.State != ConnectionState.Open)
                {
                    con.Open();
                }
                ConfigureConnectionForDriver();
                ApplyReadOnlySession();
                bridge.RefreshDatabaseList(actualDatabaseService);
            }

            async Task ExecuteSingleStatementAsync(string sql, int currentLocalSqlNumber)
            {
                bool retriedAfterReconnect = false;
                int sourceStatementLength = executionPlan.SourceStatementLengths is { } sourceLengths
                    && currentLocalSqlNumber < sourceLengths.Count
                    ? sourceLengths[currentLocalSqlNumber]
                    : sql.Length;
                var statementSw = Stopwatch.StartNew();
                try
                {
                    while (true)
                    {
                        using var cmd = con.CreateCommand();

                        bridge.TrackQueryState(globalQueryNumber, cmd, SqlCommandState.created);
                        SetTimeoutForCommand(bridge, localTitle, actualDatabaseService, cmd, executionPlan.ForcedTimeout);

                        cmd.CommandText = sql;

                        if (globalQueryNumber < globalAbortUBound)
                        {
                            return;
                        }

                        try
                        {
                            var result = await PrepareAndExecuteReaderAsync(cmd, sql);
                            if (result is null)
                            {
                                // Abort after ExecuteReader — record cancelled with elapsed time.
                                bridge.AddToHistory(
                                    actualDatabaseService.Name,
                                    con.Database,
                                    cmd.CommandText,
                                    HistoryRunStatus.Cancelled,
                                    statementSw.ElapsedMilliseconds,
                                    errorMessage: null);
                                AuditStatement(sql, AuditOutcomes.Cancelled, statementSw.ElapsedMilliseconds, null, null);
                                return;
                            }

                            var (rdr, forceAnotherOption, inlineExportMatch, exportUpFrontRowCount) = result.Value;
                            int len = cmd.CommandText.Length;
                            len = Math.Min(len, 100);
                            string shortQuery = cmd.CommandText[..len].Trim().ReplaceLineEndings(" ");
                            bridge.AddLogMessage($"started {shortQuery}", LogMessageType.ok, DateTime.Now, localTitle);

                            long? rowsAffected = await HandleReaderResultsAsync(rdr, cmd, shortQuery, sql, currentLocalSqlNumber, forceAnotherOption, inlineExportMatch, exportUpFrontRowCount);

                            if (actualDatabaseService is IPostStatementProcessor postProcessor)
                            {
                                try
                                {
                                    postProcessor.OnStatementExecuted(con, sql);
                                }
                                catch (Exception hookEx) when (hookEx is not OutOfMemoryException)
                                {
                                    _simpleLogger.TrackError(hookEx, isCrash: false);
                                }
                            }

                            bridge.AddLogMessage($"finished [{cmd.CommandText[..len].Trim().Replace('\n', ' ').Replace('\r', ' ')} ...]", LogMessageType.ok, DateTime.Now, localTitle);
                            bridge.AddToHistory(
                                actualDatabaseService.Name,
                                con.Database,
                                cmd.CommandText,
                                HistoryRunStatus.Success,
                                statementSw.ElapsedMilliseconds,
                                errorMessage: null);
                            AuditStatement(sql, AuditOutcomes.Success, statementSw.ElapsedMilliseconds, rowsAffected, null);
                            return;
                        }
                        catch (Exception exx1)
                        {
                            bool isCancelled = globalQueryNumber < globalAbortUBound
                                || (exx1.Message?.StartsWith("ERROR: Query was cancelled", StringComparison.Ordinal) == true);

                            if (!retriedAfterReconnect
                                && !isCancelled
                                && ConnectionRecoveryPolicy.IsBrokenConnection(exx1, con.State))
                            {
                                var recovered = bridge.TryReconnectOnce(
                                    actualDatabaseService,
                                    con,
                                    localDoPooling,
                                    keepConnectionOpenLocal,
                                    isCancelled: false,
                                    exx1);
                                if (recovered is not null)
                                {
                                    con = recovered;
                                    try
                                    {
                                        if (con.State != ConnectionState.Open)
                                        {
                                            con.Open();
                                        }
                                        ConfigureConnectionForDriver();
                                        // The replacement connection starts with a
                                        // fresh session; restore the server-side
                                        // read-only switch the old one had.
                                        ApplyReadOnlySession();
                                    }
                                    catch (Exception openEx)
                                    {
                                        _simpleLogger.TrackError(openEx, isCrash: false);
                                        HandleStatementError(openEx, cmd, sql, currentLocalSqlNumber);
                                        bridge.AddToHistory(
                                            actualDatabaseService.Name,
                                            con.Database,
                                            cmd.CommandText,
                                            HistoryRunStatus.Failed,
                                            statementSw.ElapsedMilliseconds,
                                            openEx.Message);
                                        AuditStatement(sql, AuditOutcomes.Failed, statementSw.ElapsedMilliseconds, null, openEx.Message);
                                        return;
                                    }

                                    bridge.AddLogMessage("Auto-recovery: reconnected once, retrying statement.", LogMessageType.ok, DateTime.Now, localTitle);
                                    retriedAfterReconnect = true;
                                    continue;
                                }
                            }

                            HandleStatementError(exx1, cmd, sql, currentLocalSqlNumber);
                            bridge.AddToHistory(
                                actualDatabaseService.Name,
                                con.Database,
                                cmd.CommandText,
                                isCancelled ? HistoryRunStatus.Cancelled : HistoryRunStatus.Failed,
                                statementSw.ElapsedMilliseconds,
                                exx1.Message);
                            AuditStatement(
                                sql,
                                isCancelled ? AuditOutcomes.Cancelled : AuditOutcomes.Failed,
                                statementSw.ElapsedMilliseconds,
                                null,
                                exx1.Message);
                            if (!executionPlan.ContinueOnError && exx1.Message != "ERROR: Query was cancelled.")
                            {
                                return;
                            }

                            return;
                        }
                        finally
                        {
                            bridge.TrackQueryState(globalQueryNumber, cmd, SqlCommandState.finished);
                        }
                    }
                }
                finally
                {
                    currentSqlPositionInEditor += sourceStatementLength + 1;
                }
            }

            async Task<(DbDataReader rdr, string forceAnotherOption, System.Text.RegularExpressions.Match inlineExportMatch, long? exportUpFrontRowCount)?> PrepareAndExecuteReaderAsync(DbCommand cmd, string sql)
            {
                string forceAnotherOption = "";
                long? exportUpFrontRowCount = null;
                var inlineExportMatch = SqlDocumentViewModelHelper.rxExportCsvXlsx.Match(sql);

                if (inlineExportMatch.Success)
                {
                    forceAnotherOption = inlineExportMatch.Groups["exportName"].Value;
                    cmd.CommandText = inlineExportMatch.Groups["sql"].Value;
                    filePathToExport = inlineExportMatch.Groups["filePath"].Value;

                    if (inlineExportMatch.Groups["options"].Value.Contains("#upFrontRowsCount true", StringComparison.OrdinalIgnoreCase))
                    {
                        exportUpFrontRowCount = await CountRowsForExportAsync(inlineExportMatch);
                    }
                }

                bridge.TrackQueryState(globalQueryNumber, cmd, SqlCommandState.started);

                CommandBehavior cb = CommandBehavior.SequentialAccess;
                if (option.StartsWith(".csv", StringComparison.Ordinal))
                {
                    cb = CommandBehavior.Default;
                }

                var rdr = cmd.ExecuteReader(cb);
                bridge.TrackQueryState(globalQueryNumber, cmd, SqlCommandState.executed);

                if (globalQueryNumber < globalAbortUBound)
                {
                    rdr.Dispose();
                    return null;
                }

                return (rdr, forceAnotherOption, inlineExportMatch, exportUpFrontRowCount);
            }

            async Task<long?> CountRowsForExportAsync(System.Text.RegularExpressions.Match inlineExportMatch)
            {
                try
                {
                    using var cmdX = con.CreateCommand();
                    cmdX.CommandTimeout = 60;
                    cmdX.CommandText = $"SELECT COUNT(1) FROM ({inlineExportMatch.Groups["sql"].Value}) TMP";
                    var count = cmdX.ExecuteScalar() as long?;
                    bridge.AddLogMessage($"{count:N0} rows to export..", LogMessageType.ok, DateTime.Now, localTitle);
                    bridge.AddLogMessage($"command timeout is set to {new TimeSpan(0, 0, cmdX.CommandTimeout):g}", LogMessageType.ok, DateTime.Now, localTitle);
                    return count;
                }
                catch (Exception ex)
                {
                    _simpleLogger.LogAndShowError(ex, _messageForUserTools);
                    return null;
                }
            }

            async Task<long?> HandleReaderResultsAsync(DbDataReader rdr, DbCommand cmd, string shortQuery, string sql, int currentLocalSqlNumber, string forceAnotherOption, System.Text.RegularExpressions.Match inlineExportMatch, long? exportUpFrontRowCount)
            {
                long? rowsAffected = null;
                while (true)
                {
                    if (string.IsNullOrEmpty(forceAnotherOption) && option.StartsWith("Grid", StringComparison.Ordinal) && rdr.FieldCount > 0)
                    {
                        bridge.HandleStandardGrid(actualDatabaseService, $"{localTitle}_{currentLocalSqlNumber}", query, null, executionPlan.TabsWithRows, globalQueryNumber, rdr, cmd, shortQuery);
                    }
                    else if ((forceAnotherOption == "@expXlsx"
                        || option.StartsWith(".xlsb", StringComparison.Ordinal)
                        || option.StartsWith(".xlsx", StringComparison.Ordinal)) && !string.IsNullOrWhiteSpace(filePathToExport))
                    {
                        await HandleExcelExportAsync(rdr, sql);
                    }
                    else if ((forceAnotherOption == "@expCsv" || option.Contains(".csv", StringComparison.Ordinal) || option.StartsWith(".parquet", StringComparison.Ordinal)) && !string.IsNullOrWhiteSpace(filePathToExport))
                    {
                        await HandleCsvParquetExportAsync(rdr, inlineExportMatch, exportUpFrontRowCount);
                    }

                    if (rdr.RecordsAffected != -1)
                    {
                        rowsAffected = (rowsAffected ?? 0) + rdr.RecordsAffected;
                        bridge.HandleAnotherResult(null, rdr);
                    }

                    if (globalQueryNumber < globalAbortUBound)
                    {
                        break;
                    }

                    if (!rdr.NextResult())
                    {
                        break;
                    }
                }

                return rowsAffected;
            }

            Task HandleExcelExportAsync(DbDataReader rdr, string sql)
            {
                var timestamp = Stopwatch.GetTimestamp();

                void ProgressAction(int n)
                {
                    _messageForUserTools.DispatcherActionInstance(() =>
                    {
                        if (Stopwatch.GetElapsedTime(timestamp).Seconds >= 10)
                        {
                            bridge.AddLogMessage($"Exporting... {n:N0}", LogMessageType.ok, DateTime.Now, localTitle);
                            timestamp = Stopwatch.GetTimestamp();
                        }
                    });
                }

                rdr.HandleExcelOutput(filePathToExport, sql, "Justy", ProgressAction);
                return Task.CompletedTask;
            }

            async Task HandleCsvParquetExportAsync(DbDataReader rdr, System.Text.RegularExpressions.Match inlineExportMatch, long? exportUpFrontRowCount)
            {
                AdvancedExportOptions? opt = null;
                if (inlineExportMatch.Success)
                {
                    opt = AdvancedExportOptions.ParseFromString(inlineExportMatch.Groups["options"].Value);
                }

                Stopwatch sw = Stopwatch.StartNew();

                void InnerAction(long localN)
                {
                    if (exportUpFrontRowCount is long longRows)
                    {
                        bridge.AddLogMessage($" Exporting...  {((double)localN / longRows):P1}", LogMessageType.ok, DateTime.Now, localTitle);
                        bridge.AddLogMessage($" {(1_000 * localN / sw.Elapsed.TotalMilliseconds):N0} rows per sec", LogMessageType.ok, DateTime.Now, localTitle);
                        if (localN > 0)
                        {
                            long elapsedTics = (long)(((double)(longRows - localN) / localN) * sw.Elapsed.Ticks);
                            bridge.AddLogMessage($" {new TimeSpan(elapsedTics):g} to finish", LogMessageType.ok, DateTime.Now, localTitle);
                        }
                        bridge.ShowProgress((int)(100 * localN / longRows), 100);
                    }
                    else
                    {
                        bridge.AddLogMessage($"Exporting...  {localN:N0}", LogMessageType.ok, DateTime.Now, localTitle);
                        bridge.AddLogMessage($" {(1_000 * localN / sw.Elapsed.TotalMilliseconds):N0} rows per sec", LogMessageType.ok, DateTime.Now, localTitle);
                    }
                }

                void ProgressAction2(long n)
                {
                    long localN = n;
                    _messageForUserTools.DispatcherActionInstance(() => InnerAction(localN));
                }

                await rdr.HandleCsvOrParquetOutput(filePathToExport, opt, ProgressAction2).ConfigureAwait(false);
            }

            void ConfigureConnectionForDriver()
            {
                if (actualDatabaseService is IDatabaseConnectionConfigurator configurator)
                {
                    configurator.ConfigureOpenConnection(con);
                }
            }

            void HandleStatementError(Exception exx1, DbCommand cmd, string sql, int currentLocalSqlNumber)
            {
                _sqlExecutionErrorStore.Record(exx1, localTitle, selectedConnectionName, selectedDatabase);
                if (exx1.Message is not null
                    && exx1.Message != "ERROR: Transaction rolled back by client"
                && !exx1.Message.StartsWith("ERROR: Query was cancelled", StringComparison.Ordinal)
                && !exx1.Message.StartsWith("ERROR: 15 : Header precompile failed.", StringComparison.Ordinal)
                && !exx1.Message.StartsWith("ERROR: relation does not exist", StringComparison.Ordinal)
                && !exx1.Message.StartsWith("ERROR [42704] [IBM][DB2/NT64]", StringComparison.Ordinal)
                && !exx1.Message.StartsWith("ERROR [42000]", StringComparison.Ordinal)
                && !exx1.Message.StartsWith("ERROR: Attribute ", StringComparison.Ordinal)
                && !exx1.Message.StartsWith("A timeout has occured. If you were establishing a connection", StringComparison.Ordinal)
                && !exx1.Message.StartsWith("The CommandText to be set should not be null or Empty!", StringComparison.Ordinal)
                && !exx1.Message.StartsWith("ERROR:  relation does not exist", StringComparison.Ordinal)
                    )
                {
                    _messageForUserTools.ShowSimpleMessageBoxInstance(exx1);
                }

                if (actualDatabaseService.DatabaseType == DatabaseTypeEnum.NetezzaSQL
                && exx1.Message is not null
                && exx1.Message.StartsWith("A timeout has occured. If you were establishing a connection", StringComparison.Ordinal))
                {
                    _messageForUserTools.ShowSimpleMessageBoxInstance("Due to NPS driver limitation connection have to be reopened", "Error");
                    con.Close();
                    con.Open();
                }

                if (exx1.Message == "ERROR: Query was cancelled.")
                {
                    _messageForUserTools.ShowSimpleMessageBoxInstance(exx1.Message, "Error");
                }
                else
                {
                    var (position, length) = actualDatabaseService.HandleExceptions(sql, exx1);
                    if (position != -1)
                    {
                        // HandleExceptions returns a 0-based offset within the executed statement.
                        bridge.SelectError(currentSqlPositionInEditor + position, length);
                    }
                }

                if (actualDatabaseService is ICompileErrorSource compileSource)
                {
                    try
                    {
                        foreach (var compileError in compileSource.GetCompileErrorsForStatement(sql))
                        {
                            bridge.AddLogMessage(
                                $"PL/SQL compile error at line {compileError.Line}, column {compileError.Column}: {compileError.Text}",
                                LogMessageType.error,
                                DateTime.Now,
                                localTitle);
                        }
                    }
                    catch (Exception compileEx) when (compileEx is not OutOfMemoryException)
                    {
                        _simpleLogger.TrackError(compileEx, isCrash: false);
                    }
                }

                bridge.ErrorMessageToUi(localTitle, null, globalQueryNumber, actualDatabaseService, currentLocalSqlNumber, sql, cmd, exx1);
            }

            void FinalizeExecution()
            {
                bridge.ShowProgress(executionPlan.SqlStatements.Count, executionPlan.SqlStatements.Count);

                try
                {
                    bridge.FlashWindowExIfNeeded();
                }
                catch (Exception ex)
                {
                    _simpleLogger.TrackError(ex, isCrash: false);
                }
            }

            void AuditStatement(string sql, string outcome, long durationMs, long? rowsAffected, string? errorMessage)
            {
                var classifications = SqlSafetyGate.ClassifyStatements(
                    sql,
                    SqlDialectResolver.ForDatabaseType(actualDatabaseService.DatabaseType));
                if (classifications.Count == 0)
                {
                    // Control commands and comment-only items are not SQL events.
                    return;
                }

                _auditService.Record(new AuditEventDraft(
                    AuditActors.User,
                    selectedConnectionName,
                    con.Database,
                    actualDatabaseService.DatabaseType.ToString(),
                    SqlStatementClassifier.MaxClass(classifications),
                    sql,
                    durationMs,
                    outcome,
                    RowsAffected: rowsAffected,
                    ErrorMessage: errorMessage,
                    CorrelationId: correlationId));
            }

            void ApplyReadOnlySession()
            {
                var settings = SqlSafetyGate.Resolve(_generalApplicationData, selectedConnectionName);
                if (settings.Mode != ConnectionSafetyMode.ReadOnly
                    || actualDatabaseService.Capabilities?.SupportsReadOnlySession != true)
                {
                    return;
                }

                var sessionSql = SqlSafetyGate.GetReadOnlySessionSql(actualDatabaseService.DatabaseType);
                if (sessionSql is null)
                {
                    return;
                }

                try
                {
                    using var cmd = con.CreateCommand();
                    cmd.CommandText = sessionSql.Value.EnableSql;
                    cmd.ExecuteNonQuery();
                    readOnlyDisableSql = sessionSql.Value.DisableSql;
                    bridge.AddLogMessage("Read-only session enabled (server-side).", LogMessageType.ok, DateTime.Now, localTitle);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _simpleLogger.TrackError(ex, isCrash: false);
                    bridge.AddLogMessage($"Could not enable the server read-only session: {ex.Message}", LogMessageType.error, DateTime.Now, localTitle);
                }
            }

            void ResetReadOnlySession()
            {
                if (readOnlyDisableSql is null)
                {
                    return;
                }

                try
                {
                    using var cmd = con.CreateCommand();
                    cmd.CommandText = readOnlyDisableSql;
                    cmd.ExecuteNonQuery();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _simpleLogger.TrackError(ex, isCrash: false);
                }
                finally
                {
                    readOnlyDisableSql = null;
                }
            }
        });
    }

    private void SetTimeoutForCommand(ISqlExecutionBridge bridge, string localTitle, IDatabaseService service, DbCommand cmd, int? forcedTimeout = null)
    {
        if (service.DatabaseType == DatabaseTypeEnum.NetezzaSQL && !OperatingSystem.IsWindows())
        {
            bridge.AddLogMessage("TO DO CommandTimeout on nonWindows", LogMessageType.ok, System.DateTime.Now, localTitle);
        }
        else
        {
            if (forcedTimeout is not null)
            {
                cmd.CommandTimeout = (int)forcedTimeout;
            }
            else if (service.DatabaseType == DatabaseTypeEnum.NetezzaSQL)
            {
#pragma warning disable CA5394 // Timeout jitter is a scheduling detail, not security randomness.
                int random = Random.Shared.Next(0, (int)(_generalApplicationData.Config.CommandTimeout * 0.05));
#pragma warning restore CA5394
                cmd.CommandTimeout = _generalApplicationData.Config.CommandTimeout + random;
            }
            else
            {
                cmd.CommandTimeout = _generalApplicationData.Config.CommandTimeout;
            }
        }
    }
}
