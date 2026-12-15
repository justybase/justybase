using System.Data.Common;
using System.Globalization;
using OraclePlugin;

namespace JustyBase.IntegrationTests;

/// <summary>
/// Optional live Oracle driver checks through the Avalonia Oracle plugin.
/// Requires <c>ORACLE_LIVE_TEST_*</c> (see <c>scripts/test-oracle-live.ps1</c>,
/// which provisions an ephemeral 23ai container in WSL). Category
/// <c>OracleLive</c> keeps these out of the default CI gate and out of the
/// Netezza <c>Category=Integration</c> filter. With
/// <c>ORACLE_LIVE_TEST_REQUIRED=true</c> missing configuration fails loudly.
/// </summary>
[Trait("Category", "OracleLive")]
[Collection("OracleLive")]
public sealed class OracleDriverLiveTests
{
    [Fact]
    public void Driver_CanConnectAndRunScalarQuery()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();

        object? result = ExecuteScalar(connection, "SELECT 1 FROM DUAL");

        Assert.Equal(1, Convert.ToInt32(result, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Driver_LiveVersionBanner_ExposesFeatureGates()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();

        string? banner = ExecuteScalar(connection, "SELECT BANNER FROM V$VERSION WHERE ROWNUM = 1") as string;
        OracleVersionInfo version = OracleVersionInfo.Parse(banner);

        Assert.True(version.IsAtLeast(19, 0), $"Unexpected live Oracle version banner: {banner}");

        // The 12.2+ catalog column the driver selects must exist whenever the
        // parsed version claims support; on the 23ai container this exercises
        // the supported branch, older databases take the NULL-alias branch.
        if (version.SupportsDefaultOnNull)
        {
            object? count = ExecuteScalar(
                connection,
                "SELECT COUNT(*) FROM ALL_TAB_COLUMNS WHERE DEFAULT_ON_NULL IS NULL");
            Assert.NotNull(count);
        }
    }

    [Fact]
    public void Driver_DisposableTable_RoundTrips()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        string table = $"JB_ORA_LV_{stamp}";

        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();
        try
        {
            Execute(connection, $"CREATE TABLE {table} (ID NUMBER(10) PRIMARY KEY, NAME VARCHAR2(64) NOT NULL)");
            Execute(connection, $"INSERT INTO {table} (ID, NAME) VALUES (1, 'Alice')");
            Execute(connection, $"INSERT INTO {table} (ID, NAME) VALUES (2, 'Bob')");

            object? count = ExecuteScalar(connection, $"SELECT COUNT(*) FROM {table}");
            object? name = ExecuteScalar(connection, $"SELECT NAME FROM {table} WHERE ID = 2");

            Assert.Equal(2, Convert.ToInt32(count, CultureInfo.InvariantCulture));
            Assert.Equal("Bob", name as string);
        }
        finally
        {
            try
            {
                Execute(connection, $"DROP TABLE {table} PURGE");
            }
            catch (DbException)
            {
                // Cleanup is best-effort; the unique name makes leftovers harmless.
            }
        }
    }

    [Fact]
    public void Driver_CacheMainDictionary_LoadsLiveCatalog()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        string table = $"JB_ORA_CAT_{stamp}";

        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();
        try
        {
            Execute(connection, $"CREATE TABLE {table} (ID NUMBER(10) PRIMARY KEY, NAME VARCHAR2(64))");

            // CacheMainDictionary is the catalog entry point: it resolves the
            // databases through the protected GetDatabases() (which also
            // captures the server version) and then loads objects/columns.
            // CacheAllObjects alone only reads source caches for databases
            // already present in _databaseSchemaTable.
            service.CacheMainDictionary();

            // The cache key is OracleConnection.DatabaseName (the CDB name,
            // e.g. FREE), not the connect service (the PDB, e.g. FREEPDB1 in
            // settings.Database) — the host interrogates the cache by the keys
            // GetDatabases() returns, and so does this test.
            List<string> databases = service.GetDatabases("").ToList();
            Assert.NotEmpty(databases);
            string database = databases[0];

            Assert.Contains(settings.User, service.GetSchemas(database, ""), StringComparer.OrdinalIgnoreCase);
            Assert.Contains(
                service.FindDbObject(database, settings.User, table, cleanNames: false),
                item => string.Equals(item.dbObject.Name, table, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try
            {
                Execute(connection, $"DROP TABLE {table} PURGE");
            }
            catch (DbException)
            {
                // Cleanup is best-effort; the unique name makes leftovers harmless.
            }
        }
    }

    private static void Execute(DbConnection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? ExecuteScalar(DbConnection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
