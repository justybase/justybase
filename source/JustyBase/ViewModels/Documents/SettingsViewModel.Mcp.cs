using CommunityToolkit.Mvvm.ComponentModel;
using JustyBase.Services.Mcp;

namespace JustyBase.ViewModels.Documents;

/// <summary>
/// MCP server settings: master switch, per-connection allowlist and ready-made
/// agent configuration snippets. The <c>--mcp</c> process mode also honors the
/// <c>JUSTYBASE_MCP=1</c> environment override (see <see cref="McpProgram"/>).
/// </summary>
public partial class SettingsViewModel
{
    [ObservableProperty]
    private bool _mcpEnabled;

    partial void OnMcpEnabledChanged(bool value)
    {
        _generalApplicationData.Config.McpEnabled = value;
        _generalApplicationData.SaveAppConfig();
    }

    /// <summary>Comma-separated allowlist editor over <c>Config.McpAllowedConnections</c> (empty = all).</summary>
    public string McpAllowedConnectionsText
    {
        get => string.Join(", ", _generalApplicationData.Config.McpAllowedConnections);
        set
        {
            _generalApplicationData.Config.McpAllowedConnections = value
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            _generalApplicationData.SaveAppConfig();
            OnPropertyChanged(nameof(McpAllowedConnectionsText));
        }
    }

    public string McpClaudeConfigText => McpProgram.BuildClaudeConfigJson();

    public string McpCopilotConfigText => McpProgram.BuildCopilotConfigJson();

    public string McpOpenCodeConfigText => McpProgram.BuildOpenCodeConfigJson();

    public string McpCodexConfigText => McpProgram.BuildCodexConfigToml();
}
