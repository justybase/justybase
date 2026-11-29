using System.Collections.Generic;

namespace JustyBase.Common.Models;

/// <summary>
/// One object-type bucket in the schema search tree. Items keep the order produced by the
/// search (type, then name), so a group is just a contiguous slice of the result list.
/// </summary>
public sealed class SchemaSearchGroup(string type, IReadOnlyList<SchemaSearchItem> items)
{
    public string Type { get; } = type;

    public IReadOnlyList<SchemaSearchItem> Items { get; } = items;

    public string Header => $"{Type} ({Items.Count:N0})";
}
