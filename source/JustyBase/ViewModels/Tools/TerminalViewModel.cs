using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using JustyBase.Helpers;
using JustyBase.Services.Terminal;

namespace JustyBase.ViewModels.Tools;

/// <summary>
/// Integrated terminal tool: one shell session in a pseudo-terminal, started lazily
/// on first attach (never at app startup).
/// </summary>
public sealed partial class TerminalViewModel : Tool, IDisposable
{
    private bool _disposed;
    private bool _started;

    [ObservableProperty]
    private TerminalSession? _session;

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private string _statusText = "Not started";

    public TerminalScreen Screen { get; } = new(80, 24);

    public async Task EnsureStartedAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            return;
        }

        _started = true;
        await StartCoreAsync();
    }

    public void Resize(int columns, int rows)
    {
        if (columns < 1 || rows < 1)
        {
            return;
        }

        if (Session is not null)
        {
            Session.Resize(columns, rows);
        }
        else
        {
            Screen.Resize(columns, rows);
        }
    }

    [RelayCommand]
    private async Task RestartAsync()
    {
        StopSession();
        await StartCoreAsync();
    }

    [RelayCommand]
    private void Clear() => Screen.Clear();

    private async Task StartCoreAsync()
    {
        try
        {
            StatusText = "Starting shell…";
            // No ConfigureAwait(false): the session properties are bound by the view and
            // must be updated on the UI thread (same pattern as other tool view models).
            Session = await TerminalSession.StartAsync(Screen);
            Session.Exited += OnSessionExited;
            IsRunning = true;
            StatusText = TerminalSession.ResolveDefaultShell();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            IsRunning = false;
            StatusText = $"Failed to start shell: {ex.Message}";
        }
    }

    private void OnSessionExited(object? sender, int exitCode) =>
        _ = UiThreadMarshal.InvokeAsync(() =>
        {
            IsRunning = false;
            StatusText = $"Shell exited (code {exitCode})";
        });

    private void StopSession()
    {
        if (Session is { } session)
        {
            session.Exited -= OnSessionExited;
            session.Dispose();
            Session = null;
        }

        IsRunning = false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopSession();
        GC.SuppressFinalize(this);
    }
}
