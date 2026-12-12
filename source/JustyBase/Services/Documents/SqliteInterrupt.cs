using System.Data.Common;
using System.Reflection;

namespace JustyBase.Services.Documents;

/// <summary>
/// Interrupts an in-flight SQLite statement. <see cref="DbCommand.Cancel"/> is a
/// no-op for Microsoft.Data.Sqlite (the override has an empty body), so the
/// editor's Abort button could never stop a running SQLite query — including
/// single-step aggregates that block inside one <c>sqlite3_step</c> and never
/// surface to any polling check. This helper reaches the connection handle
/// reflectively (<c>SqliteConnection._innerConnection.Handle</c>) and calls
/// <c>SQLitePCL.raw.sqlite3_interrupt</c>, which aborts the running statement
/// with <c>SQLITE_INTERRUPT</c> from any thread.
/// <para>
/// Everything is resolved lazily and cached; any failure (other providers,
/// trimmed/refactored driver internals in AOT publishes) degrades silently to
/// the previous behavior — the caller still invokes <see cref="DbCommand.Cancel"/>
/// for other providers.
/// </para>
/// </summary>
public static class SqliteInterrupt
{
    private static readonly object Gate = new();
    private static bool _resolved;
    private static FieldInfo? _innerConnectionField;
    private static PropertyInfo? _handleProperty;
    private static MethodInfo? _interruptMethod;

    /// <returns>
    /// True when the interrupt was issued for a SQLite connection; false for
    /// other providers or when the driver internals could not be resolved.
    /// </returns>
    public static bool TryInterrupt(DbConnection? connection)
    {
        if (connection is null || connection.GetType().FullName != "Microsoft.Data.Sqlite.SqliteConnection")
            return false;

        try
        {
            lock (Gate)
            {
                if (!_resolved)
                {
                    Resolve(connection.GetType());
                    _resolved = true;
                }
            }

            if (_innerConnectionField is null || _handleProperty is null || _interruptMethod is null)
                return false;

            object? inner = _innerConnectionField.GetValue(connection);
            object? handle = inner is null ? null : _handleProperty.GetValue(inner);
            if (handle is null)
                return false;

            _interruptMethod.Invoke(null, [handle]);
            return true;
        }
        catch (Exception)
        {
            // Best effort: abort must never throw into the abort path itself.
            return false;
        }
    }

    private static void Resolve(Type connectionType)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        _innerConnectionField = connectionType.GetField("_innerConnection", instance);
        if (_innerConnectionField is null)
            return;

        _handleProperty = _innerConnectionField.FieldType.GetProperty("Handle", instance);
        if (_handleProperty is null)
            return;

        var rawType = _handleProperty.PropertyType.Assembly.GetType("SQLitePCL.raw");
        _interruptMethod = rawType?.GetMethod("sqlite3_interrupt", BindingFlags.Public | BindingFlags.Static);
    }
}
