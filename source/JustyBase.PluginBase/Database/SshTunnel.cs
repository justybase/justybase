using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using JustyBase.PluginCommon.Models;

namespace JustyBase.PluginDatabaseBase.Database;

/// <summary>Builds the OpenSSH command line for a local port-forward tunnel.</summary>
public static class SshTunnelArguments
{
    public static IReadOnlyList<string> Build(
        SshTunnelOptions options, int localPort, string targetHost, int targetPort)
    {
        ArgumentNullException.ThrowIfNull(options);

        var arguments = new List<string>
        {
            "-N",
            "-L",
            $"{localPort}:{targetHost}:{targetPort}",
            "-o",
            "ExitOnForwardFailure=yes",
            "-o",
            "BatchMode=yes",
            "-o",
            "ConnectTimeout=15",
        };

        if (options.Port > 0 && options.Port != 22)
        {
            arguments.Add("-p");
            arguments.Add(options.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(options.IdentityFile))
        {
            arguments.Add("-i");
            arguments.Add(options.IdentityFile.Trim());
        }

        string host = (options.Host ?? string.Empty).Trim();
        string destination = string.IsNullOrWhiteSpace(options.UserName)
            ? host
            : $"{options.UserName.Trim()}@{host}";
        arguments.Add(destination);
        return arguments;
    }

    /// <summary>Locates the OpenSSH client: PATH first, then the Windows inbox OpenSSH location.</summary>
    public static string? FindSshExecutable()
    {
        string fileName = OperatingSystem.IsWindows() ? "ssh.exe" : "ssh";
        string? pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVariable))
        {
            foreach (string directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(directory.Trim(), fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        if (OperatingSystem.IsWindows())
        {
            string systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string inbox = Path.Combine(systemRoot, "System32", "OpenSSH", fileName);
            if (File.Exists(inbox))
            {
                return inbox;
            }
        }

        string unixDefault = OperatingSystem.IsWindows() ? string.Empty : "/usr/bin/ssh";
        return unixDefault.Length > 0 && File.Exists(unixDefault) ? unixDefault : null;
    }
}

/// <summary>
/// One live <c>ssh -N -L</c> forwarding process. Starts the process, waits until the
/// local port accepts connections, and captures stderr for diagnostics.
/// </summary>
public sealed class SshTunnel : IDisposable
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(15);

    private readonly Process _process;
    private readonly StringBuilder _stderr = new();
    private readonly Lock _stderrLock = new();
    private bool _disposed;

    private SshTunnel(Process process, int localPort)
    {
        _process = process;
        LocalPort = localPort;
    }

    public int LocalPort { get; }

    public bool IsAlive => !_disposed && !_process.HasExited;

    public static SshTunnel Start(SshTunnelOptions options, string targetHost, int targetPort)
    {
        ArgumentNullException.ThrowIfNull(options);
        string host = (options.Host ?? string.Empty).Trim();
        if (host.Length == 0)
        {
            throw new InvalidOperationException("SSH tunnel host is empty.");
        }

        if (string.IsNullOrWhiteSpace(targetHost) || targetPort <= 0)
        {
            throw new InvalidOperationException("SSH tunnel target host/port is empty.");
        }

        string executable = SshTunnelArguments.FindSshExecutable()
            ?? throw new InvalidOperationException(
                "OpenSSH client (ssh) was not found. Install OpenSSH or add ssh to PATH.");

        int localPort = GetFreePort();
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in SshTunnelArguments.Build(options, localPort, targetHost, targetPort))
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var tunnel = new SshTunnel(process, localPort);
        process.ErrorDataReceived += (_, e) => tunnel.AppendStderr(e.Data);
        process.OutputDataReceived += (_, e) => tunnel.AppendStderr(e.Data);
        process.Start();
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        try
        {
            tunnel.WaitForListener();
        }
        catch
        {
            tunnel.Dispose();
            throw;
        }

        return tunnel;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or System.ComponentModel.Win32Exception
            or AggregateException
            or NotSupportedException)
        {
            // Already exited between the check and Kill, or the OS refused the kill
            // (access denied). Cleanup stays best-effort: never throw from Dispose.
        }
        finally
        {
            _process.Dispose();
        }
    }

    private void WaitForListener()
    {
        DateTime deadline = DateTime.UtcNow + StartupTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (_process.HasExited)
            {
                throw new InvalidOperationException(
                    $"SSH tunnel exited early (code {_process.ExitCode}). {TailStderr()}".Trim());
            }

            try
            {
                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, LocalPort);
                return;
            }
            catch (SocketException)
            {
                Thread.Sleep(100);
            }
        }

        throw new InvalidOperationException(
            $"SSH tunnel did not start listening within {StartupTimeout.TotalSeconds:0} s. {TailStderr()}".Trim());
    }

    private void AppendStderr(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_stderrLock)
        {
            _stderr.AppendLine(line);
            if (_stderr.Length > 8192)
            {
                _stderr.Remove(0, _stderr.Length - 8192);
            }
        }
    }

    private string TailStderr()
    {
        lock (_stderrLock)
        {
            return _stderr.ToString().Trim();
        }
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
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
