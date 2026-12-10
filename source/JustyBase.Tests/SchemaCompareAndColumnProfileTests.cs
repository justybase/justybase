using JustyBase.PluginCommon.Enums;
using JustyBase.Services.Schema;

namespace JustyBase.Tests;

public sealed class SchemaCompareAndColumnProfileTests
{
    [Fact]
    public void BuildScript_ClassifiesMissingExtraAndChanged()
    {
        var source = new[]
        {
            new SchemaComparedObject("A", "TABLE", "CREATE TABLE A (id INT);"),
            new SchemaComparedObject("B", "TABLE", "CREATE TABLE B (id INT, name TEXT);"),
            new SchemaComparedObject("C", "TABLE", "CREATE TABLE C (id INT);")
        };
        var target = new[]
        {
            new SchemaComparedObject("B", "TABLE", "CREATE TABLE B (id INT);"),
            new SchemaComparedObject("C", "TABLE", "CREATE TABLE C (id INT);"),
            new SchemaComparedObject("D", "TABLE", "CREATE TABLE D (id INT);")
        };
        var drops = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["TABLE:D"] = "DROP TABLE D;"
        };

        string script = SchemaCompareScriptBuilder.Build("src (DB.S)", "dst (DB.S)", source, target, drops);

        Assert.Contains("1 to create, 1 extra on target, 1 changed, 1 unchanged", script, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE A (id INT);", script, StringComparison.Ordinal);
        Assert.Contains("-- DROP TABLE D;", script, StringComparison.Ordinal);
        Assert.Contains("-- SOURCE DDL:", script, StringComparison.Ordinal);
        Assert.Contains("-- TARGET DDL:", script, StringComparison.Ordinal);
    }

    [Fact]
    public void DdlEquals_IgnoresLineEndingsAndTrailingSpaces()
    {
        Assert.True(SchemaCompareScriptBuilder.DdlEquals("CREATE TABLE A (id INT);  \r\n", "CREATE TABLE A (id INT);\n"));
        Assert.False(SchemaCompareScriptBuilder.DdlEquals("CREATE TABLE A (id INT);", "CREATE TABLE A (id BIGINT);"));

        // Comparison is ordinal: a case-only difference in a literal or an
        // identifier is a real difference, not formatting.
        Assert.False(SchemaCompareScriptBuilder.DdlEquals(
            "CREATE TABLE A (name VARCHAR(10) DEFAULT 'x');",
            "CREATE TABLE A (name VARCHAR(10) DEFAULT 'X');"));
    }

    [Fact]
    public void BuildProfileSql_AggregatesEveryColumn()
    {
        string sql = ColumnProfileService.BuildProfileSql("\"sch\".\"t\"", ["\"a\"", "\"b\""]);

        Assert.Contains("COUNT(*) AS \"__row_count\"", sql, StringComparison.Ordinal);
        Assert.Contains("COUNT(\"a\") AS \"__nn_0\"", sql, StringComparison.Ordinal);
        Assert.Contains("COUNT(DISTINCT \"b\") AS \"__dc_1\"", sql, StringComparison.Ordinal);
        Assert.Contains("MIN(\"a\") AS \"__min_0\"", sql, StringComparison.Ordinal);
        Assert.Contains("MAX(\"b\") AS \"__max_1\"", sql, StringComparison.Ordinal);
        Assert.EndsWith("FROM \"sch\".\"t\"", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildTopValuesSql_LimitVsFetchFirst()
    {
        string postgres = ColumnProfileService.BuildTopValuesSql("\"t\"", "\"c\"", DatabaseTypeEnum.PostgreSql);
        Assert.EndsWith("LIMIT 10", postgres, StringComparison.Ordinal);

        string oracle = ColumnProfileService.BuildTopValuesSql("\"t\"", "\"c\"", DatabaseTypeEnum.Oracle);
        Assert.EndsWith("FETCH FIRST 10 ROWS ONLY", oracle, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("integer", true)]
    [InlineData("character varying(50)", true)]
    [InlineData("jsonb", true)]
    [InlineData("json", false)]
    [InlineData("xml", false)]
    [InlineData("clob", false)]
    [InlineData("geometry", false)]
    [InlineData("", true)]
    public void IsProfileableType_SkipsTypesWithoutDistinctMinMax(string typeName, bool expected)
    {
        Assert.Equal(expected, ColumnProfileService.IsProfileableType(typeName));
    }

    [Fact]
    public void QualifyTable_QuotesSchemaAndTable()
    {
        static string Quote(string value) => $"\"{value}\"";

        Assert.Equal("\"sch\".\"t\"", ColumnProfileService.QualifyTable(Quote, "sch", "t"));
        Assert.Equal("\"t\"", ColumnProfileService.QualifyTable(Quote, "", "t"));
    }
}
