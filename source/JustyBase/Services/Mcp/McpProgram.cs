using JustyBase.Common.Contracts;
using JustyBase.Mcp;
using JustyBase.Services.Documents;
using Microsoft.Extensions.DependencyInjection;

namespace JustyBase.Services.Mcp;

/// <summary>
/// Entry point for the <c>--mcp</c> process mode: builds the same service provider
/// as the GUI (no Avalonia lifetime), checks the MCP master switch, and runs the
/// stdio MCP server until the agent disconnects. Exit code 2 when MCP is disabled.
/// </summary>
public static class McpProgram
{
    public static async Task<int> RunAsync()
    {
        var collection = new ServiceCollection();
        collection.AddCommonServices();
        using var provider = collection.BuildServiceProvider();

        var appData = provider.GetRequiredService<IGeneralApplicationData>();
        bool enabled = appData.Config.McpEnabled
            || string.Equals(Environment.GetEnvironmentVariable("JUSTYBASE_MCP"), "1", StringComparison.Ordinal);
        if (!enabled)
        {
            Console.Error.WriteLine(
                "JustyBase MCP server is disabled. Enable it in Settings -> MCP Server, or set JUSTYBASE_MCP=1.");
            return 2;
        }

        var hostContext = new AvaloniaMcpHostContext(
            appData,
            provider.GetRequiredService<IDatabaseServiceResolver>());
        await McpServerRunner.RunStdioAsync(hostContext).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Executable path agents should launch (this process).</summary>
    public static string ExecutablePath => Environment.ProcessPath ?? "JustyBase.exe";

    private static string JsonEscape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal);

    private static string TomlEscape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    /// <summary>Claude Code / Claude Desktop style <c>.mcp.json</c> snippet.</summary>
    public static string BuildClaudeConfigJson() => $$"""
        {
          "mcpServers": {
            "justybase": {
              "command": "{{JsonEscape(ExecutablePath)}}",
              "args": ["--mcp"]
            }
          }
        }
        """;

    /// <summary>VS Code / GitHub Copilot <c>.vscode/mcp.json</c> snippet.</summary>
    public static string BuildCopilotConfigJson() => $$"""
        {
          "servers": {
            "justybase": {
              "type": "stdio",
              "command": "{{JsonEscape(ExecutablePath)}}",
              "args": ["--mcp"]
            }
          }
        }
        """;

    /// <summary>OpenCode <c>opencode.json</c> snippet.</summary>
    public static string BuildOpenCodeConfigJson() => $$"""
        {
          "$schema": "https://opencode.ai/config.json",
          "mcp": {
            "justybase": {
              "type": "local",
              "command": ["{{JsonEscape(ExecutablePath)}}", "--mcp"],
              "enabled": true
            }
          }
        }
        """;

    /// <summary>Codex <c>config.toml</c> snippet.</summary>
    public static string BuildCodexConfigToml() => $"""
        [mcp_servers.justybase]
        command = "{TomlEscape(ExecutablePath)}"
        args = ["--mcp"]
        """;
}
