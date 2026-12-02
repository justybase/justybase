using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Model.Core;
using JustyBase.Common;
using JustyBase.Common.Contracts;
using JustyBase.Common.Models;
using JustyBase.Common.Services;
using JustyBase.Controls.ResultGrid;
using JustyBase.Editor;
using JustyBase.Models;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Models;
using JustyBase.Services;
using JustyBase.Services.Documents;
using JustyBase.Services.ResultGrid;
using JustyBase.ViewModels.Documents;
using JustyBase.ViewModels.Tools;
using JustyBase.Views.Documents;
using JustyBase.Views.Tools;
using Moq;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Double-clicking a result-grid column header inserts the column name into the active SQL
/// document and returns keyboard focus and the caret to the editor.
/// </summary>
public sealed class SqlResultsColumnHeaderInsertHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task HeaderDoubleClick_InsertsNameAndReturnsFocusToEditor() => RunOnUi(() =>
    {
        SqlDocumentViewModel document = CreateDocument("SELECT * FROM JUST_DATA..DIMDATE WHERE 1=1");

        var documentView = new SqlDocumentView(Mock.Of<IMessageForUserTools>(), ISimpleLogger.EmptyLogger)
        {
            DataContext = document
        };

        // Route the view model's insert command to the document under test, like the dock does.
        var documents = new Mock<IActiveDocumentManager>();
        documents
            .Setup(x => x.InsertTextAndFocusActiveDocument(It.IsAny<object>(), It.IsAny<bool>()))
            .Callback<object, bool>((data, rawMode) => document.InsertTextRequestAndFocus(data, rawMode));
        documents
            .Setup(x => x.InsertTextToActiveDocument(It.IsAny<object>(), It.IsAny<bool>()))
            .Callback<object, bool>((data, rawMode) => document.InsertTextRequest(data, rawMode));

        SqlResultsView resultsView = CreateResultsView(documents.Object, out var resultsVm);

        var panel = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        Grid.SetColumn(documentView, 0);
        Grid.SetColumn(resultsView, 1);
        panel.Children.Add(documentView);
        panel.Children.Add(resultsView);

        var window = new Window { Width = 1200, Height = 600, Content = panel };
        window.Show();
        window.Activate();
        Dispatcher.UIThread.RunJobs();

        resultsVm.IsResultVisible = true;
        resultsVm.GridVisible = true;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var grid = resultsView.FindControl<ResultGridControl>("ResultGrid")!;
        SqlCodeEditor editor = document.SqlEditor;
        editor.TextArea!.Focus();
        editor.CaretOffset = editor.Text.Length;
        Dispatcher.UIThread.RunJobs();
        Assert.True(editor.TextArea.IsFocused, "precondition: the editor owns keyboard focus");

        TreeDataGridColumnHeader header = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .First(item => item.ColumnIndex == 1);
        TextBlock label = header.GetVisualDescendants()
            .OfType<TextBlock>()
            .First(block => block.Classes.Contains("headerLabel"));
        Point center = label.TranslatePoint(
            new Point(label.Bounds.Width / 2, label.Bounds.Height / 2),
            window)!.Value;

        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.EndsWith("WHERE 1=1B", editor.Text);
        Assert.Equal(editor.Text.Length, editor.CaretOffset);
        Assert.True(editor.TextArea.IsFocused, "focus must return to the editor so typing continues there");

        window.Close();
    });

    private static SqlResultsView CreateResultsView(IActiveDocumentManager documents, out SqlResultsViewModel vm)
    {
        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupProperty(x => x.Config, new AppOptions());

        vm = new SqlResultsViewModel(
            Mock.Of<IFactory>(),
            Mock.Of<IAvaloniaSpecificHelpers>(),
            Mock.Of<IClipboardService>(),
            appData.Object,
            Mock.Of<IMessageForUserTools>(),
            ISimpleLogger.EmptyLogger,
            Mock.Of<IResultGridActionRoutingService>(),
            documents,
            new ResultGridClipboardService());

        var table = vm.CurrentResultsTable;
        table.Headers.Add("A");
        table.Headers.Add("B");
        table.TypeCodes = [TypeCode.String, TypeCode.Int32];
        table.Rows.Add(new TableRow { Fields = ["Name0", 0] });
        table.FilteredRows.AddRange(table.Rows);

        var services = new SqlResultsViewServices(
            Mock.Of<IResultGridSelectionService>(),
            Mock.Of<IResultGridStatsService>(),
            ISimpleLogger.EmptyLogger);

        return new SqlResultsView(services) { DataContext = vm };
    }

    private static SqlDocumentViewModel CreateDocument(string sqlText)
    {
        const string documentId = "doc-header-insert";

        OfflineTabData offlineTabData = new()
        {
            MyId = documentId,
            Title = documentId,
            SqlText = sqlText,
            SqlFilePath = null
        };

        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupProperty(x => x.Config, new AppOptions());
        appData.SetupGet(x => x.GetAllSnippets).Returns(new Dictionary<string, (string snippetType, string? Description, string? Text, string? Keyword)>());
        appData.SetupGet(x => x.FastReplaceDictionary).Returns(new Dictionary<string, string>());
        appData.SetupGet(x => x.TypoPatternList).Returns([]);
        appData.SetupProperty(x => x.VariablesDictionary, new Dictionary<string, string>());
        appData.SetupGet(x => x.CollapseFoldingOnStartup).Returns(false);
        appData.SetupGet(x => x.LoginDataDic).Returns(new Dictionary<string, LoginDataModel>());
        appData.Setup(x => x.GetDocumentsKeyValueCollection()).Returns(Array.Empty<KeyValuePair<string, OfflineTabData>>());
        appData.Setup(x => x.GetFormatterSql(It.IsAny<string>())).Returns<string>(text => text);
        appData.Setup(x => x.TryGetDocumentById(documentId, out offlineTabData)).Returns(true);

        var messageForUserTools = new Mock<IMessageForUserTools>();
        messageForUserTools
            .Setup(x => x.DispatcherActionInstance(It.IsAny<Action>()))
            .Callback<Action>(action => action());

        var logToolViewModel = new LogToolViewModel(
            Mock.Of<IFactory>(),
            Mock.Of<IClipboardService>(),
            messageForUserTools.Object);

        var executionServices = new Mock<ISqlDocumentExecutionServices>();
        executionServices.SetupGet(x => x.ConnectionManager).Returns(Mock.Of<ISqlConnectionManager>());
        executionServices.SetupGet(x => x.ExecutionStateService).Returns(Mock.Of<ISqlExecutionStateService>(x => x.ActiveTasksCount == 0));

        // The real invoker posts the focus work and the headless dispatcher pumps it.
        var interactions = new Mock<ISqlDocumentInteractionServices>();
        interactions.SetupAllProperties();
        interactions.Object.UiThreadInvoker = action => Dispatcher.UIThread.Post(action);

        return new SqlDocumentViewModel(
            Mock.Of<IFactory>(),
            appData.Object,
            new HistoryService(appData.Object),
            Mock.Of<ISqlCodeFormatterService>(),
            messageForUserTools.Object,
            ISimpleLogger.EmptyLogger,
            Mock.Of<ISqlVariableProcessor>(),
            logToolViewModel,
            Mock.Of<IDocumentCloseDecisionService>(),
            executionServices.Object,
            interactions.Object,
            Mock.Of<ISqlDocumentUiServices>(),
            Mock.Of<IActiveDocumentManager>(),
            Mock.Of<ISqlResultManager>())
        {
            Id = documentId,
            Title = documentId
        };
    }
}
