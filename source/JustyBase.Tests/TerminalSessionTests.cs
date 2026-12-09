using JustyBase.Services.Terminal;

namespace JustyBase.Tests;

/// <summary>Live PTY smoke test: spawns the default shell and round-trips an echo.</summary>
public sealed class TerminalSessionTests
{
    [Fact]
    public async Task Session_echoes_input_through_the_pty()
    {
        TerminalScreen screen = new(80, 24);
        TerminalSession? session = null;
        try
        {
            session = await TerminalSession.StartAsync(screen);
        }
        catch (PlatformNotSupportedException)
        {
            // PTY unavailable on this platform (e.g. no ConPTY): nothing to verify here.
            return;
        }

        using (session)
        {
            session.WriteInput("echo jb-term-marker-42\r\n");

            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline && !screen.GetText().Contains("jb-term-marker-42", StringComparison.Ordinal))
            {
                await Task.Delay(50);
            }

            Assert.Contains("jb-term-marker-42", screen.GetText());
        }
    }
}
