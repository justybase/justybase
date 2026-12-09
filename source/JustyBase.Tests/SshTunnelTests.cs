using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Database;

namespace JustyBase.Tests;

public sealed class SshTunnelTests
{
    [Fact]
    public void Build_includes_forward_batchmode_and_destination()
    {
        var options = new SshTunnelOptions
        {
            Enabled = true,
            Host = "jump.example.com",
            Port = 22,
            UserName = "deploy",
        };

        IReadOnlyList<string> args = SshTunnelArguments.Build(options, localPort: 15432, targetHost: "db.internal", targetPort: 5480);

        Assert.Contains("-N", args);
        Assert.Contains("15432:db.internal:5480", args);
        Assert.Contains("ExitOnForwardFailure=yes", args);
        Assert.Contains("BatchMode=yes", args);
        Assert.Equal("deploy@jump.example.com", args[^1]);
        Assert.DoesNotContain("-p", args);
        Assert.DoesNotContain("-i", args);
    }

    [Fact]
    public void Build_includes_nondefault_port_and_identity_file()
    {
        var options = new SshTunnelOptions
        {
            Enabled = true,
            Host = "jump.example.com",
            Port = 2222,
            UserName = null,
            IdentityFile = "~/.ssh/id_ed25519",
        };

        IReadOnlyList<string> args = SshTunnelArguments.Build(options, localPort: 15432, targetHost: "127.0.0.1", targetPort: 5432);

        int portIndex = args.ToList().IndexOf("-p");
        Assert.True(portIndex >= 0);
        Assert.Equal("2222", args[portIndex + 1]);

        int identityIndex = args.ToList().IndexOf("-i");
        Assert.True(identityIndex >= 0);
        Assert.Equal("~/.ssh/id_ed25519", args[identityIndex + 1]);

        Assert.Equal("jump.example.com", args[^1]);
    }
}
