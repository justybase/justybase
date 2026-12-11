using JustyBase.PluginCommon.Models;

namespace JustyBase.PluginCommon.Contracts;

/// <summary>
/// Optional driver capability: after a stored-program-unit CREATE fails,
/// report the engine-recorded compiler diagnostics for the statement
/// (for example Oracle <c>ALL_ERRORS</c> rows). Returns an empty list when
/// the statement does not create a compilable unit or no diagnostics exist.
/// </summary>
public interface ICompileErrorSource
{
    IReadOnlyList<CompileErrorInfo> GetCompileErrorsForStatement(string sql);
}
