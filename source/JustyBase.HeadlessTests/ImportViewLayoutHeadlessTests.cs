using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Common.Contracts;
using JustyBase.Common.Models;
using JustyBase.GridEngine.Avalonia;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.Services;
using JustyBase.Services.Documents;
using JustyBase.ViewModels.Documents;
using JustyBase.Views.Documents;
using Moq;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The import columns panel uses the same tight rhythm as the preview data grid:
/// no padded ListBoxItem chrome, 24 px rows and a gap under the PREVIEW panel header.
/// </summary>
public sealed class ImportViewLayoutHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task ColumnsPanel_MatchesPreviewGridDensity() => RunOnUi(() =>
    {
        var appData = HeadlessProductHost.CreateAppData("IMPORT_LAYOUT_CONNECTION");
        var vm = new ImportViewModel(
            Mock.Of<IAvaloniaSpecificHelpers>(),
            appData.Object,
            Mock.Of<IMessageForUserTools>(),
            Mock.Of<IDocumentCloseDecisionService>(),
            Mock.Of<IActiveDocumentManager>(),
            Mock.Of<IDatabaseServiceResolver>(),
            Mock.Of<IClipboardService>())
        {
            IsSourceEmpty = false,
        };

        string[] names = ["A", "B", "C"];
        DbTypeWithSize[] target = names.Select(_ => new DbTypeWithSize(DbSimpleType.Integer)).ToArray();
        for (int i = 0; i < names.Length; i++)
        {
            vm.ColumnsInGrid.Add(new ColumnInGrid(names[i], "BIGINT", target, i));
        }

        var view = new ImportView { DataContext = vm };
        vm.ActionFromView?.Invoke(names);
        var window = new Window { Width = 1400, Height = 800, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Grid columnRow = view.GetVisualDescendants().OfType<Grid>()
            .First(grid => grid.Classes.Contains("import-column-row"));
        Assert.Equal(24, columnRow.Height);

        // A ListBox would add Fluent's padded item containers and make 31 columns unreadable.
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<ListBox>(),
            listBox => Equals(listBox.ItemsSource, vm.ColumnsInGrid));

        var preview = view.FindControl<CellGrid>("previewGrid")!;
        Assert.True(preview.Margin.Top >= 6, $"preview margin: {preview.Margin}");

        // Even a long progress message must be truncated instead of covering the PREVIEW label.
        vm.DetectionStatus = new string('X', 300);
        Dispatcher.UIThread.RunJobs();
        TextBlock status = view.GetVisualDescendants().OfType<TextBlock>()
            .First(textBlock => double.IsFinite(textBlock.MaxWidth) && textBlock.Text == vm.DetectionStatus);
        Assert.Equal(TextTrimming.CharacterEllipsis, status.TextTrimming);
        window.Close();
    });
}
