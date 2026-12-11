using System.Data.Common;

namespace JustyBase.PluginCommon.Contracts;

/// <summary>
/// Optional per-driver hook invoked by the host after a statement completed
/// successfully on the given connection. Implemented by drivers with
/// session-local side effects that must be harvested after execution (for
/// example draining Oracle <c>DBMS_OUTPUT</c> lines into the output log).
/// Implementations must not throw for expected conditions; the host also
/// guards the call.
/// </summary>
public interface IPostStatementProcessor
{
    /// <summary>Called after <paramref name="sql"/> executed successfully on <paramref name="connection"/>.</summary>
    void OnStatementExecuted(DbConnection connection, string sql);

    /// <summary>Enables or disables statement-output capture for subsequent statements (SQL*Plus <c>SET SERVEROUTPUT</c>).</summary>
    void SetStatementOutputEnabled(bool enabled);
}
