using Porta.Pty;
using System.Text;

namespace JustyBase.Services.Terminal;

/// <summary>
/// A shell process in a pseudo-terminal (Porta.Pty: ConPTY on Windows, forkpty on
/// Unix) feeding a <see cref="TerminalScreen"/>. Process output is pumped on a
/// background reader; writing goes straight to the PTY input stream.
/// </summary>
public sealed class TerminalSession : IDisposable
{
    private readonly IPtyConnection _connection;
    private readonly CancellationTokenSource _disposeCts = new();
    private bool _disposed;

    private TerminalSession(IPtyConnection connection, TerminalScreen screen)
    {
        _connection = connection;
        Screen = screen;
        connection.ProcessExited += (_, e) => Exited?.Invoke(this, e.ExitCode);
    }

    public TerminalScreen Screen { get; }

    public event EventHandler<int>? Exited;

    public bool HasExited => _connection.HasExited;

    public static string ResolveDefaultShell()
    {
        if (OperatingSystem.IsWindows())
        {
            return FindOnPath("pwsh.exe")
                ?? FindOnPath("powershell.exe")
                ?? Environment.GetEnvironmentVariable("ComSpec")
                ?? "cmd.exe";
        }

        string shell = Environment.GetEnvironmentVariable("SHELL") ?? string.Empty;
        return shell.Length > 0 ? shell : "/bin/bash";
    }

    public static async Task<TerminalSession> StartAsync(
        TerminalScreen screen,
        string? shell = null,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(screen);

        var options = new PtyOptions
        {
            App = shell ?? ResolveDefaultShell(),
            Cols = screen.Columns,
            Rows = screen.Rows,
            Cwd = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
            InheritEnvironment = true,
            Environment = new Dictionary<string, string>
            {
                ["TERM"] = "xterm-256color",
            },
        };

        IPtyConnection connection = await PtyProvider.SpawnAsync(options, cancellationToken).ConfigureAwait(false);
        var session = new TerminalSession(connection, screen);
        _ = Task.Run(session.ReadLoopAsync);
        return session;
    }

    public void WriteInput(ReadOnlySpan<byte> bytes)
    {
        if (_disposed || _connection.HasExited)
        {
            return;
        }

        _connection.WriterStream.Write(bytes);
        _connection.WriterStream.Flush();
    }

    public void WriteInput(string text) =>
        WriteInput(Encoding.UTF8.GetBytes(text));

    public void Resize(int columns, int rows)
    {
        columns = Math.Max(1, columns);
        rows = Math.Max(1, rows);
        Screen.Resize(columns, rows);
        if (!_connection.HasExited)
        {
            _connection.Resize(columns, rows);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _disposeCts.Cancel();
        try
        {
            if (!_connection.HasExited)
            {
                _connection.Kill();
            }
        }
        catch (InvalidOperationException)
        {
            // Already exited between check and kill.
        }

        _connection.Dispose();
        _disposeCts.Dispose();
    }

    private async Task ReadLoopAsync()
    {
        byte[] buffer = new byte[8192];
        Stream reader = _connection.ReaderStream;
        try
        {
            while (!_disposeCts.IsCancellationRequested)
            {
                int read = await reader.ReadAsync(buffer, _disposeCts.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                Screen.Write(buffer.AsSpan(0, read));
            }
        }
        catch (OperationCanceledException)
        {
            // Dispose path.
        }
        catch (IOException)
        {
            // PTY closed when the shell exits.
        }
        catch (ObjectDisposedException)
        {
            // Dispose path.
        }
    }

    private static string? FindOnPath(string fileName)
    {
        string? pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVariable))
        {
            return null;
        }

        foreach (string directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(directory.Trim(), fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
