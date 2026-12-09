using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using JustyBase.Helpers;
using JustyBase.Services.Terminal;
using System.Diagnostics.CodeAnalysis;

namespace JustyBase.ViewModels.Tools;

/// <summary>
/// Integrated terminal tool: one shell session in a pseudo-terminal, started lazily
/// on first attach (never at app startup).
/// </summary>
public sealed partial class TerminalViewModel : Tool, IDisposable
{
    // The gate lives for the view model's lifetime: an in-flight start may still release
    // it while the tool is closing, so disposing it would strand the waiter.
    [SuppressMessage(
        "Usage",
        "CA2213:DisposableFieldsShouldBeDisposed",
        Justification = "The start gate is intentionally not disposed while a start can be in flight.")]
    private readonly SemaphoreSlim _startGate = new(1, 1);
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

        await _startGate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
            await StartCoreAsync();
        }
        finally
        {
            _startGate.Release();
        }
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
        await _startGate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_disposed)
            {
                return;
            }

            StopSession();
            await StartCoreAsync();
        }
        finally
        {
            _startGate.Release();
        }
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
            TerminalSession session = await TerminalSession.StartAsync(Screen);
            if (_disposed)
            {
                session.Dispose();
                return;
            }

            Session = session;
            session.Exited += OnSessionExited;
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
            // A restart may already have replaced this session; do not clobber it.
            if (!ReferenceEquals(Session, sender))
            {
                return;
            }

            Session = null;
            if (sender is IDisposable disposable)
            {
                disposable.Dispose();
            }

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
