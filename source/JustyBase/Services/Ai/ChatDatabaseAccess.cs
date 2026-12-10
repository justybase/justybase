using System.Diagnostics;
using JustyBase.Ai.Ports;
using JustyBase.Common.Contracts;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginCommon.Safety;
using JustyBase.PluginDatabaseBase.Database;
using JustyBase.Services;
using JustyBase.Services.Audit;
using JustyBase.Services.Documents;
using JustyBase.Services.Logging;

namespace JustyBase.Services.Ai;

/// <summary>
/// Resolves the shared chat database port over the host's database service registry.
/// </summary>
public sealed class ChatDatabaseAccessProvider : IChatDatabaseAccessProvider
{
    private readonly IDatabaseServiceResolver _resolver;
    private readonly IGeneralApplicationData _generalApplicationData;
    private readonly IAuditService? _auditService;
    private readonly IMessageForUserTools? _messageForUserTools;

    public ChatDatabaseAccessProvider(
        IDatabaseServiceResolver resolver,
        IGeneralApplicationData generalApplicationData,
        IAuditService? auditService = null,
        IMessageForUserTools? messageForUserTools = null)
    {
        _resolver = resolver;
        _generalApplicationData = generalApplicationData;
        _auditService = auditService;
        _messageForUserTools = messageForUserTools;
    }

    public IChatDatabaseAccess? GetDatabaseAccess(string connectionName)
    {
        var service = _resolver.GetDatabaseService(_generalApplicationData, connectionName);
        return service is null ? null : new ChatDatabaseAccess(service, _generalApplicationData, _auditService, _messageForUserTools);
    }
}

/// <summary>Adapter over the host <see cref="IDatabaseService"/> for the shared chat tools.</summary>
public sealed class ChatDatabaseAccess : IChatDatabaseAccess
{
    private readonly IDatabaseService _service;
    private readonly IGeneralApplicationData? _generalApplicationData;
    private readonly IAuditService? _auditService;
    private readonly IMessageForUserTools? _messageForUserTools;

    public ChatDatabaseAccess(
        IDatabaseService service,
        IGeneralApplicationData? generalApplicationData = null,
        IAuditService? auditService = null,
        IMessageForUserTools? messageForUserTools = null)
    {
        _service = service;
        _generalApplicationData = generalApplicationData;
        _auditService = auditService;
        _messageForUserTools = messageForUserTools;
    }

    public string Database => _service.Database;

    public IReadOnlyList<string> GetSchemas(string databaseName, string schemaPattern)
        => _service.GetSchemas(databaseName, schemaPattern).ToList();

    public IReadOnlyList<ChatDatabaseObject> GetDbObjects(
        string databaseName,
        string schemaName,
        string objectPattern,
        ChatObjectType type)
    {
        return _service.GetDbObjects(databaseName, schemaName, objectPattern, MapType(type))
            .Select(o => new ChatDatabaseObject(o.Name, o.Desc))
            .ToList();
    }

    public IReadOnlyList<ChatDatabaseColumn> GetColumns(
        string databaseName,
        string schemaName,
        string objectName,
        string columnPattern)
    {
        return _service.GetColumns(databaseName, schemaName, objectName, columnPattern)
            .Select(c => new ChatDatabaseColumn(c.Name, c.FullTypeName))
            .ToList();
    }

    public async Task<string?> GetCreateTableTextAsync(string database, string schema, string table)
        => await _service.GetCreateTableText(database, schema, table).ConfigureAwait(false);

    public async Task<string?> GetCreateViewTextAsync(string database, string schema, string view)
        => await _service.GetCreateViewText(database, schema, view).ConfigureAwait(false);

    public async Task<string?> GetCreateProcedureTextAsync(string database, string schema, string procedure)
        => await _service.GetCreateProcedureText(database, schema, procedure, forceFreshCode: true).ConfigureAwait(false);

    public async Task<string?> GetCreateExternalTextAsync(string database, string schema, string externalTable)
        => await _service.GetCreateExternalText(database, schema, externalTable).ConfigureAwait(false);

    public async Task<string?> GetCreateSynonymTextAsync(string database, string schema, string synonym)
        => await _service.GetCreateSynonymText(database, schema, synonym).ConfigureAwait(false);

    public async Task<string?> GetCreateIndexTextAsync(string database, string schema, string index)
        => await _service.GetCreateIndexText(database, schema, index).ConfigureAwait(false);

    public async Task<string?> GetCreatePartitionTextAsync(string database, string schema, string partition)
        => await _service.GetCreatePartitionText(database, schema, partition).ConfigureAwait(false);

    public string GetCheckDistributeText(string database, string schema, string table)
        => _service.GetCheckDistributeText(database, schema, table);

    public async Task<int> ExecuteNonQueryAsync(
        string sql,
        string databaseName,
        CancellationToken cancellationToken = default)
    {
        // AI executions obey the same connection safety gate as interactive
        // runs. Without host wiring (unit tests) the connection resolves to
        // Normal and the gate is a no-op. The SQL may be a batch, so it is
        // split and every statement is classified (a leading SELECT must not
        // hide a later DROP).
        var classifications = SqlSafetyGate.ClassifyStatements(
            sql,
            SqlDialectResolver.ForDatabaseType(_service.DatabaseType));
        var settings = SqlSafetyGate.Resolve(_generalApplicationData, _service.Name);
        var decision = SqlSafetyGate.Evaluate(settings, classifications);
        SqlStatementClass statementClass = SqlStatementClassifier.MaxClass(classifications);
        string correlationId = Guid.NewGuid().ToString("N");

        void Audit(string outcome, long durationMs, long? rowsAffected, string? error)
            => _auditService?.Record(new AuditEventDraft(
                AuditActors.Ai,
                _service.Name,
                databaseName,
                _service.DatabaseType.ToString(),
                statementClass,
                sql,
                durationMs,
                outcome,
                RowsAffected: rowsAffected,
                ErrorMessage: error,
                CorrelationId: correlationId));

        if (decision.Kind == SqlSafetyDecisionKind.Blocked)
        {
            Audit(AuditOutcomes.Blocked, 0, null, decision.Message);
            throw new InvalidOperationException(decision.Message);
        }

        if (decision.Kind == SqlSafetyDecisionKind.ConfirmationRequired)
        {
            string preview = LogMessageRedactor.Redact(sql.Trim());
            if (preview.Length > 1000)
            {
                preview = preview[..1000] + "…";
            }

            bool confirmed = _messageForUserTools is not null
                && await _messageForUserTools.ShowConfirmationDialogAsync(
                    decision.Message + Environment.NewLine + Environment.NewLine + preview,
                    "Production connection — confirm execution").ConfigureAwait(false);
            if (!confirmed)
            {
                Audit(AuditOutcomes.Blocked, 0, null, "User declined the production confirmation for an AI execution.");
                throw new InvalidOperationException(
                    "Execution blocked: the connection is marked as production and the mutating statement was not confirmed.");
            }
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await using var connection = _service.GetConnection(databaseName, pooling: false);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            if (_service is IDatabaseConnectionConfigurator configurator)
            {
                configurator.ConfigureOpenConnection(connection);
            }

            // The interactive pipeline applies the server-side read-only switch;
            // AI executions must not run with a weaker session than the editor.
            if (settings.Mode == ConnectionSafetyMode.ReadOnly
                && _service.Capabilities?.SupportsReadOnlySession == true
                && SqlSafetyGate.GetReadOnlySessionSql(_service.DatabaseType) is { } sessionSql)
            {
                await using var sessionCommand = _service.CreateCommandFromConnection(connection);
                sessionCommand.CommandText = sessionSql.EnableSql;
                await sessionCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var command = _service.CreateCommandFromConnection(connection);
            command.CommandText = sql;
            int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            Audit(AuditOutcomes.Success, stopwatch.ElapsedMilliseconds, affected, null);
            return affected;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Audit(AuditOutcomes.Failed, stopwatch.ElapsedMilliseconds, null, ex.Message);
            throw;
        }
    }

    public IReadOnlyList<string>? TryGetDistributionColumns(string database, string schema, string table)
    {
        if (_service is not INetezza netezza)
        {
            return null;
        }

        if (!netezza.DistributionDictionary.ContainsKey(database))
            netezza.FillDistInfoForDatabase(database);

        return netezza.DistributionDictionary.TryGetValue(database, out var bySchema)
            && bySchema.TryGetValue(schema, out var byTable)
            && byTable.TryGetValue(table, out var columns)
            && columns.Count > 0
                ? columns
                : null;
    }

    public IReadOnlyList<string>? TryGetOrganizeColumns(string database, string schema, string table)
    {
        if (_service is not INetezza netezza)
        {
            return null;
        }

        return netezza.OrganizeDictionary.TryGetValue(database, out var bySchema)
            && bySchema.TryGetValue(schema, out var byTable)
            && byTable.TryGetValue(table, out var columns)
            && columns.Count > 0
                ? columns
                : null;
    }

    private static TypeInDatabaseEnum MapType(ChatObjectType type) => type switch
    {
        ChatObjectType.Table => TypeInDatabaseEnum.Table,
        ChatObjectType.View => TypeInDatabaseEnum.View,
        ChatObjectType.Procedure => TypeInDatabaseEnum.Procedure,
        ChatObjectType.Function => TypeInDatabaseEnum.Function,
        ChatObjectType.ExternalTable => TypeInDatabaseEnum.ExternalTable,
        ChatObjectType.Synonym => TypeInDatabaseEnum.Synonym,
        ChatObjectType.Fluid => TypeInDatabaseEnum.Fluid,
        ChatObjectType.Index => TypeInDatabaseEnum.Index,
        ChatObjectType.Partition => TypeInDatabaseEnum.Partition,
        _ => TypeInDatabaseEnum.otherNoneEntry
    };
}
