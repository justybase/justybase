using JustyBase.PluginCommon.Models;
using System.Data.Common;
using MySqlService = MySqlPlugin.MySql;

namespace JustyBase.Tests;

/// <summary>
/// Live MySQL coverage for the Avalonia MySQL plugin, which now talks to the
/// out-of-process justybase-driver-host-mysql sidecar. Soft-skips unless both
/// the server (<c>MYSQL_LIVE_TEST_*</c>) and the sidecar
/// (<c>JUSTYBASE_DRIVER_HOST_MYSQL</c>) are configured — mirroring the
/// desktop live tests.
/// </summary>
public sealed class MySqlPluginLiveTests
{
    [Fact]
    public async Task MySqlPlugin_OpensServerCreatesTableAndReadsBack()
    {
        var host = Environment.GetEnvironmentVariable("MYSQL_LIVE_TEST_HOST");
        var database = Environment.GetEnvironmentVariable("MYSQL_LIVE_TEST_DATABASE");
        var user = Environment.GetEnvironmentVariable("MYSQL_LIVE_TEST_USER");
        var password = Environment.GetEnvironmentVariable("MYSQL_LIVE_TEST_PASSWORD");
        var port = int.TryParse(Environment.GetEnvironmentVariable("MYSQL_LIVE_TEST_PORT"), out var p) ? p : 3306;
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(password)) return;

        var sidecar = Environment.GetEnvironmentVariable("JUSTYBASE_DRIVER_HOST_MYSQL");
        if (string.IsNullOrWhiteSpace(sidecar) || !File.Exists(sidecar)) return;

        bool reachable;
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await client.ConnectAsync(host, port, cts.Token);
            reachable = client.Connected;
        }
        catch { reachable = false; }
        if (!reachable) return; // soft-skip

        var service = new MySqlService(new DbConnectionOptions(
            Username: user, Password: password, Port: port.ToString(), Ip: host, Database: database ?? ""));
        await using var connection = service.GetConnection(database);
        await connection.OpenAsync();

        var table = "jbtest_" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            await ExecAsync(connection, $"CREATE TABLE {table} (id INT PRIMARY KEY, name VARCHAR(50))");
            await ExecAsync(connection, $"INSERT INTO {table} VALUES (1, 'ala')");

            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT id, name FROM {table}";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(1, reader.GetInt32(0));
            Assert.Equal("ala", reader.GetString(1));
            Assert.False(await reader.ReadAsync());
        }
        finally
        {
            await ExecAsync(connection, $"DROP TABLE IF EXISTS {table}");
        }
    }

    private static async Task ExecAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
