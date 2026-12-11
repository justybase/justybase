namespace JustyBase.PluginCommon.Models;

/// <summary>
/// One compiler diagnostic for a stored program unit (for example an Oracle
/// <c>ALL_ERRORS</c> row). Line and column are 1-based positions inside the
/// CREATE statement that produced the unit.
/// </summary>
public sealed record CompileErrorInfo(int Line, int Column, string Text);
