using Dock.Model.Core;
using JustyBase.Common.Contracts;
using JustyBase.Common.Models;
using JustyBase.GridEngine.Avalonia;
using JustyBase.PluginCommon.Contracts;
using JustyBase.ViewModels.Tools;
using JustyBase.Views.Tools;
using Moq;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The Parent column only carries data on column rows (the table a column belongs to).
/// For table/view-only results it was a fixed empty slice of the narrow pane, so the adapter
/// now shows it only while the current results contain a parented item.
/// </summary>
public sealed class SchemaSearchParentColumnHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task ParentColumn_AppearsOnlyWhenResultsContainColumns() => RunOnUi(() =>
    {
        var appData = HeadlessProductHost.CreateAppData();
        var logVm = new LogToolViewModel(
            Mock.Of<IFactory>(), Mock.Of<IClipboardService>(), Mock.Of<IMessageForUserTools>());
        var vm = new SchemaSearchViewModel(
            Mock.Of<IFactory>(), appData.Object, Mock.Of<IMessageForUserTools>(), logVm);

        var tree = new TreeGrid { ShowHeader = true };
        var adapter = new SchemaSearchTreeAdapter();
        adapter.Attach(tree, vm);
        try
        {
            Assert.Equal(["Name", "Schema"], Headers(tree));

            var tableGroup = new SchemaSearchGroup("Table",
            [
                new SchemaSearchItem
                {
                    Type = "Table", Name = "DIMDATE", Db = "JUST_DATA", Schema = "ADMIN",
                },
            ]);
            vm.SchemaSearchGroups.Add(tableGroup);
            Assert.Equal(["Name", "Schema"], Headers(tree));

            var columnGroup = new SchemaSearchGroup("Column",
            [
                new SchemaSearchItem
                {
                    Type = "Column", Name = "BIRTHDATE", Db = "JUST_DATA", Schema = "ADMIN",
                    ParentName = "DIMDATE",
                },
            ]);
            vm.SchemaSearchGroups.Add(columnGroup);
            Assert.Equal(["Name", "Parent", "Schema"], Headers(tree));

            vm.SchemaSearchGroups.Remove(columnGroup);
            Assert.Equal(["Name", "Schema"], Headers(tree));
        }
        finally
        {
            adapter.Detach();
        }
    });

    private static string[] Headers(TreeGrid tree) =>
        tree.Columns.Select(static column => column.Header).ToArray();
}
