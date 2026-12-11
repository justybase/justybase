using System.Data.Common;
using System.Text.RegularExpressions;
using JustyBase.NetezzaSqlParser.Dialects;
using JustyBase.PluginCommon.Contracts;

namespace JustyBase.Services;

public interface ISqlVariableProcessor
{
    ValueTask AddSessionVariableAsync(
        Match m,
        DbConnection? con,
        string localTitle,
        IDatabaseService? databaseService,
        string selectedConnectionName,
        CancellationToken cancellationToken = default);
    string ReplaceVariablesP2(string query, List<string> toAsk);
    string ReplaceSessionVariables(string query);
    Task<(string Query, bool IsCancel)> AskAndReplaceVariablesFromUserAsync(string query, SqlDialect dialect = SqlDialect.Netezza);
}
