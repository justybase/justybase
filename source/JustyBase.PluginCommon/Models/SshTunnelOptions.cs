namespace JustyBase.PluginCommon.Models;

/// <summary>
/// SSH port-forwarding settings stored beside the generic login data. When enabled,
/// the database connection is made to 127.0.0.1 on a local port forwarded through
/// the SSH jump host (key/agent authentication only; no SSH password is stored).
/// Certificate name checks see 127.0.0.1, so prefer VerifyCA over VerifyFull with a tunnel.
/// </summary>
public sealed record SshTunnelOptions
{
    public bool Enabled { get; init; }

    /// <summary>Jump host name or IP.</summary>
    public string? Host { get; init; }

    /// <summary>SSH port (default 22).</summary>
    public int Port { get; init; } = 22;

    /// <summary>SSH user name on the jump host.</summary>
    public string? UserName { get; init; }

    /// <summary>Path to the identity (private key) file; empty uses the agent/default keys.</summary>
    public string? IdentityFile { get; init; }
}
