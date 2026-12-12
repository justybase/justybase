using System.Reflection;
using JustyBase.PluginCommon.Models;
using OraclePlugin;
using OracleService = OraclePlugin.Oracle;

namespace JustyBase.Tests;

/// <summary>
/// Phase 1 catalog/DDL SQL shape checks for the Oracle driver. The queries are
/// exercised live in <c>JustyBase.IntegrationTests</c> (Category=OracleLive);
/// these tests pin the SQL text contracts without a database.
/// </summary>
public sealed class OraclePhase1SqlTests
{
    private static readonly DbConnectionOptions Options = new(Database: "sample");

    [Fact]
    public void TablesQuery_WhitelistsTypesCommentsAndStatus()
    {
        string sql = InvokeSql(CreateService(), "GetSqlTablesAndOtherObjects", "db");

        Assert.Contains("OBJECT_TYPE IN ('TABLE','VIEW','MATERIALIZED VIEW','PROCEDURE','FUNCTION','PACKAGE','PACKAGE BODY','TYPE','SEQUENCE','SYNONYM','TRIGGER','INDEX')", sql, StringComparison.Ordinal);
        Assert.Contains("ALL_TAB_COMMENTS", sql, StringComparison.Ordinal);
        Assert.Contains("C.COMMENTS AS DESC_", sql, StringComparison.Ordinal);
        Assert.Contains("O.STATUS", sql, StringComparison.Ordinal);
        Assert.Contains("NULL AS PARENT_NAME", sql, StringComparison.Ordinal);
        // MVIEW backing tables share the view name; they must not shadow it.
        Assert.Contains("MV.OBJECT_TYPE = 'MATERIALIZED VIEW'", sql, StringComparison.Ordinal);
        // Partitions/subpartitions join their parent table and keep it in the parent slot.
        Assert.Contains("ALL_TAB_PARTITIONS", sql, StringComparison.Ordinal);
        Assert.Contains("ALL_TAB_SUBPARTITIONS", sql, StringComparison.Ordinal);
        Assert.Contains("P.TABLE_NAME || '.' || P.PARTITION_NAME", sql, StringComparison.Ordinal);
        Assert.Contains("P.TABLE_NAME AS PARENT_NAME", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ColumnsQuery_UsesFullTypeExpressionCommentsAndDefaults()
    {
        var service = CreateService();
        SetVersion(service, "23.26.3.0.0");
        string sql = InvokeSql(service, "GetSqlOfColumns", "db");

        Assert.Contains("CHAR_LENGTH", sql, StringComparison.Ordinal);
        Assert.Contains("CHAR_USED", sql, StringComparison.Ordinal);
        Assert.Contains("DATA_PRECISION", sql, StringComparison.Ordinal);
        Assert.Contains("ALL_COL_COMMENTS", sql, StringComparison.Ordinal);
        Assert.Contains("CC.COMMENTS AS DESC_", sql, StringComparison.Ordinal);
        Assert.Contains("IDENTITY_COLUMN", sql, StringComparison.Ordinal);
        Assert.Contains("' IDENTITY'", sql, StringComparison.Ordinal);
        // DATA_DEFAULT is LONG: it must be selected plain, never in an expression.
        Assert.Contains("COL.DATA_DEFAULT AS COLDEFAULT", sql, StringComparison.Ordinal);
        Assert.Contains("OB.OBJECT_TYPE IN ('TABLE','VIEW','MATERIALIZED VIEW')", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ColumnsQuery_UnknownVersion_FallsBackToPlainDefault()
    {
        var service = CreateService();
        string sql = InvokeSql(service, "GetSqlOfColumns", "db");

        Assert.DoesNotContain("IDENTITY_COLUMN", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("DEFAULT_ON_NULL", sql, StringComparison.Ordinal);
        Assert.Contains("COL.DATA_DEFAULT AS COLDEFAULT", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ProceduresQuery_UsesGetDdlSourceAndArgumentSignatures()
    {
        string sql = InvokeSql(CreateService(), "GetProceduresSql", "db", "");

        Assert.Contains("OBJECT_TYPE IN ('PROCEDURE', 'FUNCTION')", sql, StringComparison.Ordinal);
        Assert.Contains("DBMS_METADATA.GET_DDL", sql, StringComparison.Ordinal);
        Assert.Contains("SESSION_USER", sql, StringComparison.Ordinal);
        Assert.Contains("ALL_ARGUMENTS", sql, StringComparison.Ordinal);
        Assert.Contains("ROUTINE_ARGUMENTS", sql, StringComparison.Ordinal);
        Assert.Contains("LISTAGG", sql, StringComparison.Ordinal);
        Assert.Contains("AUTHID", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("'fake'", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ViewsQuery_IncludesMaterializedViews()
    {
        string sql = InvokeSql(CreateService(), "GetViewsSql", "db", "");

        Assert.Contains("ALL_VIEWS", sql, StringComparison.Ordinal);
        Assert.Contains("ALL_MVIEWS", sql, StringComparison.Ordinal);
        Assert.Contains("MATERIALIZED VIEW", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateFrom_ProducesOracleValidCtas()
    {
        var service = CreateService();

        string sql = service.GetCreateFromCode("\"S\".\"T\"");

        Assert.Equal("CREATE TABLE ABC AS SELECT * FROM \"S\".\"T\";", sql);
        Assert.DoesNotContain("DISTRIBUTE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AS T1", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProcedureCall_ProducesAnonymousBlock()
    {
        var service = CreateService();

        Assert.Equal(
            "BEGIN \"s\".\"proc\"(p_id => 1); END;",
            service.GetCreateProcedureCall("db", "s", "proc(p_id => 1)"));
        Assert.Equal(
            "BEGIN \"s\".\"proc\"; END;",
            service.GetCreateProcedureCall("db", "s", "proc"));
    }

    private static OracleService CreateService() => new(Options);

    private static void SetVersion(OracleService service, string serverVersion)
    {
        FieldInfo? field = typeof(OracleService).GetField(
            "_version", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(service, OracleVersionInfo.Parse(serverVersion));
    }

    private static string InvokeSql(OracleService service, string methodName, params object[] arguments)
    {
        MethodInfo? method = null;
        for (Type? type = typeof(OracleService); type is not null && method is null; type = type.BaseType)
        {
            method = type.GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
        }

        Assert.NotNull(method);
        return (string?)method.Invoke(service, arguments) ?? "";
    }
}
