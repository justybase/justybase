using System.Reflection;
using JustyBase.PluginCommon.Models;
using OraclePlugin;
using OracleService = OraclePlugin.Oracle;

namespace JustyBase.Tests;

/// <summary>
/// Phase 5 designer-template shape checks. Live behavior (partition DDL from
/// metadata, tablespace listing, LOB row reading) is covered in
/// JustyBase.IntegrationTests (Category=OracleLive).
/// </summary>
public sealed class OraclePhase5Tests
{
    private static readonly DbConnectionOptions Options = new(Database: "sample");

    private static OracleService CreateService() => new(Options);

    [Fact]
    public void IndexPattern_OracleVariantsPresent()
    {
        string sql = CreateService().GetCreateIndexPatternText("db", "HR", "EMPLOYEES");

        Assert.Contains("CREATE INDEX", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE BITMAP INDEX", sql, StringComparison.Ordinal);
        Assert.Contains("UPPER(<column>)", sql, StringComparison.Ordinal);
        Assert.Contains("INVISIBLE", sql, StringComparison.Ordinal);
        Assert.Contains("LOCAL", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void PartitionPattern_RangeListHashFormsPresent()
    {
        string sql = CreateService().GetCreatePartitionPatternText("db", "HR", "EMPLOYEES");

        Assert.Contains("PARTITION BY RANGE", sql, StringComparison.Ordinal);
        Assert.Contains("VALUES LESS THAN", sql, StringComparison.Ordinal);
        Assert.Contains("PARTITION BY LIST", sql, StringComparison.Ordinal);
        Assert.Contains("PARTITION BY HASH", sql, StringComparison.Ordinal);
        Assert.Contains("ADD PARTITION", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ProcedurePattern_PackageSpecAndBodyPresent()
    {
        string sql = CreateService().GetCreateProcedurePatternText();

        Assert.Contains("CREATE OR REPLACE PACKAGE", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE OR REPLACE PACKAGE BODY", sql, StringComparison.Ordinal);
        Assert.Contains("FUNCTION <function_name>", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void TablesQuery_IncludesPackagesTypesAndPartitionRows()
    {
        string sql = InvokeSql(CreateService(), "GetSqlTablesAndOtherObjects", "db");

        Assert.Contains("'PACKAGE'", sql, StringComparison.Ordinal);
        Assert.Contains("'PACKAGE BODY'", sql, StringComparison.Ordinal);
        Assert.Contains("'TYPE'", sql, StringComparison.Ordinal);
        Assert.Contains("ALL_TAB_PARTITIONS", sql, StringComparison.Ordinal);
        Assert.Contains("ALL_TAB_SUBPARTITIONS", sql, StringComparison.Ordinal);
        Assert.Contains("'PARTITION'", sql, StringComparison.Ordinal);
        Assert.Contains("PARENT_NAME", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void SequencePattern_MentionsIdentityAlternative()
    {
        string sql = CreateService().GetCreateSequencePatternText();

        Assert.Contains("CREATE SEQUENCE", sql, StringComparison.Ordinal);
        Assert.Contains("GENERATED ALWAYS AS IDENTITY", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void RefreshMaterializedView_EscapesOwnerAndName()
    {
        string sql = CreateService().GetRefreshMaterializedViewText("db", "HR O'BRIEN", "MV'X");

        Assert.Equal("BEGIN DBMS_MVIEW.REFRESH('\"HR O''BRIEN\".\"MV''X\"'); END;", sql);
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
