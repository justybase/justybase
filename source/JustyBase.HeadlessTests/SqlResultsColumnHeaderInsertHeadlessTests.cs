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
using JustyBase.GridEngine.Avalonia;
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

        Point center = HeaderCenter(grid, window, 1);
        int doubleTaps = 0;
        grid.ColumnHeaderDoubleTapped += (_, _) => doubleTaps++;

        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        center = HeaderCenter(grid, window, 1);
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, grid.SortColumnIndex);
        Assert.Equal(1, doubleTaps);
        Assert.EndsWith("WHERE 1=1B", editor.Text);
        Assert.Equal(editor.Text.Length, editor.CaretOffset);
        Assert.True(editor.TextArea.IsFocused, "focus must return to the editor so typing continues there");

        window.Close();
    });

    [Fact]
    public Task CellDoubleClick_InsertsSqlLiteralAndReturnsFocusToEditor() => RunOnUi(() =>
    {
        SqlDocumentViewModel document = CreateDocument("SELECT * FROM T WHERE 1=1 AND ");

        var documentView = new SqlDocumentView(Mock.Of<IMessageForUserTools>(), ISimpleLogger.EmptyLogger)
        {
            DataContext = document
        };

        var documents = new Mock<IActiveDocumentManager>();
        documents
            .Setup(x => x.InsertTextAndFocusActiveDocument(It.IsAny<object>(), It.IsAny<bool>()))
            .Callback<object, bool>((data, rawMode) => document.InsertTextRequestAndFocus(data, rawMode));

        // Text with a quote, a number with group separators when formatted as N0, and NULL.
        SqlResultsView resultsView = CreateResultsView(documents.Object, out var resultsVm, table =>
        {
            table.TypeCodes = [TypeCode.String, TypeCode.Decimal, TypeCode.Int32];
            table.Headers[0] = "NAME";
            table.Headers[1] = "AMOUNT";
            table.Headers.Add("ID");
            table.Rows.Add(new TableRow { Fields = ["O'Brien", 1234567.5m, DBNull.Value] });
        });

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

        // 1) Text cell: quoted, embedded quote doubled.
        DoubleClickCell(grid, window, row: 0, column: 0);
        Assert.EndsWith("AND 'O''Brien'", editor.Text);
        Assert.True(editor.TextArea.IsFocused, "focus must return to the editor after a cell insert");

        // 2) Decimal cell: invariant, no group separators and no culture decimal comma.
        editor.CaretOffset = editor.Text.Length;
        DoubleClickCell(grid, window, row: 0, column: 1);
        Assert.EndsWith("'O''Brien'1234567.5", editor.Text);
        Assert.DoesNotContain("1 234", editor.Text);
        Assert.DoesNotContain("1234567,5", editor.Text);

        // 3) NULL cell.
        editor.CaretOffset = editor.Text.Length;
        DoubleClickCell(grid, window, row: 0, column: 2);
        Assert.EndsWith("1234567.5NULL", editor.Text);
        Assert.True(editor.TextArea.IsFocused, "focus must return to the editor after a cell insert");

        window.Close();
    });

    private static void DoubleClickCell(ResultGridControl grid, Window window, int row, int column)
    {
        Point center = CellCenter(grid, window, row, column);

        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
    }

    private static double HeaderCenterX(ResultGridControl grid, int column)
    {
        var cell = Assert.IsType<CellGrid>(grid.Content);
        double x = cell.GutterWidth;
        int position = cell.DisplayPositionOf(column);
        for (int previous = 0; previous < position; previous++)
        {
            x += cell.ColumnWidth(cell.TableColumnAt(previous));
        }

        return x + (cell.ColumnWidth(column) / 2);
    }

    private static Point HeaderCenter(ResultGridControl grid, Window window, int column)
    {
        var cell = Assert.IsType<CellGrid>(grid.Content);
        return grid.TranslatePoint(
            new Point(HeaderCenterX(grid, column), cell.GroupingAreaHeight + 12),
            window)!.Value;
    }

    private static Point CellCenter(ResultGridControl grid, Window window, int row, int column)
    {
        var cell = Assert.IsType<CellGrid>(grid.Content);
        double x = cell.GutterWidth;
        for (int previous = 0; previous < column; previous++)
        {
            x += cell.ColumnWidth(previous);
        }

        x += cell.ColumnWidth(column) / 2;
        double y = cell.GroupingAreaHeight + 24 + (row * 23) + 11.5;
        return grid.TranslatePoint(new Point(x, y), window)!.Value;
    }

    [Fact]
    public Task HeaderDrag_UpwardGroups() => RunOnUi(() =>
    {
        SqlResultsView resultsView = CreateResultsView(Mock.Of<IActiveDocumentManager>(), out var resultsVm, table =>
        {
            table.Headers[0] = "STATUS";
            table.Headers[1] = "NAME";
            table.Rows.Add(new TableRow { Fields = ["active", "x"] });
        });

        var window = new Window { Width = 900, Height = 500, Content = resultsView };
        window.Show();
        window.Activate();
        Dispatcher.UIThread.RunJobs();

        resultsVm.IsResultVisible = true;
        resultsVm.GridVisible = true;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var grid = resultsView.FindControl<ResultGridControl>("ResultGrid")!;
        Point start = HeaderCenter(grid, window, 0);
        Point end = grid.TranslatePoint(new Point(HeaderCenterX(grid, 0), 2), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.Contains(0, grid.GroupColumns);
        Assert.Contains("STATUS", resultsVm.GroupedColumns);

        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public Task HeaderDrag_Horizontal_ReordersWithoutGrouping() => RunOnUi(() =>
    {
        SqlResultsView resultsView = CreateResultsView(Mock.Of<IActiveDocumentManager>(), out var resultsVm, table =>
        {
            table.Headers[0] = "STATUS";
            table.Headers[1] = "NAME";
            table.Rows.Add(new TableRow { Fields = ["active", "x"] });
        });

        var window = new Window { Width = 900, Height = 500, Content = resultsView };
        window.Show();
        window.Activate();
        Dispatcher.UIThread.RunJobs();
        resultsVm.IsResultVisible = true;
        resultsVm.GridVisible = true;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var grid = resultsView.FindControl<ResultGridControl>("ResultGrid")!;
        Point start = HeaderCenter(grid, window, 0);
        Point target = HeaderCenter(grid, window, 1);

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(new Point(start.X + 20, start.Y), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.MouseMove(target, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        window.MouseUp(target, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(grid.GroupColumns);
        Assert.Equal([1, 0], grid.ColumnOrder.Take(2).ToArray());

        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    private static SqlResultsView CreateResultsView(
        IActiveDocumentManager documents,
        out SqlResultsViewModel vm,
        Action<TableOfSqlResults>? configure = null)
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
        if (configure is not null)
        {
            table.Rows.Clear();
            configure(table);
        }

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
