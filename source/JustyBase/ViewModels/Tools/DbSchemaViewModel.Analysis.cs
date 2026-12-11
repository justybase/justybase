using System.Data;
using System.Data.Common;
using System.Diagnostics;
using JustyBase.NetezzaSqlParser.Scripts;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Safety;
using JustyBase.Services;
using JustyBase.Services.Audit;
using JustyBase.Services.Database;
using JustyBase.Services.Documents;

namespace JustyBase.ViewModels.Tools;

/// <summary>Schema-tree analysis actions that execute SQL and open a document (explain tree).</summary>
public sealed partial class DbSchemaViewModel
{
    private async Task ShowExplainTreeAsync(string connectionName)
    {
        var item = LastItemConrtextMenuReq ?? throw new InvalidOperationException("No schema item is selected.");

        try
        {
            string explainSql = await IDatabaseSchemaItem.GetCode(
                item,
                connectionName,
                "EXPLAIN",
                _generalApplicationData,
                _simpleLogger,
                _databaseServiceResolver);

            if (string.IsNullOrWhiteSpace(explainSql))
            {
                _messageForUserTools.ShowSimpleMessageBoxInstance(
                    "This engine does not provide an explain statement for the selected object.",
                    "Explain plan tree");
                return;
            }

            var resolver = _databaseServiceResolver;
            if (resolver is null)
            {
                _messageForUserTools.ShowSimpleMessageBoxInstance(
                    "The database service resolver is not available.",
                    "Explain plan tree");
                return;
            }

            string database = item.Database;
            List<string> planLines = await Task.Run(() =>
                ReadExplainLines(resolver, connectionName, database, explainSql));

            ActiveDocumentManager.OpenExplainPlanDocument(planLines, $"{item.CurrentSchema}.{item.Name}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
            _messageForUserTools.ShowSimpleMessageBoxInstance(ex.Message, "Explain plan tree");
        }
    }

    private List<string> ReadExplainLines(
        IDatabaseServiceResolver resolver,
        string connectionName,
        string database,
        string explainSql)
    {
        IDatabaseService service = resolver.GetDatabaseService(_generalApplicationData, connectionName)
            ?? throw new InvalidOperationException($"Connection '{connectionName}' is not available.");

        string correlationId = Guid.NewGuid().ToString("N");
        var stopwatch = Stopwatch.StartNew();

        void Audit(string outcome, string? error)
            => _auditService?.Record(new AuditEventDraft(
                AuditActors.User,
                connectionName,
                database,
                service.DatabaseType.ToString(),
                SqlStatementClass.Read,
                explainSql,
                stopwatch.ElapsedMilliseconds,
                outcome,
                ErrorMessage: error,
                CorrelationId: correlationId));

        try
        {
            using DbConnection connection = service.GetConnection(database, pooling: false);
            service.ChangeDatabaseIfNeeded(connection, database);
            if (connection.State != ConnectionState.Open)
            {
                connection.Open();
            }

            if (service is IDatabaseConnectionConfigurator configurator)
            {
                configurator.ConfigureOpenConnection(connection);
            }

            // Explain scripts may be multi-statement (Oracle: EXPLAIN PLAN
            // followed by the DBMS_XPLAN readback). Execute each statement on
            // this connection in order and collect every result column.
            var lines = new List<string>();
            foreach (string statement in SqlStatementScanner.Split(
                explainSql,
                SqlDialectResolver.ForDatabaseType(service.DatabaseType)))
            {
                if (string.IsNullOrWhiteSpace(statement))
                {
                    continue;
                }

                using DbCommand command = service.CreateCommandFromConnection(connection);
                command.CommandText = statement;
                using DbDataReader reader = command.ExecuteReader();
                while (reader.Read())
                {
                    object? value = reader.GetValue(0);
                    lines.Add(value is DBNull ? string.Empty : value?.ToString() ?? string.Empty);
                }
            }

            if (service is IExplainTuningAdvisor tuningAdvisor)
            {
                try
                {
                    foreach (string hint in tuningAdvisor.GetTuningHints(string.Join('\n', lines), sql: null))
                    {
                        lines.Add($"Tuning hint: {hint}");
                    }
                }
                catch (Exception hintEx) when (hintEx is not OutOfMemoryException)
                {
                    _simpleLogger.TrackError(hintEx, isCrash: false);
                }
            }

            Audit(AuditOutcomes.Success, null);
            return lines;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Audit(AuditOutcomes.Failed, ex.Message);
            throw;
        }
    }
}
