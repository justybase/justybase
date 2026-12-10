using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Common;
using JustyBase.Common.Contracts;
using JustyBase.Services;
using JustyBase.ViewModels.Documents;
using JustyBase.Views.Documents;
using Moq;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The explain-plan document is a tree when the EXPLAIN text has structure and raw
/// monospace lines otherwise. A flat list (for example a normal result's first
/// column) must at least say that no plan structure was found.
/// </summary>
public sealed class ExplainPlanViewHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task FlatLines_ShowRawFallbackWithHint() => RunOnUi(() =>
    {
        ExplainPlanDocumentViewModel viewModel = CreateViewModel();
        SetPlan(viewModel, Enumerable.Range(1, 35).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToList());

        var view = new ExplainPlanView { DataContext = viewModel };
        var window = new Window { Width = 600, Height = 400, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.False(viewModel.HasTree);
        Assert.Contains("No plan structure detected", viewModel.SummaryText, StringComparison.Ordinal);
        Assert.Contains("35", viewModel.RawText, StringComparison.Ordinal);

        window.Close();
    });

    [Fact]
    public Task ArrowPlan_ShowsTreeWithoutRawHint() => RunOnUi(() =>
    {
        ExplainPlanDocumentViewModel viewModel = CreateViewModel();
        SetPlan(
            viewModel,
            [
                "Seq Scan on orders  (cost=0.00..35.50 rows=2550 width=4)",
                "  ->  Hash Join  (cost=13.10..53.20 rows=2550 width=12)",
                "        ->  Seq Scan on customers  (cost=0.00..13.10 rows=100 width=8)",
                "Planning Time: 0.412 ms",
            ]);

        var view = new ExplainPlanView { DataContext = viewModel };
        var window = new Window { Width = 600, Height = 400, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.True(viewModel.HasTree);
        Assert.Single(viewModel.Roots);
        Assert.Single(viewModel.Roots[0].Children);
        Assert.DoesNotContain("No plan structure detected", viewModel.SummaryText, StringComparison.Ordinal);
        Assert.Contains("Planning Time", viewModel.SummaryText, StringComparison.Ordinal);

        TreeView? tree = view.GetVisualDescendants().OfType<TreeView>().FirstOrDefault();
        Assert.NotNull(tree);
        Assert.True(tree!.IsVisible);

        window.Close();
    });

    private static ExplainPlanDocumentViewModel CreateViewModel()
    {
        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupProperty(x => x.Config, new AppOptions());
        return new ExplainPlanDocumentViewModel(
            appData.Object,
            Mock.Of<IMessageForUserTools>(),
            Mock.Of<IDocumentCloseDecisionService>(),
            Mock.Of<IActiveDocumentManager>());
    }

    private static void SetPlan(ExplainPlanDocumentViewModel viewModel, IReadOnlyList<string> lines)
        => viewModel.SetPlan(lines, "Document7_0");
}
