using System.Data.Common;
using JustyBase.Helpers.Shared;
using JustyBase.PluginCommon.Models;
using OraclePlugin;
using OracleService = OraclePlugin.Oracle;

namespace JustyBase.Tests;

/// <summary>
/// Phase 2 connection-builder, error-position and substitution-variable shape
/// checks. Live behavior is covered in JustyBase.IntegrationTests
/// (Category=OracleLive).
/// </summary>
public sealed class OraclePhase2Tests
{
    private static OracleService CreateService(OracleConnectionOptions? oracleOptions = null, string ip = "dbhost", string port = "1521", string database = "ORCLPDB1")
        => new(new DbConnectionOptions(
            Username: "scott",
            Password: "tiger",
            Port: port,
            Ip: ip,
            Database: database)
        {
            OracleOptions = oracleOptions,
        });

    private static DbConnectionStringBuilder BuildConnectionSettings(OracleConnectionOptions? oracleOptions = null, string ip = "dbhost", string port = "1521", string database = "ORCLPDB1")
        => new() { ConnectionString = CreateService(oracleOptions, ip, port, database).BuildConnectionString() };

    private static string BuildDataSource(OracleConnectionOptions? oracleOptions = null, string ip = "dbhost", string port = "1521", string database = "ORCLPDB1")
        => BuildConnectionSettings(oracleOptions, ip, port, database)["Data Source"]?.ToString() ?? string.Empty;

    [Fact]
    public void GetConnection_DefaultEzconnect_UsesHostPortAndService()
    {
        Assert.Equal("dbhost:1521/ORCLPDB1", BuildDataSource());
    }

    [Fact]
    public void GetConnection_HostAlreadyCarryingPort_IsNotDoubled()
    {
        Assert.Equal("dbhost:1522/ORCLPDB1", BuildDataSource(ip: "dbhost:1522"));
    }

    [Fact]
    public void GetConnection_SidMode_UsesColonForm()
    {
        Assert.Equal("dbhost:1521:ORCL", BuildDataSource(new OracleConnectionOptions { UseSid = true }, database: "ORCL"));
    }

    [Fact]
    public void GetConnection_ConnectStringOverride_WinsOverComposition()
    {
        Assert.Equal("otherhost:1522/OTHERSVC", BuildDataSource(new OracleConnectionOptions
        {
            ConnectStringOverride = "otherhost:1522/OTHERSVC",
        }));
    }

    [Fact]
    public void GetConnection_LegacyTnsPrefix_AppliesDirectoryPerConnection()
    {
        DbConnectionStringBuilder settings = BuildConnectionSettings(ip: @"Tns:C:\oracle\tns", database: "MYALIAS");

        Assert.Equal("MYALIAS", settings["Data Source"]?.ToString());
        Assert.Contains(@"C:\oracle\tns", settings.ConnectionString, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetConnection_LegacyTlsPrefix_UsesRemainderAsDataSource()
    {
        Assert.Equal("securehost:1522/SVC", BuildDataSource(ip: "TLS:securehost:1522/SVC"));
    }

    [Fact]
    public void GetConnection_TnsAdminAndRole_AreBuilderPropertiesNotGlobals()
    {
        DbConnectionStringBuilder settings = BuildConnectionSettings(new OracleConnectionOptions
        {
            TnsAdminDirectory = @"D:\tnsadmin",
            Role = "SYSDBA",
        });

        Assert.Contains(@"D:\tnsadmin", settings.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SYSDBA", settings.ConnectionString, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("BEGIN NULL; END;", true)]
    [InlineData("  -- note\n<<outer>> DECLARE x NUMBER; BEGIN NULL; END;", true)]
    [InlineData("/* multi\nline */ BEGIN NULL; END;", true)]
    [InlineData("SELECT 1 FROM DUAL", false)]
    [InlineData("BEGINNING OF THE END", false)]
    [InlineData("CREATE PROCEDURE p AS BEGIN NULL; END;", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsPlSqlBlock_ClassifiesAnonymousBlocks(string? sql, bool expected)
    {
        Assert.Equal(expected, OracleService.IsPlSqlBlock(sql));
    }

    [Fact]
    public void ParseOracleErrorPosition_MapsLineColumnToOffset()
    {
        const string sql = "CREATE PROCEDURE p AS\nBEGIN\n    RAISE x;\nEND;";
        const string message = "ORA-06550: line 2, column 3:\nPLS-00306: wrong number or types of arguments in call to 'X'";

        var (position, length) = OracleService.ParseOracleErrorPosition(message, sql);

        // Line 2 starts after "CREATE PROCEDURE p AS\n" (22 chars); column 3 -> offset 24, word "BEGIN" truncated to "GIN"? No: column 3 of "BEGIN" is 'G', word from there is "GIN".
        Assert.Equal(24, position);
        Assert.Equal("GIN", sql.Substring(position, length));
    }

    [Fact]
    public void ParseOracleErrorPosition_HandlesCrLf()
    {
        const string sql = "BEGIN\r\n    SELECT NOPE;\r\nEND;";

        var (position, length) = OracleService.ParseOracleErrorPosition("ORA-06550: line 2, column 12", sql);

        Assert.Equal(sql.IndexOf("NOPE", StringComparison.Ordinal), position);
        Assert.Equal(4, length);
    }

    [Theory]
    [InlineData("ORA-00942: table or view does not exist")]
    [InlineData("")]
    [InlineData(null)]
    public void ParseOracleErrorPosition_NoPosition_ReturnsMinusOne(string? message)
    {
        Assert.Equal((-1, -1), OracleService.ParseOracleErrorPosition(message, "SELECT * FROM t"));
    }

    [Fact]
    public void HandleExceptions_DelegatesToParser()
    {
        var service = CreateService();
        const string sql = "BEGIN\n  SELECT NOPE;\nEND;";

        var (position, length) = service.HandleExceptions(
            sql.AsSpan(),
            new Exception("ORA-06550: line 2, column 10"));

        Assert.Equal(sql.IndexOf("NOPE", StringComparison.Ordinal), position);
        Assert.Equal(4, length);
    }

    [Fact]
    public void CancelSessionSql_RejectsNonPositiveIdsBeforeConnecting()
    {
        var service = CreateService();

        Assert.Throws<ArgumentOutOfRangeException>(() => service.CancelSessionSql(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => service.CancelSessionSql(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => service.GetSessionSerial(-1));
    }

    [Fact]
    public void OracleSubstitutionVariables_ExtractedFromCleanSql()
    {
        List<string> variables = SqlDocumentViewModelHelper.GetOracleSubstitutionVariablesP1(
            "SELECT &name, &&Other, &1, &NAME FROM t WHERE note = '&notvar' AND x = a & b");

        Assert.Equal(["&NAME", "&&OTHER", "&1"], variables);
    }

    [Fact]
    public void OracleDefineAndServerOutputRegexes_MatchSqlPlusForms()
    {
        var define = SqlDocumentViewModelHelper.RxOracleDefine.Match("DEFINE my_var = 42");
        Assert.True(define.Success);
        Assert.Equal("my_var", define.Groups["sessionVar"].Value);
        Assert.Equal("42", define.Groups["sessionValue"].Value.Trim());

        var serverOutput = SqlDocumentViewModelHelper.RxOracleServerOutput.Match("SET SERVEROUTPUT ON");
        Assert.True(serverOutput.Success);
        Assert.Equal("ON", serverOutput.Groups["state"].Value);
    }
}
