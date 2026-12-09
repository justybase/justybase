namespace JustyBase.PluginCommon.Models;

/// <summary>
/// One foreign-key constraint: the referencing table/columns and the referenced
/// table/columns, in catalog ordinal order. Used by the schema diagram (ERD).
/// The referenced database/schema are optional: engines that cannot expose them
/// leave them null, which keeps the target local (the pre-existing behaviour).
/// </summary>
public sealed record DatabaseForeignKey(
    string Name,
    string Table,
    IReadOnlyList<string> Columns,
    string ReferencedTable,
    IReadOnlyList<string> ReferencedColumns,
    string? ReferencedDatabase = null,
    string? ReferencedSchema = null);
