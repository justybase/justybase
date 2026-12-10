using JustyBase.PluginCommon.Safety;

namespace JustyBase.Tests;

public sealed class SqlStatementClassifierTests
{
    [Theory]
    [InlineData("SELECT * FROM t", SqlStatementClass.Read)]
    [InlineData("select a from t where a = 1", SqlStatementClass.Read)]
    [InlineData("WITH cte AS (SELECT 1) SELECT * FROM cte", SqlStatementClass.Read)]
    [InlineData("WITH cte AS (SELECT 1) DELETE FROM t USING cte", SqlStatementClass.Write)]
    [InlineData("INSERT INTO t VALUES (1)", SqlStatementClass.Write)]
    [InlineData("UPDATE t SET a = 1 WHERE id = 2", SqlStatementClass.Write)]
    [InlineData("DELETE FROM t WHERE id = 2", SqlStatementClass.Write)]
    [InlineData("MERGE INTO t USING s ON t.id = s.id WHEN MATCHED THEN UPDATE SET a = 1", SqlStatementClass.Write)]
    [InlineData("SELECT * INTO new_table FROM t", SqlStatementClass.Write)]
    [InlineData("EXPLAIN SELECT * FROM t", SqlStatementClass.Read)]
    [InlineData("EXPLAIN ANALYZE DELETE FROM t WHERE id = 1", SqlStatementClass.Write)]
    [InlineData("EXPLAIN ANALYZE EXECUTE p", SqlStatementClass.Write)]
    [InlineData("CREATE TABLE t (id INT)", SqlStatementClass.Admin)]
    [InlineData("ALTER TABLE t ADD COLUMN c INT", SqlStatementClass.Admin)]
    [InlineData("GRANT SELECT ON t TO PUBLIC", SqlStatementClass.Admin)]
    [InlineData("GROOM TABLE t", SqlStatementClass.Admin)]
    [InlineData("DROP TABLE t", SqlStatementClass.Destructive)]
    [InlineData("DROP VIEW v", SqlStatementClass.Destructive)]
    [InlineData("TRUNCATE TABLE t", SqlStatementClass.Destructive)]
    [InlineData("DROP DATABASE prod", SqlStatementClass.AdminDestructive)]
    [InlineData("DROP SCHEMA s", SqlStatementClass.AdminDestructive)]
    [InlineData("CALL some_procedure()", SqlStatementClass.Write)]
    [InlineData("SET search_path = public", SqlStatementClass.Metadata)]
    [InlineData("SET ROLE admin", SqlStatementClass.Admin)]
    [InlineData("BEGIN", SqlStatementClass.Metadata)]
    [InlineData("COMMIT", SqlStatementClass.Metadata)]
    [InlineData("-- only a comment", SqlStatementClass.Metadata)]
    [InlineData("", SqlStatementClass.Metadata)]
    public void Classify_MapsLeadingVerb(string sql, SqlStatementClass expected)
    {
        SqlStatementClassification result = SqlStatementClassifier.Classify(sql);

        Assert.Equal(expected, result.Class);
    }

    [Fact]
    public void Classify_LiteralsAndComments_DoNotCreateOrSuppressKeywords()
    {
        // 'DELETE ... WHERE' inside a literal must not become a statement, and
        // a WHERE inside a literal must not satisfy the WHERE requirement.
        SqlStatementClassification literal = SqlStatementClassifier.Classify("SELECT 'DELETE FROM t'");
        Assert.Equal(SqlStatementClass.Read, literal.Class);

        SqlStatementClassification update = SqlStatementClassifier.Classify("UPDATE t SET note = 'WHERE x'");
        Assert.Equal(SqlStatementClass.Write, update.Class);
        Assert.False(update.HasWhereClause);
        Assert.True(update.IsUpdateOrDeleteWithoutWhere);

        SqlStatementClassification commented = SqlStatementClassifier.Classify("-- DELETE FROM t\nSELECT 1");
        Assert.Equal(SqlStatementClass.Read, commented.Class);
    }

    [Fact]
    public void Classify_DollarQuotedBody_IsMasked()
    {
        var result = SqlStatementClassifier.Classify(
            "CREATE FUNCTION f() RETURNS void AS $$ BEGIN DELETE FROM t; END $$ LANGUAGE plpgsql");

        Assert.Equal(SqlStatementClass.Admin, result.Class);
        Assert.Equal("CREATE", result.Keyword);
    }

    [Fact]
    public void Classify_TransactionControl_IsFlagged()
    {
        SqlStatementClassification begin = SqlStatementClassifier.Classify("BEGIN TRANSACTION");
        Assert.True(begin.IsTransactionControl);
        Assert.Equal(SqlStatementClass.Metadata, begin.Class);
    }

    [Fact]
    public void Classify_Empty_IsFlagged()
    {
        SqlStatementClassification empty = SqlStatementClassifier.Classify("-- nothing here");
        Assert.True(empty.IsEmpty);
        Assert.Equal(string.Empty, empty.Keyword);
    }

    [Fact]
    public void Classify_WhereMustBeTopLevelForMutationGuard()
    {
        SqlStatementClassification subquery = SqlStatementClassifier.Classify(
            "UPDATE t SET c = (SELECT max(y) FROM u WHERE u.id = t.id)");
        Assert.True(subquery.IsUpdateOrDeleteWithoutWhere);
        Assert.False(subquery.HasWhereClause);

        SqlStatementClassification topLevel = SqlStatementClassifier.Classify(
            "UPDATE t SET c = 1 WHERE id = 2");
        Assert.False(topLevel.IsUpdateOrDeleteWithoutWhere);

        // MERGE is scoped by ON; it has no WHERE syntax and must not be rejected
        // by the WHERE guard (the production confirmation still applies).
        SqlStatementClassification merge = SqlStatementClassifier.Classify(
            "MERGE INTO t USING s ON t.id = s.id WHEN MATCHED THEN UPDATE SET a = 1");
        Assert.False(merge.IsUpdateOrDeleteWithoutWhere);
    }

    [Fact]
    public void MaxClass_PicksMostSevere()
    {
        var script = SqlStatementClassifier.ClassifyScript(
        [
            "SELECT 1",
            "UPDATE t SET a = 1 WHERE id = 1",
            "DROP TABLE t"
        ]);

        Assert.Equal(SqlStatementClass.Destructive, SqlStatementClassifier.MaxClass(script));
    }
}
