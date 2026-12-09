using JustyBase.ViewModels.Documents;

namespace JustyBase.Tests;

/// <summary>
/// Double-clicking a result cell inserts these literals into SQL. Values must stay
/// culture-invariant, and non-numeric types must be quoted (a bare GUID/interval is a
/// syntax error in every supported engine).
/// </summary>
public sealed class SqlLiteralFormattingTests
{
    [Fact]
    public void Guid_is_quoted() =>
        Assert.Equal(
            "'c584a24c-4c49-4b1c-9a6c-2f8e5f7d1a2b'",
            SqlDocumentViewModel.FormatSqlLiteral(Guid.Parse("c584a24c-4c49-4b1c-9a6c-2f8e5f7d1a2b")));

    [Fact]
    public void TimeSpan_is_quoted() =>
        Assert.Equal("'01:02:03'", SqlDocumentViewModel.FormatSqlLiteral(new TimeSpan(1, 2, 3)));

    [Fact]
    public void Numbers_stay_unquoted_and_invariant() =>
        Assert.Equal("1234.5", SqlDocumentViewModel.FormatSqlLiteral(1234.5m));

    [Fact]
    public void Strings_double_embedded_quotes() =>
        Assert.Equal("'O''Brien'", SqlDocumentViewModel.FormatSqlLiteral("O'Brien"));

    [Fact]
    public void Null_and_DBNull_become_NULL()
    {
        Assert.Equal("NULL", SqlDocumentViewModel.FormatSqlLiteral(null));
        Assert.Equal("NULL", SqlDocumentViewModel.FormatSqlLiteral(DBNull.Value));
    }
}
