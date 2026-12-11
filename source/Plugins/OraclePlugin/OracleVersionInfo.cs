namespace OraclePlugin;

/// <summary>
/// Numeric Oracle Database version parsed from the ODP.NET server version
/// string (for example <c>23.26.3.0.0</c>) or a <c>V$VERSION</c> banner.
/// Feature gates replace the previous lexicographic
/// <c>string.Compare(version, "12")</c> check, which silently depended on
/// two-digit major numbers comparing the way strings happen to compare.
/// </summary>
public readonly record struct OracleVersionInfo(int Major, int Minor)
{
    /// <summary>Unknown version. Every feature gate is false, so callers fall back to the conservative SQL shape.</summary>
    public static OracleVersionInfo Unknown => new(0, 0);

    /// <summary>
    /// <c>ALL_TAB_COLUMNS.DEFAULT_ON_NULL</c> exists from 12.2.0.1; older
    /// releases must select <c>NULL AS DEFAULT_ON_NULL</c> instead.
    /// </summary>
    public bool SupportsDefaultOnNull => IsAtLeast(12, 2);

    /// <summary><c>ALTER SYSTEM CANCEL SQL</c> is available from 18c.</summary>
    public bool SupportsAlterSystemCancelSql => IsAtLeast(18, 0);

    /// <summary>Native <c>BOOLEAN</c> columns are a 23ai feature.</summary>
    public bool SupportsBooleanColumns => IsAtLeast(23, 0);

    /// <summary><c>INTERSECT</c>/<c>EXCEPT</c> set operations are a 23ai feature.</summary>
    public bool SupportsIntersectExcept => IsAtLeast(23, 0);

    public bool IsAtLeast(int major, int minor = 0)
        => Major > major || (Major == major && Minor >= minor);

    /// <summary>
    /// Parses the first dotted-numeric sequence found in
    /// <paramref name="version"/> (<c>23.26.3.0.0</c>, <c>19.0.0.0.0</c>, or a
    /// banner such as <c>Oracle Database 23ai ... Release 23.0.0.0.0</c>).
    /// Returns <see cref="Unknown"/> when no numeric version is present.
    /// </summary>
    public static OracleVersionInfo Parse(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return Unknown;

        var index = 0;
        while (index < version.Length && !char.IsDigit(version[index]))
            index++;
        if (index >= version.Length)
            return Unknown;

        var major = ReadComponent(version, ref index);
        var minor = 0;
        if (index < version.Length && version[index] == '.'
            && index + 1 < version.Length && char.IsDigit(version[index + 1]))
        {
            index++; // consume '.'
            minor = ReadComponent(version, ref index);
        }

        return new OracleVersionInfo(major, minor);
    }

    private static int ReadComponent(string version, ref int index)
    {
        var value = 0;
        while (index < version.Length && char.IsDigit(version[index]))
        {
            value = (value * 10) + (version[index] - '0');
            index++;
        }

        return value;
    }

    public override string ToString() => $"{Major}.{Minor}";
}
