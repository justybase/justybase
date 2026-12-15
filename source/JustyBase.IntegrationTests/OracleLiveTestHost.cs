using JustyBase.PluginCommon.Models;

namespace JustyBase.IntegrationTests;

/// <summary>
/// Environment-gated Oracle live connection settings (<c>ORACLE_LIVE_TEST_*</c>),
/// mirroring the sibling <c>JustyBase.NetezzaSql</c> harness. Soft-skips when
/// configuration is missing, unless <c>ORACLE_LIVE_TEST_REQUIRED=true</c> —
/// then missing configuration fails loudly instead of silently skipping
/// (the Phase 0 / promotion-gate rule: no silent skips under REQUIRED).
/// </summary>
internal static class OracleLiveTestHost
{
    internal sealed record OracleLiveSettings(
        string Host,
        int Port,
        string Database,
        string User,
        string Password);

    internal static OracleLiveSettings? TryGetSettings()
    {
        string? host = Environment.GetEnvironmentVariable("ORACLE_LIVE_TEST_HOST");
        string? database = Environment.GetEnvironmentVariable("ORACLE_LIVE_TEST_DATABASE");
        string? user = Environment.GetEnvironmentVariable("ORACLE_LIVE_TEST_USER");
        string? password = Environment.GetEnvironmentVariable("ORACLE_LIVE_TEST_PASSWORD");
        int port = int.TryParse(
            Environment.GetEnvironmentVariable("ORACLE_LIVE_TEST_PORT"),
            out int parsedPort)
            ? parsedPort
            : 1521;
        bool required = string.Equals(
            Environment.GetEnvironmentVariable("ORACLE_LIVE_TEST_REQUIRED"),
            "true",
            StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(host)
            || string.IsNullOrWhiteSpace(database)
            || string.IsNullOrWhiteSpace(user)
            || string.IsNullOrWhiteSpace(password))
        {
            const string message =
                "Oracle live test not executed: set ORACLE_LIVE_TEST_HOST, ORACLE_LIVE_TEST_DATABASE, ORACLE_LIVE_TEST_USER and ORACLE_LIVE_TEST_PASSWORD.";
            if (required)
            {
                throw new InvalidOperationException(message);
            }

            Console.WriteLine(message);
            return null;
        }

        return new OracleLiveSettings(host, port, database, user, password);
    }

    /// <summary>
    /// Creates the Avalonia Oracle plugin service for the live settings. The
    /// current driver builds its EZCONNECT data source as
    /// <c>{Ip}:{Port}/{Database}</c> from the <c>Ip</c> option, so the port is
    /// carried inside <c>Ip</c> here (Phase 2 replaces this with a proper
    /// connect-string override).
    /// </summary>
    internal static OraclePlugin.Oracle CreateService(OracleLiveSettings settings)
        => new(new DbConnectionOptions(
            Username: settings.User,
            Password: settings.Password,
            Ip: $"{settings.Host}:{settings.Port}",
            Database: settings.Database));
}

/// <summary>Serializes all Oracle live classes: they share one database user,
/// one driver-host sidecar process and include session-kill/maintenance
/// operations that must not overlap with catalog loads in other classes.</summary>
[CollectionDefinition("OracleLive", DisableParallelization = true)]
public sealed class OracleLiveCollection;
