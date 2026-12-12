using System.Collections.Concurrent;
using JustyBase.PluginCommon.Models;
using CoreArguments = JustyBase.Core.Networking.SshTunnelArguments;
using CoreTunnel = JustyBase.Core.Networking.SshTunnel;

namespace JustyBase.PluginDatabaseBase.Database;

/// <summary>Builds the OpenSSH command line for a local port-forward tunnel.</summary>
public static class SshTunnelArguments
{
    public static IReadOnlyList<string> Build(
        SshTunnelOptions options, int localPort, string targetHost, int targetPort)
    {
        ArgumentNullException.ThrowIfNull(options);
        return CoreArguments.Build(ToEndpoint(options), localPort, targetHost, targetPort);
    }

    /// <summary>Locates the OpenSSH client: PATH first, then the Windows inbox OpenSSH location.</summary>
    public static string? FindSshExecutable() => CoreArguments.FindSshExecutable();

    internal static JustyBase.Core.Networking.SshTunnelEndpoint ToEndpoint(SshTunnelOptions options) =>
        new(options.Host, options.Port, options.UserName, options.IdentityFile);
}

/// <summary>
/// One live <c>ssh -N -L</c> forwarding process. Starts the process, waits until the
/// local port accepts connections, and captures stderr for diagnostics.
/// Implementation lives in the shared <c>JustyBase.Core.Networking.SshTunnel</c>.
/// </summary>
public sealed class SshTunnel : IDisposable
{
    private readonly CoreTunnel _inner;
    private bool _disposed;

    private SshTunnel(CoreTunnel inner)
    {
        _inner = inner;
    }

    public int LocalPort => _inner.LocalPort;

    public bool IsAlive => !_disposed && _inner.IsAlive;

    public static SshTunnel Start(SshTunnelOptions options, string targetHost, int targetPort)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new SshTunnel(CoreTunnel.Start(SshTunnelArguments.ToEndpoint(options), targetHost, targetPort));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _inner.Dispose();
    }
}

/// <summary>
/// Owns live SSH tunnels by scope+connection key. Cached-service tunnels live until
/// the connection is removed from the registry cache; transient tunnels (connection
/// tests) are stopped explicitly via <see cref="StopTransient"/>.
/// </summary>
public sealed class SshTunnelManager
{
    private readonly ConcurrentDictionary<string, SshTunnel> _tunnels =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, object> _startGates =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _cancelledStarts =
        new(StringComparer.OrdinalIgnoreCase);

    public SshTunnel StartCached(string connectionName, SshTunnelOptions options, string targetHost, int targetPort) =>
        Start("cached", connectionName, options, targetHost, targetPort);

    public SshTunnel StartTransient(string connectionName, SshTunnelOptions options, string targetHost, int targetPort) =>
        Start("transient", connectionName, options, targetHost, targetPort);

    public void StopCached(string connectionName)
    {
        // A cached start may be in flight (first connect); remember the stop so a tunnel
        // that finishes connecting afterwards is disposed instead of staying owned.
        _cancelledStarts.TryAdd("cached:" + connectionName, 0);
        Stop("cached", connectionName);
    }

    public void StopTransient(string connectionName)
    {
        // A connection test can time out while ssh is still handshaking; remember the
        // stop so a tunnel that finishes connecting afterwards is disposed, not leaked.
        _cancelledStarts.TryAdd("transient:" + connectionName, 0);
        Stop("transient", connectionName);
    }

    private SshTunnel Start(string scope, string connectionName, SshTunnelOptions options, string targetHost, int targetPort)
    {
        string key = scope + ":" + connectionName;

        // Serialize starts per connection: two simultaneous first connects (schema load
        // and F5) used to launch two ssh processes and leak the loser.
        object gate = _startGates.GetOrAdd(key, static _ => new object());
        lock (gate)
        {
            _cancelledStarts.TryRemove(key, out _);
            if (_tunnels.TryGetValue(key, out SshTunnel? existing))
            {
                if (existing.IsAlive)
                {
                    return existing;
                }

                // The ssh process died (network drop): drop the stale owner so its Process
                // handle is released before a replacement is tracked.
                if (_tunnels.TryRemove(key, out SshTunnel? dead))
                {
                    dead.Dispose();
                }
            }

            SshTunnel tunnel = SshTunnel.Start(options, targetHost, targetPort);
            if (_cancelledStarts.TryRemove(key, out _))
            {
                // Cancelled while connecting (probe timeout): the caller already gave up, so
                // keep nothing alive. Its connect attempt then fails with a normal refusal.
                tunnel.Dispose();
                return tunnel;
            }

            _tunnels[key] = tunnel;
            return tunnel;
        }
    }

    private void Stop(string scope, string connectionName)
    {
        if (_tunnels.TryRemove(scope + ":" + connectionName, out SshTunnel? tunnel))
        {
            tunnel.Dispose();
        }
    }

    /// <summary>Stops every tunnel (application shutdown); safe to call more than once.</summary>
    public void StopAll()
    {
        foreach (string key in _tunnels.Keys)
        {
            if (_tunnels.TryRemove(key, out SshTunnel? tunnel))
            {
                tunnel.Dispose();
            }
        }
    }
}
