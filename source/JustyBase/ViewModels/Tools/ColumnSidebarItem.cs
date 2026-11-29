using CommunityToolkit.Mvvm.ComponentModel;

namespace JustyBase.ViewModels.Tools;

/// <summary>
/// One row in the result column sidebar. Mirrors the VS Code result-column panel:
/// a type badge, the header name (click to scroll the grid) and a visibility toggle.
/// </summary>
public sealed partial class ColumnSidebarItem : ObservableObject
{
    public ColumnSidebarItem(int index, string name, string badge, string typeClass, bool isVisible)
    {
        Index = index;
        Name = name;
        Badge = badge;
        TypeClass = typeClass;
        _isVisible = isVisible;
    }

    public int Index { get; }

    public string Name { get; }

    public string Badge { get; }

    public string TypeClass { get; }

    [ObservableProperty]
    private bool _isVisible;

    public override string ToString() => Name;
}
