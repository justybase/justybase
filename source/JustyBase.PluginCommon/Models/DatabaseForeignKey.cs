namespace JustyBase.PluginCommon.Models;

/// <summary>
/// One foreign-key constraint: the referencing table/columns and the referenced
/// table/columns, in catalog ordinal order. Used by the schema diagram (ERD).
/// </summary>
public sealed record DatabaseForeignKey(
    string Name,
    string Table,
    IReadOnlyList<string> Columns,
    string ReferencedTable,
    IReadOnlyList<string> ReferencedColumns);
