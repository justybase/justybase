using JustyBase.ViewModels.Documents;

namespace JustyBase.Tests;

public sealed class SqlDocumentIdentifierTests
{
    [Theory]
    [InlineData("SELECT * FROM EMPLOYEES", "EMPLOYEES")]
    [InlineData("SELECT * FROM SALES.ORDERS", "ORDERS")]
    [InlineData("SELECT * FROM sales.orders WHERE ord", "ord")]
    public void GetIdentifierAt_ReturnsWordAtCaret(string sql, string expected)
    {
        Assert.Equal(expected, SqlDocumentViewModel.GetIdentifierAt(sql, sql.Length)?.Name);
    }

    [Fact]
    public void GetIdentifierAt_WorksInsideTheWord()
    {
        const string sql = "SELECT * FROM EMPLOYEES";
        int offset = sql.IndexOf("PLOY", StringComparison.Ordinal);

        Assert.Equal("EMPLOYEES", SqlDocumentViewModel.GetIdentifierAt(sql, offset)?.Name);
    }

    [Fact]
    public void GetIdentifierAt_AfterDotReturnsNull()
    {
        const string sql = "SELECT * FROM SALES.";

        Assert.Null(SqlDocumentViewModel.GetIdentifierAt(sql, sql.Length));
    }

    [Theory]
    [InlineData("")]
    [InlineData("SELECT 1 ")]
    [InlineData("   ")]
    public void GetIdentifierAt_WhitespaceReturnsNull(string sql)
    {
        Assert.Null(SqlDocumentViewModel.GetIdentifierAt(sql, sql.Length));
    }

    [Fact]
    public void GetIdentifierAt_OutOfRangeOffsetIsClamped()
    {
        const string sql = "SELECT * FROM EMPLOYEES";

        Assert.Equal("EMPLOYEES", SqlDocumentViewModel.GetIdentifierAt(sql, 999)?.Name);
    }
}
