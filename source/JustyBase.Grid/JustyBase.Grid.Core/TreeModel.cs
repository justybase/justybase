namespace JustyBase.GridEngine;

/// <summary>One node of a tree a <c>TreeGrid</c> shows: its name, the values its columns read,
/// an icon key the host resolves, and its children. A node starts collapsed, as the schema tree
/// and schema search do.</summary>
public sealed class TreeGridNode
{
    public required string Name { get; set; }

    /// <summary>The second column the schema pane shows, such as "connection" or "table".</summary>
    public string Info { get; init; } = string.Empty;

    public string Parent { get; init; } = string.Empty;

    public string Schema { get; init; } = string.Empty;

    public string Comment { get; init; } = string.Empty;

    /// <summary>The host's key for the 16 px icon drawn before the name; empty for none.</summary>
    public string IconKey { get; init; } = string.Empty;

    /// <summary>Whether the row is a group header, drawn bold with its name across the columns,
    /// as schema search's object-type rows are.</summary>
    public bool Emphasized { get; init; }

    /// <summary>The host's own object for the row, such as the schema object it came from.</summary>
    public object? Tag { get; init; }

    private bool isExpanded;

    /// <summary>Whether the node's children are shown. A host that loads children lazily listens
    /// to <see cref="ExpandedChanged"/> instead of polling the tree.</summary>
    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (isExpanded == value)
            {
                return;
            }

            isExpanded = value;
            ExpandedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Raised after <see cref="IsExpanded"/> changed, by a click, a key or the host.</summary>
    public event EventHandler? ExpandedChanged;

    public List<TreeGridNode> Children { get; } = [];

    public bool HasChildren => Children.Count > 0;
}

/// <summary>One column of a <c>TreeGrid</c>: its header, its width and how a node's text is read.
/// A width of <see cref="double.NaN"/> takes the room left after the fixed columns.</summary>
public sealed class TreeGridColumn
{
    public required string Header { get; init; }

    public double Width { get; init; } = double.NaN;

    /// <summary>Right-aligns the cell text, and leaves the header at the column's left.</summary>
    public bool RightAligned { get; init; }

    /// <summary>The cell text's size; the schema pane's comment column uses 10 against 12 for names.</summary>
    public double FontSize { get; init; } = 12;

    /// <summary>The cell text's opacity; the comment column is drawn at 0.65.</summary>
    public double Opacity { get; init; } = 1;

    public required Func<TreeGridNode, string> Text { get; init; }
}

/// <summary>A node with the level it stands at in the flattened tree.</summary>
public readonly record struct TreeGridRow(TreeGridNode Node, int Level);

/// <summary>Flattens a tree into the rows a grid draws: a node, then its children only while it
/// is expanded.</summary>
public static class TreeGridRows
{
    public static List<TreeGridRow> Flatten(IEnumerable<TreeGridNode> roots)
    {
        var rows = new List<TreeGridRow>();
        foreach (TreeGridNode root in roots)
        {
            Visit(root, 0);
        }

        return rows;

        void Visit(TreeGridNode node, int level)
        {
            rows.Add(new TreeGridRow(node, level));
            if (!node.IsExpanded)
            {
                return;
            }

            foreach (TreeGridNode child in node.Children)
            {
                Visit(child, level + 1);
            }
        }
    }
}
