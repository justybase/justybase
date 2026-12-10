using System.Text.Json;
using JustyBase.Common.Contracts;
using JustyBase.NetezzaSqlParser.Dialects;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginCommon.Safety;
using JustyBase.Services.Audit;
using JustyBase.Services.Documents;
using Moq;

namespace JustyBase.Tests;

public sealed class SqlSafetyGateTests
{
    private static ConnectionSafetySettings Settings(
        ConnectionSafetyMode mode,
        bool requireWhere = false,
        string name = "main")
        => new(name, mode, ConnectionEnvironmentTag.Unspecified, requireWhere);

    private static SqlSafetyDecision Evaluate(ConnectionSafetySettings settings, params string[] sql)
        => SqlSafetyGate.Evaluate(settings, SqlStatementClassifier.ClassifyScript(sql));

    [Fact]
    public void ReadOnly_AllowsReadsAndTransactionControl()
    {
        SqlSafetyDecision decision = Evaluate(Settings(ConnectionSafetyMode.ReadOnly),
            "SELECT 1", "BEGIN", "WITH c AS (SELECT 1) SELECT * FROM c");

        Assert.Equal(SqlSafetyDecisionKind.Allowed, decision.Kind);
    }

    [Fact]
    public void ReadOnly_BlocksWritesAndAdmin()
    {
        Assert.Equal(SqlSafetyDecisionKind.Blocked,
            Evaluate(Settings(ConnectionSafetyMode.ReadOnly), "UPDATE t SET a = 1 WHERE id = 1").Kind);
        Assert.Equal(SqlSafetyDecisionKind.Blocked,
            Evaluate(Settings(ConnectionSafetyMode.ReadOnly), "SELECT 1", "CREATE TABLE t (id INT)").Kind);
        Assert.Equal(SqlSafetyDecisionKind.Blocked,
            Evaluate(Settings(ConnectionSafetyMode.ReadOnly), "DROP TABLE t").Kind);
    }

    [Fact]
    public void Production_RequiresConfirmationForMutationsOnly()
    {
        Assert.Equal(SqlSafetyDecisionKind.Allowed,
            Evaluate(Settings(ConnectionSafetyMode.Production), "SELECT 1").Kind);
        Assert.Equal(SqlSafetyDecisionKind.ConfirmationRequired,
            Evaluate(Settings(ConnectionSafetyMode.Production), "INSERT INTO t VALUES (1)").Kind);
    }

    [Fact]
    public void RequireWhere_BlocksUpdateDeleteWithoutWhere_EvenOnProduction()
    {
        SqlSafetyDecision decision = Evaluate(
            Settings(ConnectionSafetyMode.Production, requireWhere: true),
            "DELETE FROM t");

        Assert.Equal(SqlSafetyDecisionKind.Blocked, decision.Kind);
        Assert.Contains("WHERE", decision.Message, StringComparison.Ordinal);

        SqlSafetyDecision withWhere = Evaluate(
            Settings(ConnectionSafetyMode.Production, requireWhere: true),
            "DELETE FROM t WHERE id = 1");
        Assert.Equal(SqlSafetyDecisionKind.ConfirmationRequired, withWhere.Kind);
    }

    [Fact]
    public void Normal_AllowsEverything()
    {
        Assert.Equal(SqlSafetyDecisionKind.Allowed,
            Evaluate(Settings(ConnectionSafetyMode.Normal), "DROP TABLE t").Kind);
    }

    [Fact]
    public void FromLoginData_ProductionDefaultsRequireWhere()
    {
        var login = new LoginDataModel
        {
            ConnectionName = "MAIN",
            Driver = "NetezzaSQL",
            SafetyMode = ConnectionSafetyMode.Production,
            RequireWhereForMutations = null
        };

        Assert.True(login.RequireWhereForMutationsEffective);
        Assert.True(SqlSafetyGate.FromLoginData(login).RequireWhereForMutations);

        login.RequireWhereForMutations = false;
        Assert.False(login.RequireWhereForMutationsEffective);
    }

    [Fact]
    public void ClassifyStatements_IgnoresControlCommandsAndUnwrapsExports()
    {
        Assert.Empty(SqlSafetyGate.ClassifyStatements("@sleep: 500", SqlDialect.Netezza));
        Assert.Empty(SqlSafetyGate.ClassifyStatements("@change_connection: PROD", SqlDialect.Netezza));
        Assert.Empty(SqlSafetyGate.ClassifyStatements("declare &x = 42", SqlDialect.Netezza));

        SqlStatementClassification export = Assert.Single(
            SqlSafetyGate.ClassifyStatements("@expCsv: SELECT * FROM t -> out.csv", SqlDialect.Netezza));
        Assert.Equal(SqlStatementClass.Read, export.Class);

        SqlStatementClassification legacyExport = Assert.Single(
            SqlSafetyGate.ClassifyStatements("___expCsv: SELECT * FROM t -> out.csv", SqlDialect.Netezza));
        Assert.Equal(SqlStatementClass.Read, legacyExport.Class);

        // A control command line followed by SQL on another line (no semicolon
        // between them) must not turn the item into an unknown Admin statement.
        SqlStatementClassification afterSleep = Assert.Single(
            SqlSafetyGate.ClassifyStatements("@sleep: 500\nSELECT * FROM t", SqlDialect.Netezza));
        Assert.Equal(SqlStatementClass.Read, afterSleep.Class);

        Assert.Equal(
            SqlSafetyDecisionKind.Allowed,
            SqlSafetyGate.Evaluate(
                Settings(ConnectionSafetyMode.ReadOnly),
                SqlSafetyGate.ClassifyStatements("@expCsv: SELECT * FROM t -> out.csv", SqlDialect.Netezza)).Kind);
    }

    [Fact]
    public void ClassifyStatements_SplitsBatchesSoLeadingReadCannotHideWrites()
    {
        var classifications = SqlSafetyGate.ClassifyStatements("SELECT 1; DROP TABLE t", SqlDialect.Netezza);

        Assert.Equal(2, classifications.Count);
        Assert.Equal(
            SqlSafetyDecisionKind.Blocked,
            SqlSafetyGate.Evaluate(Settings(ConnectionSafetyMode.ReadOnly), classifications).Kind);
        Assert.Equal(
            SqlSafetyDecisionKind.ConfirmationRequired,
            SqlSafetyGate.Evaluate(Settings(ConnectionSafetyMode.Production), classifications).Kind);
    }

    [Fact]
    public void RequireWhere_SubqueryWhereDoesNotSatisfyGuard()
    {
        SqlSafetyDecision decision = Evaluate(
            Settings(ConnectionSafetyMode.Production, requireWhere: true),
            "UPDATE t SET c = (SELECT max(y) FROM u WHERE u.id = t.id)");

        Assert.Equal(SqlSafetyDecisionKind.Blocked, decision.Kind);
    }

    [Fact]
    public void RequireWhere_MergeUsesOnClauseAndIsNotBlocked()
    {
        SqlSafetyDecision decision = Evaluate(
            Settings(ConnectionSafetyMode.Production, requireWhere: true),
            "MERGE INTO t USING s ON t.id = s.id WHEN MATCHED THEN UPDATE SET a = 1");

        Assert.Equal(SqlSafetyDecisionKind.ConfirmationRequired, decision.Kind);
    }

    [Fact]
    public void Resolve_UnknownConnection_IsNormal()
    {
        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupGet(x => x.LoginDataDic).Returns(new Dictionary<string, LoginDataModel>());

        ConnectionSafetySettings resolved = SqlSafetyGate.Resolve(appData.Object, "missing");

        Assert.Equal(ConnectionSafetyMode.Normal, resolved.Mode);
    }

    [Theory]
    [InlineData(ConnectionSafetyMode.Normal, ConnectionEnvironmentTag.Unspecified, null)]
    [InlineData(ConnectionSafetyMode.Production, ConnectionEnvironmentTag.Unspecified, "PRODUCTION")]
    [InlineData(ConnectionSafetyMode.Production, ConnectionEnvironmentTag.Prod, "PRODUCTION")]
    [InlineData(ConnectionSafetyMode.ReadOnly, ConnectionEnvironmentTag.Unspecified, "READ-ONLY")]
    [InlineData(ConnectionSafetyMode.Normal, ConnectionEnvironmentTag.Dev, "DEV")]
    [InlineData(ConnectionSafetyMode.ReadOnly, ConnectionEnvironmentTag.Prod, "PROD · READ-ONLY")]
    public void BuildBadgeText_CombinesModeAndEnvironment(
        ConnectionSafetyMode mode,
        ConnectionEnvironmentTag tag,
        string? expected)
    {
        Assert.Equal(expected, SqlSafetyGate.BuildBadgeText(mode, tag));
    }

    [Fact]
    public void GetReadOnlySessionSql_OnlyForPostgresAndSqlite()
    {
        Assert.NotNull(SqlSafetyGate.GetReadOnlySessionSql(DatabaseTypeEnum.PostgreSql));
        Assert.NotNull(SqlSafetyGate.GetReadOnlySessionSql(DatabaseTypeEnum.Sqlite));
        Assert.Null(SqlSafetyGate.GetReadOnlySessionSql(DatabaseTypeEnum.NetezzaSQL));
        Assert.Null(SqlSafetyGate.GetReadOnlySessionSql(DatabaseTypeEnum.MySql));
    }

    [Fact]
    public void LoginDataSafetyFields_RoundTripThroughCredentialsJson()
    {
        var file = new CredentialsFile
        {
            Connections =
            [
                new LoginDataModel
                {
                    ConnectionName = "MAIN",
                    Driver = "NetezzaSQL",
                    SafetyMode = ConnectionSafetyMode.Production,
                    EnvironmentTag = ConnectionEnvironmentTag.Prod,
                    RequireWhereForMutations = true
                }
            ]
        };

        string json = JsonSerializer.Serialize(file, MyJsonContextLoginDataModelList.Default.CredentialsFile);
        CredentialsFile? restored = JsonSerializer.Deserialize(json, MyJsonContextLoginDataModelList.Default.CredentialsFile);

        Assert.NotNull(restored);
        LoginDataModel restoredConnection = Assert.Single(restored.Connections);
        Assert.Equal(ConnectionSafetyMode.Production, restoredConnection.SafetyMode);
        Assert.Equal(ConnectionEnvironmentTag.Prod, restoredConnection.EnvironmentTag);
        Assert.True(restoredConnection.RequireWhereForMutations);
    }
}

public sealed class SqliteAuditServiceTests : IDisposable
{
    private readonly string _directory;
    private readonly SqliteAuditService _service;

    public SqliteAuditServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "justybase-audit-tests-" + Guid.NewGuid().ToString("N"));
        _service = new SqliteAuditService(Path.Combine(_directory, "audit.db"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Temp cleanup is best-effort.
        }
    }

    private AuditEventDraft Draft(string sql, string outcome = AuditOutcomes.Success, string? correlation = null)
        => new(AuditActors.User, "MAIN", "DB", "NetezzaSQL", SqlStatementClassifier.Classify(sql).Class, sql,
            DurationMs: 42, Outcome: outcome, RowsAffected: 3, ErrorMessage: "Password=secret123 boom", CorrelationId: correlation);

    [Fact]
    public void RecordAndQuery_StoresFingerprintNotSql_AndRedactsError()
    {
        _service.Record(Draft("SELECT * FROM t WHERE note = 'Password=secret123'", correlation: "corr-1"));

        AuditEventRecord row = Assert.Single(_service.Query(new AuditQueryFilter()));
        Assert.Equal(SqlStatementClass.Read.ToString(), row.StatementClass);
        Assert.Equal(16, row.Fingerprint.Length);
        Assert.Equal(SqliteAuditService.ComputeFingerprint("SELECT * FROM t WHERE note = 'Password=secret123'"), row.Fingerprint);
        Assert.DoesNotContain("secret123", row.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal("corr-1", row.CorrelationId);
        Assert.Equal(3, row.RowsAffected);
        Assert.Equal(42, row.DurationMs);
    }

    [Fact]
    public void Query_FiltersByCorrelationAndText()
    {
        _service.Record(Draft("SELECT 1", correlation: "corr-a"));
        _service.Record(Draft("DELETE FROM t WHERE id = 1", AuditOutcomes.Blocked, "corr-b"));

        Assert.Single(_service.Query(new AuditQueryFilter(CorrelationId: "corr-a")));
        Assert.Single(_service.Query(new AuditQueryFilter(SearchText: "Blocked")));
        Assert.Equal(2, _service.Query(new AuditQueryFilter()).Count);
    }

    [Fact]
    public void Fingerprint_IsStableAndWhitespaceInsensitive()
    {
        Assert.Equal(
            SqliteAuditService.ComputeFingerprint("SELECT  *\n FROM t"),
            SqliteAuditService.ComputeFingerprint(" SELECT * FROM t "));
        Assert.NotEqual(
            SqliteAuditService.ComputeFingerprint("SELECT 1"),
            SqliteAuditService.ComputeFingerprint("SELECT 2"));
        Assert.Equal(string.Empty, SqliteAuditService.ComputeFingerprint(null));
    }

    [Fact]
    public void PurgeOlderThan_RemovesOldEvents()
    {
        _service.Record(Draft("SELECT 1"));

        Assert.Equal(1, _service.PurgeOlderThan(TimeSpan.FromDays(-1)));
        Assert.Empty(_service.Query(new AuditQueryFilter()));
    }
}
