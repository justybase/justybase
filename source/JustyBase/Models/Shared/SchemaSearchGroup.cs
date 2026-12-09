using System.Collections.Generic;
using System.ComponentModel;

namespace JustyBase.Common.Models;

/// <summary>
/// One object-type bucket in the schema search tree. Items keep the order produced by the
/// search (type, then name), so a group is just a contiguous slice of the result list.
/// The group instance is reused across searches so the tree keeps its expanded state.
/// </summary>
public sealed class SchemaSearchGroup(string type, IReadOnlyList<SchemaSearchItem> items) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Type { get; } = type;

    public IReadOnlyList<SchemaSearchItem> Items { get; private set; } = items;

    public string Header => $"{Type} ({Items.Count:N0})";

    public void UpdateItems(IReadOnlyList<SchemaSearchItem> items)
    {
        Items = items;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Items)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Header)));
    }
}
