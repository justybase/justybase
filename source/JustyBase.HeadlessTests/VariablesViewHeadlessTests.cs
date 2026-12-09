using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Model.Core;
using JustyBase.Common;
using JustyBase.Common.Contracts;
using JustyBase.Services;
using JustyBase.ViewModels.Tools;
using JustyBase.Views.Tools;
using Moq;

namespace JustyBase.HeadlessTests;

/// <summary>The variables tool is a dense editor list, not a form: each row stays around the
/// 22 px ListBoxItem height and the value box is a single 20 px line.</summary>
public sealed class VariablesViewHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task VariableRows_UseCompactMetrics() => RunOnUi(() =>
    {
        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupProperty(x => x.Config, new AppOptions());
        using var viewModel = new VariablesViewModel(
            Mock.Of<IFactory>(), appData.Object, Mock.Of<IActiveDocumentManager>());

        var view = new VariablesView { DataContext = viewModel };
        var window = new Window { Width = 320, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var list = view.FindControl<ListBox>("variablesList");
        Assert.NotNull(list);
        var row = Assert.IsType<ListBoxItem>(list!.ContainerFromIndex(0));
        Assert.InRange(row.Bounds.Height, 23, 25);

        TextBox valueBox = row.GetVisualDescendants().OfType<TextBox>().First();
        Assert.Equal(20, valueBox.Bounds.Height);

        window.Close();
    });
}
