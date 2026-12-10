using Dock.Model.Core;
using JustyBase.Common;
using JustyBase.Common.Contracts;
using JustyBase.Models;
using JustyBase.PluginCommon.Contracts;
using JustyBase.Services;
using JustyBase.Services.ResultGrid;
using JustyBase.ViewModels.Tools;
using Moq;

namespace JustyBase.Tests;

public sealed class SqlResultsViewModelTests
{
    [Fact]
    public void Constructor_SetsExpectedDefaults()
    {
        using var vm = CreateViewModel();

        Assert.Equal("10", vm.DpWidth);
        Assert.False(vm.VisibleExpand);
        Assert.False(vm.GridVisible);
        Assert.False(vm.ShowSummaryRow);
        Assert.Empty(vm.ColumnSummaries);
        Assert.Empty(vm.GroupedColumns);
        Assert.Empty(vm.RowDetailCollection);
        Assert.NotNull(vm.CurrentResultsTable);
        Assert.Equal(500, vm.SpillPageSize);
        Assert.False(vm.IsSpillMode);
        Assert.True(vm.IsResultVisible);
    }

    [Fact]
    public void SetColumnSummary_TogglesShowSummaryRowAndStoresType()
    {
        var bridge = new Mock<ISqlResultsViewBridge>();
        using var vm = CreateViewModel();
        vm.ViewBridge = bridge.Object;

        vm.SetColumnSummary(2, ColumnSummaryType.Sum);

        Assert.True(vm.ShowSummaryRow);
        Assert.Equal(ColumnSummaryType.Sum, vm.GetColumnSummaryType(2));
        bridge.Verify(x => x.RecalculateSummaryValues(), Times.Once);

        vm.SetColumnSummary(2, ColumnSummaryType.None);

        Assert.False(vm.ShowSummaryRow);
        Assert.Equal(ColumnSummaryType.None, vm.GetColumnSummaryType(2));
        bridge.Verify(x => x.RecalculateSummaryValues(), Times.Exactly(2));
    }

    [Fact]
    public void DoCleanup_ClearsCurrentResultsTable()
    {
        using var vm = CreateViewModel();
        vm.CurrentResultsTable.Headers.Add("A");
        vm.CurrentResultsTable.FilteredRows.Add(new TableRow { Fields = [1] });
        Assert.NotEmpty(vm.CurrentResultsTable.FilteredRows);

        vm.DoCleanup();

        Assert.Empty(vm.CurrentResultsTable.FilteredRows);
        Assert.Empty(vm.CurrentResultsTable.Rows);
    }

    [Fact]
    public void DpWidth_AboveThreshold_SetsVisibleExpand()
    {
        using var vm = CreateViewModel();

        vm.DpWidth = "200";
        Assert.True(vm.VisibleExpand);

        vm.DpWidth = "10";
        Assert.False(vm.VisibleExpand);
    }

    [Fact]
    public void ExpandCollapseRowViewCommand_TogglesWidthAndVisibleExpand()
    {
        using var vm = CreateViewModel();
        Assert.False(vm.VisibleExpand);
        Assert.Equal("10", vm.DpWidth);

        Assert.True(vm.ExpandCollapseRowViewCommand.CanExecute(null));
        vm.ExpandCollapseRowViewCommand.Execute(null);

        Assert.True(vm.VisibleExpand);
        Assert.Equal("200", vm.DpWidth);

        vm.ExpandCollapseRowViewCommand.Execute(null);

        Assert.False(vm.VisibleExpand);
        Assert.Equal("10", vm.DpWidth);
    }

    [Fact]
    public void CloseFind_WhenVisible_ClearsFindState()
    {
        using var vm = CreateViewModel();
        vm.IsFindVisible = true;
        vm.FindText = "abc";

        vm.CloseFindCommand.Execute(null);

        Assert.False(vm.IsFindVisible);
        Assert.Equal("", vm.FindText);
        Assert.Equal("", vm.FindResultSummary);
    }

    [Fact]
    public void FindNext_WhenFindHidden_ShowsFindBar()
    {
        using var vm = CreateViewModel();
        Assert.False(vm.IsFindVisible);

        vm.FindNextCommand.Execute(null);

        Assert.True(vm.IsFindVisible);
    }

    [Fact]
    public void RefreshFind_WhenHidden_DoesNotSearch()
    {
        var bridge = new Mock<ISqlResultsViewBridge>();
        using var vm = CreateViewModel();
        vm.ViewBridge = bridge.Object;

        vm.RefreshFind();

        bridge.Verify(x => x.RefreshFind(It.IsAny<string>()), Times.Never);
        Assert.Equal("", vm.FindResultSummary);
    }

    [Fact]
    public void ShowExplainPlanTree_WithMultiColumnResult_ShowsHintInsteadOfOpeningDocument()
    {
        var messages = new Mock<IMessageForUserTools>();
        var documents = new Mock<IActiveDocumentManager>();
        using var vm = CreateViewModel(messages, documents);
        vm.Title = "Document7_0";
        vm.CurrentResultsTable.Headers.Add("QUANTITY");
        vm.CurrentResultsTable.Headers.Add("CUSTOMER_ID");
        vm.CurrentResultsTable.Headers.Add("EVENT_TS");
        vm.CurrentResultsTable.TypeCodes.Add(TypeCode.Int32);
        vm.CurrentResultsTable.TypeCodes.Add(TypeCode.Int32);
        vm.CurrentResultsTable.TypeCodes.Add(TypeCode.DateTime);

        vm.ShowExplainPlanTreeCommand.Execute(null);

        documents.Verify(
            x => x.OpenExplainPlanDocument(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>()),
            Times.Never);
        messages.Verify(
            x => x.ShowSimpleMessageBoxInstance(
                It.Is<string>(message => message.Contains("EXPLAIN", StringComparison.Ordinal)),
                "Explain plan tree"),
            Times.Once);
    }

    [Fact]
    public void ShowExplainPlanTree_WithSingleNumericColumn_ShowsHint()
    {
        var messages = new Mock<IMessageForUserTools>();
        var documents = new Mock<IActiveDocumentManager>();
        using var vm = CreateViewModel(messages, documents);
        vm.CurrentResultsTable.Headers.Add("QUANTITY");
        vm.CurrentResultsTable.TypeCodes.Add(TypeCode.Int32);
        vm.CurrentResultsTable.DataTypeNames.Add("INTEGER");
        vm.CurrentResultsTable.FilteredRows.Add(new TableRow { Fields = [5] });

        vm.ShowExplainPlanTreeCommand.Execute(null);

        documents.Verify(
            x => x.OpenExplainPlanDocument(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>()),
            Times.Never);
        messages.Verify(
            x => x.ShowSimpleMessageBoxInstance(
                It.Is<string>(message => message.Contains("EXPLAIN", StringComparison.Ordinal)),
                "Explain plan tree"),
            Times.Once);
    }

    [Fact]
    public void ShowExplainPlanTree_WithSingleTextColumn_OpensPlanDocument()
    {
        var messages = new Mock<IMessageForUserTools>();
        var documents = new Mock<IActiveDocumentManager>();
        using var vm = CreateViewModel(messages, documents);
        vm.Title = "PLAN";
        vm.CurrentResultsTable.Headers.Add("QUERY PLAN");
        vm.CurrentResultsTable.TypeCodes.Add(TypeCode.String);
        vm.CurrentResultsTable.DataTypeNames.Add("VARCHAR");
        vm.CurrentResultsTable.FilteredRows.Add(new TableRow { Fields = ["Seq Scan on orders"] });
        vm.CurrentResultsTable.FilteredRows.Add(new TableRow { Fields = ["  ->  Hash Join"] });

        vm.ShowExplainPlanTreeCommand.Execute(null);

        documents.Verify(
            x => x.OpenExplainPlanDocument(
                It.Is<IReadOnlyList<string>>(lines =>
                    lines.Count == 2
                    && lines[0] == "Seq Scan on orders"
                    && lines[1] == "  ->  Hash Join"),
                "PLAN"),
            Times.Once);
        messages.Verify(
            x => x.ShowSimpleMessageBoxInstance(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    private static SqlResultsViewModel CreateViewModel(
        Mock<IMessageForUserTools>? messages = null,
        Mock<IActiveDocumentManager>? documents = null)
    {
        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupProperty(x => x.Config, new AppOptions());
        return new SqlResultsViewModel(
            Mock.Of<IFactory>(),
            Mock.Of<IAvaloniaSpecificHelpers>(),
            Mock.Of<IClipboardService>(),
            appData.Object,
            messages?.Object ?? Mock.Of<IMessageForUserTools>(),
            ISimpleLogger.EmptyLogger,
            Mock.Of<IResultGridActionRoutingService>(),
            documents?.Object ?? Mock.Of<IActiveDocumentManager>(),
            new ResultGridClipboardService());
    }
}
