namespace JustyBase.PluginCommon.Enums;

/// <summary>
/// How strongly the host guards statements executed over a saved connection.
/// </summary>
public enum ConnectionSafetyMode
{
    /// <summary>Normal execution; only the dialect lint/risk warnings apply.</summary>
    Normal,

    /// <summary>
    /// Only metadata and read statements run. Anything that would change data,
    /// schema or session state in a mutating way is rejected before it reaches
    /// the engine (plus a server-side read-only session where the driver
    /// declares <c>SupportsReadOnlySession</c>).
    /// </summary>
    ReadOnly,

    /// <summary>
    /// Mutating statements require an explicit confirmation showing the SQL and
    /// its classification before execution.
    /// </summary>
    Production
}
