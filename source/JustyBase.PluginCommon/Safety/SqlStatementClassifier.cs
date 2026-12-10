namespace JustyBase.PluginCommon.Safety;

/// <summary>
/// Coarse execution class of one SQL statement, used by the connection safety
/// gate (read-only / production connections) and by the audit log. The order
/// matters: <see cref="SqlStatementClassifier.SeverityOf"/> ranks the classes so
/// a script can be summarized by its most dangerous statement.
/// </summary>
public enum SqlStatementClass
{
    /// <summary>Session/transaction control and other statements that neither read nor change data.</summary>
    Metadata,

    /// <summary>SELECT-like statements that only read data.</summary>
    Read,

    /// <summary>INSERT/UPDATE/DELETE/MERGE and other data-changing statements.</summary>
    Write,

    /// <summary>DROP/TRUNCATE and statements that irreversibly remove objects or data.</summary>
    Destructive,

    /// <summary>DDL and maintenance (CREATE/ALTER/GRANT/VACUUM/GROOM...) outside the destructive set.</summary>
    Admin,

    /// <summary>Irreversible administrative statements such as DROP DATABASE.</summary>
    AdminDestructive
}

/// <summary>The classification of a single statement.</summary>
/// <param name="Class">The execution class.</param>
/// <param name="Keyword">First keyword of the statement (upper-case), or an empty string for an empty/comment-only statement.</param>
/// <param name="HasWhereClause">True when a top-level WHERE word appears outside literals/comments/quoted identifiers.</param>
/// <param name="IsUpdateOrDeleteWithoutWhere">True for UPDATE/DELETE statements without a top-level WHERE clause.</param>
/// <param name="IsTransactionControl">True for BEGIN/COMMIT/ROLLBACK-style statements.</param>
/// <param name="IsEmpty">True when the statement holds no executable tokens (blank or comment-only).</param>
public sealed record SqlStatementClassification(
    SqlStatementClass Class,
    string Keyword,
    bool HasWhereClause,
    bool IsUpdateOrDeleteWithoutWhere,
    bool IsTransactionControl,
    bool IsEmpty);

/// <summary>
/// Dialect-independent lexical classifier for a single statement. Detection is
/// deliberately lexical (literals, comments and quoted identifiers are masked
/// out first, the same approach as the sibling risk analyzer) so a keyword
/// inside a string literal can neither create nor suppress a classification.
/// Unknown leading verbs classify as <see cref="SqlStatementClass.Admin"/> so a
/// read-only connection fails closed on statements it does not understand.
/// </summary>
public static class SqlStatementClassifier
{
    private readonly record struct Token(string Word, int Depth, int Index);

    public static SqlStatementClassification Classify(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return Empty();
        }

        string masked = MaskLiteralsAndComments(sql);
        List<Token> tokens = Tokenize(masked);
        if (tokens.Count == 0)
        {
            return Empty();
        }

        // Only a top-level WHERE scopes the statement itself. A WHERE inside a
        // subquery/CTE must not satisfy the mutation guard: UPDATE t SET c =
        // (SELECT ... WHERE ...) still touches every row.
        bool hasWhere = tokens.Any(token => token.Depth == 0 && token.Word == "WHERE");
        return ClassifyTokens(tokens, 0, masked, hasWhere);
    }

    public static IReadOnlyList<SqlStatementClassification> ClassifyScript(IEnumerable<string>? statements)
    {
        if (statements is null)
        {
            return [];
        }

        return statements.Select(Classify).ToArray();
    }

    /// <summary>Severity rank used to summarize a script by its most dangerous statement.</summary>
    public static int SeverityOf(SqlStatementClass statementClass) => statementClass switch
    {
        SqlStatementClass.Metadata => 0,
        SqlStatementClass.Read => 1,
        SqlStatementClass.Write => 2,
        SqlStatementClass.Destructive => 3,
        SqlStatementClass.Admin => 4,
        SqlStatementClass.AdminDestructive => 5,
        _ => 0
    };

    /// <summary>The most severe class in <paramref name="classifications"/> (Metadata for an empty script).</summary>
    public static SqlStatementClass MaxClass(IEnumerable<SqlStatementClassification> classifications)
    {
        ArgumentNullException.ThrowIfNull(classifications);
        SqlStatementClass max = SqlStatementClass.Metadata;
        foreach (SqlStatementClassification classification in classifications)
        {
            if (SeverityOf(classification.Class) > SeverityOf(max))
            {
                max = classification.Class;
            }
        }

        return max;
    }

    private static SqlStatementClassification Empty()
        => new(SqlStatementClass.Metadata, string.Empty, false, false, false, true);

    private static SqlStatementClassification Create(
        SqlStatementClass statementClass,
        string keyword,
        bool hasWhere,
        bool transactionControl = false)
    {
        // MERGE is scoped by its ON clause (it has no WHERE syntax), so it is a
        // normal Write that still needs the production confirmation but must not
        // be rejected by the WHERE guard.
        bool mutatingWithoutWhere = statementClass == SqlStatementClass.Write
            && keyword is "UPDATE" or "DELETE"
            && !hasWhere;
        return new(statementClass, keyword, hasWhere, mutatingWithoutWhere, transactionControl, false);
    }

    private static SqlStatementClassification ClassifyTokens(
        IReadOnlyList<Token> tokens,
        int start,
        string masked,
        bool hasWhere)
    {
        string first = tokens[start].Word;
        switch (first)
        {
            case "BEGIN":
            case "COMMIT":
            case "ROLLBACK":
            case "END":
            case "SAVEPOINT":
            case "RELEASE":
            case "START":
                return Create(SqlStatementClass.Metadata, first, hasWhere, transactionControl: true);

            case "SELECT":
            case "TABLE":
            case "VALUES":
                return Create(
                    IsSelectInto(tokens, start, masked) ? SqlStatementClass.Write : SqlStatementClass.Read,
                    first,
                    hasWhere);

            case "SHOW":
            case "DESCRIBE":
            case "DESC":
            case "DECLARE":
            case "USE":
            case "CONNECT":
            case "RESET":
                return Create(
                    first is "SHOW" or "DESCRIBE" or "DESC" ? SqlStatementClass.Read : SqlStatementClass.Metadata,
                    first,
                    hasWhere);

            case "WITH":
                {
                    // The main verb is the first verb at parenthesis depth 0; CTE
                    // bodies sit at depth >= 1, so their SELECTs never win.
                    for (int i = start + 1; i < tokens.Count; i++)
                    {
                        Token token = tokens[i];
                        if (token.Depth == 0 && token.Word is "SELECT" or "TABLE" or "VALUES" or "INSERT" or "UPDATE" or "DELETE" or "MERGE")
                        {
                            return ClassifyTokens(tokens, i, masked, hasWhere) with { Keyword = "WITH" };
                        }
                    }

                    return Create(SqlStatementClass.Read, first, hasWhere);
                }

            case "EXPLAIN":
                {
                    // EXPLAIN ANALYZE executes the statement, so classify by the
                    // explained verb; a bare EXPLAIN of a read stays a read.
                    for (int i = start + 1; i < tokens.Count; i++)
                    {
                        Token token = tokens[i];
                        if (token.Depth == 0 && IsVerb(token.Word))
                        {
                            return ClassifyTokens(tokens, i, masked, hasWhere) with { Keyword = "EXPLAIN" };
                        }
                    }

                    return Create(SqlStatementClass.Read, first, hasWhere);
                }

            case "INSERT":
            case "REPLACE":
            case "UPSERT":
            case "CALL":
            case "EXEC":
            case "EXECUTE":
            case "COPY":
                return Create(SqlStatementClass.Write, first, hasWhere);

            case "UPDATE":
            case "DELETE":
            case "MERGE":
                return Create(SqlStatementClass.Write, first, hasWhere);

            case "DROP":
                {
                    bool dropsCatalog = tokens.Count > start + 1
                        && tokens[start + 1].Word is "DATABASE" or "SCHEMA";
                    return Create(
                        dropsCatalog ? SqlStatementClass.AdminDestructive : SqlStatementClass.Destructive,
                        first,
                        hasWhere);
                }

            case "TRUNCATE":
                return Create(SqlStatementClass.Destructive, first, hasWhere);

            case "CREATE":
            case "ALTER":
            case "GRANT":
            case "REVOKE":
            case "GROOM":
            case "GENERATE":
            case "VACUUM":
            case "ANALYZE":
            case "ANALYSE":
            case "REINDEX":
            case "CLUSTER":
            case "REORGANIZE":
            case "ATTACH":
            case "DETACH":
            case "LOCK":
                return Create(SqlStatementClass.Admin, first, hasWhere);

            case "SET":
                {
                    bool changesIdentity = tokens.Any(token =>
                        token.Word is "ROLE" or "AUTHORIZATION");
                    return Create(
                        changesIdentity ? SqlStatementClass.Admin : SqlStatementClass.Metadata,
                        first,
                        hasWhere);
                }

            case "PRAGMA":
                return Create(
                    masked.Contains('=') ? SqlStatementClass.Write : SqlStatementClass.Metadata,
                    first,
                    hasWhere);

            default:
                return Create(SqlStatementClass.Admin, first, hasWhere);
        }
    }

    private static bool IsVerb(string word)
        => word is "SELECT" or "TABLE" or "VALUES" or "WITH" or "INSERT" or "UPDATE" or "DELETE" or "MERGE"
            or "CREATE" or "DROP" or "CALL" or "EXECUTE";

    private static bool IsSelectInto(IReadOnlyList<Token> tokens, int selectIndex, string masked)
    {
        // SELECT ... INTO <target> creates a table (or writes a file on some
        // engines); INTO @variable (T-SQL/PLpgSQL style) is not a table write.
        for (int i = selectIndex + 1; i < tokens.Count; i++)
        {
            Token token = tokens[i];
            if (token.Depth == 0 && token.Word == "FROM")
            {
                return false;
            }

            if (token.Depth == 0 && token.Word == "INTO")
            {
                // INTO @variable (T-SQL style) assigns a variable instead of
                // creating a table, so it stays a read.
                int after = token.Index + token.Word.Length;
                while (after < masked.Length && masked[after] == ' ')
                {
                    after++;
                }

                return after >= masked.Length || masked[after] != '@';
            }
        }

        return false;
    }

    private static List<Token> Tokenize(string masked)
    {
        var tokens = new List<Token>();
        int depth = 0;
        int i = 0;
        while (i < masked.Length)
        {
            char current = masked[i];
            if (current == '(')
            {
                depth++;
                i++;
                continue;
            }

            if (current == ')')
            {
                depth = Math.Max(0, depth - 1);
                i++;
                continue;
            }

            if (char.IsLetter(current) || current == '_')
            {
                int start = i;
                while (i < masked.Length && (char.IsLetterOrDigit(masked[i]) || masked[i] is '_' or '$'))
                {
                    i++;
                }

                tokens.Add(new Token(masked[start..i].ToUpperInvariant(), depth, start));
                continue;
            }

            i++;
        }

        return tokens;
    }

    /// <summary>
    /// Blanks out string literals, quoted identifiers, comments and PostgreSQL
    /// dollar-quoted bodies while preserving offsets, so token depths and
    /// keyword positions stay meaningful.
    /// </summary>
    private static string MaskLiteralsAndComments(string text)
    {
        var chars = text.ToCharArray();
        bool single = false;
        bool doubleQuoted = false;
        bool bracketQuoted = false;
        bool lineComment = false;
        bool blockComment = false;
        string? dollarTag = null;

        for (int i = 0; i < chars.Length; i++)
        {
            char current = chars[i];
            char next = i + 1 < chars.Length ? chars[i + 1] : '\0';

            if (dollarTag is not null)
            {
                if (current == '$' && MatchDollarTag(text, i, dollarTag))
                {
                    for (int k = i; k < i + dollarTag.Length; k++)
                    {
                        chars[k] = ' ';
                    }

                    i += dollarTag.Length - 1;
                    dollarTag = null;
                }
                else if (current is not '\r' and not '\n')
                {
                    chars[i] = ' ';
                }

                continue;
            }

            if (lineComment)
            {
                if (current is '\r' or '\n')
                {
                    lineComment = false;
                }
                else
                {
                    chars[i] = ' ';
                }

                continue;
            }

            if (blockComment)
            {
                if (current == '*' && next == '/')
                {
                    chars[i] = ' ';
                    chars[++i] = ' ';
                    blockComment = false;
                }
                else if (current is not '\r' and not '\n')
                {
                    chars[i] = ' ';
                }

                continue;
            }

            if (single)
            {
                chars[i] = current is '\r' or '\n' ? current : ' ';
                if (current == '\'' && next == '\'')
                {
                    chars[++i] = ' ';
                }
                else if (current == '\'')
                {
                    single = false;
                }

                continue;
            }

            if (doubleQuoted)
            {
                chars[i] = current is '\r' or '\n' ? current : ' ';
                if (current == '"')
                {
                    doubleQuoted = false;
                }

                continue;
            }

            if (bracketQuoted)
            {
                chars[i] = current is '\r' or '\n' ? current : ' ';
                if (current == ']')
                {
                    bracketQuoted = false;
                }

                continue;
            }

            if (current == '-' && next == '-')
            {
                chars[i] = ' ';
                chars[++i] = ' ';
                lineComment = true;
                continue;
            }

            if (current == '/' && next == '*')
            {
                chars[i] = ' ';
                chars[++i] = ' ';
                blockComment = true;
                continue;
            }

            if (current == '$')
            {
                string? tag = ReadDollarTag(text, i);
                if (tag is not null)
                {
                    for (int k = i; k < i + tag.Length; k++)
                    {
                        chars[k] = ' ';
                    }

                    i += tag.Length - 1;
                    dollarTag = tag;
                    continue;
                }
            }

            if (current == '\'')
            {
                chars[i] = ' ';
                single = true;
            }
            else if (current == '"')
            {
                chars[i] = ' ';
                doubleQuoted = true;
            }
            else if (current == '[')
            {
                chars[i] = ' ';
                bracketQuoted = true;
            }
        }

        return new string(chars);
    }

    private static bool MatchDollarTag(string text, int index, string tag)
        => index + tag.Length <= text.Length
           && string.CompareOrdinal(text, index, tag, 0, tag.Length) == 0;

    private static string? ReadDollarTag(string text, int index)
    {
        // $$...$$ or $tag$...$tag$ where tag follows identifier rules.
        int i = index + 1;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
        {
            i++;
        }

        if (i < text.Length && text[i] == '$')
        {
            return text[index..(i + 1)];
        }

        return null;
    }
}
