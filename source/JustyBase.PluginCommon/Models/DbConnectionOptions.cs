namespace JustyBase.PluginCommon.Models;

/// <summary>
/// Typed connection coordinates for database service factories.
/// Replaces the positional <c>(username, password, port, ip, db, connectionTimeout)</c>
/// argument list that was easy to misorder at call sites.
/// Property names mirror <see cref="Contracts.IDatabaseConnectionInfo"/> so mapping is mechanical.
/// </summary>
public sealed record DbConnectionOptions(
    string Username = "",
    string Password = "",
    string Port = "",
    string Ip = "",
    string Database = "",
    int ConnectionTimeout = 0)
{
    /// <summary>Db2-only connection options; null when not configured.</summary>
    public Db2ConnectionOptions? Db2Options { get; init; }

    /// <summary>Oracle-only connection options; null when not configured.</summary>
    public OracleConnectionOptions? OracleOptions { get; init; }

    /// <summary>SSH tunnel settings; null when not configured.</summary>
    public SshTunnelOptions? SshOptions { get; init; }

    /// <summary>
    /// Generic TLS mode label ("Disable", "Prefer", "Require", "VerifyCA", "VerifyFull");
    /// null/empty keeps the driver default. Each plugin maps it to its native setting.
    /// With <see cref="SshOptions"/> enabled the driver connects to 127.0.0.1, so
    /// name-checking modes (VerifyFull) validate the tunnel endpoint, not the real server.
    /// </summary>
    public string? SslMode { get; init; }
}
