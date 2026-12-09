using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using JustyBase.GridEngine;
using JustyBase.GridEngine.Avalonia;

namespace JustyBase.HeadlessTests;

/// <summary>The schema tree and schema search headers must stay resizable like the result
/// headers: dragging a boundary narrows the column and gives the freed width to the star
/// column, and a double-click restores the declared width.</summary>
public sealed class TreeGridColumnResizeHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task HeaderBoundaryDrag_NarrowsColumn() => RunOnUi(() =>
    {
        TreeGrid tree = CreateTree();
        var window = new Window { Width = 420, Height = 300, Content = tree };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        double before = tree.ColumnWidth(1);
        double starBefore = tree.ColumnWidth(0);
        Assert.Equal(100, before);

        double edge = TreeGrid.ExpanderWidth + starBefore + before;
        Point start = tree.TranslatePoint(new Point(edge, TreeGrid.HeaderHeight / 2), window)!.Value;
        Point end = tree.TranslatePoint(new Point(edge - 30, TreeGrid.HeaderHeight / 2), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.InRange(tree.ColumnWidth(1), 28, before - 20);
        Assert.True(tree.ColumnWidth(0) > starBefore,
            $"the name column kept its {starBefore:0}px width instead of taking the freed space");

        window.Close();
    });

    [Fact]
    public Task ResetColumnWidth_RestoresTheDeclaredWidth() => RunOnUi(() =>
    {
        TreeGrid tree = CreateTree();
        var window = new Window { Width = 420, Height = 300, Content = tree };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        tree.ResetColumnWidth(1);
        Assert.Equal(100, tree.ColumnWidth(1));

        window.Close();
    });

    private static TreeGrid CreateTree() => new()
    {
        ShowHeader = true,
        Columns =
        [
            new TreeGridColumn { Header = "Name", Text = static node => node.Name },
            new TreeGridColumn { Header = "Parent", Width = 100, Text = static node => node.Parent },
            new TreeGridColumn { Header = "Schema", Width = 80, Text = static node => node.Schema },
        ],
        Nodes =
        [
            new TreeGridNode { Name = "BIRTHDATE", Parent = "DIMCUSTOMER", Schema = "ADMIN" },
        ],
    };
}
