using Avalonia.Controls;
using Avalonia.Logging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Model.Core;
using JustyBase.Common.Contracts;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginDatabaseBase.Database;
using JustyBase.ViewModels.Tools;
using JustyBase.Views.Tools;
using Moq;
using Xunit.Abstractions;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Regression for the "Go to object" details button: its command must resolve through a
/// compiled binding and no binding warning may be logged while the details pane lives or dies.
/// </summary>
public sealed class SchemaSearchDetailsBindingHeadlessTests : HeadlessSessionTestBase
{
    private readonly ITestOutputHelper _output;

    public SchemaSearchDetailsBindingHeadlessTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task DetailsButton_ResolvesTheRevealCommandWithoutBindingErrors()
    {
        await RunOnUiAsync(async () =>
        {
            var sink = new RecordingLogSink();
            ILogSink? previous = Logger.Sink;
            Logger.Sink = sink;
            try
            {
                const string connectionName = "SCHEMA_SEARCH_DETAILS_CONNECTION";
                var appData = HeadlessProductHost.CreateAppData(connectionName);
                var fakeService = HeadlessProductHost.CreateLargeSchemaService(tablesPerSchema: 3, schemas: 1);
                DatabaseServiceHelpers.RemoveCachedConnection(connectionName);
                _ = DatabaseServiceHelpers.GetDatabaseService(null, connectionName, ownDatabaseService: fakeService.Object);

                var logVm = new LogToolViewModel(Mock.Of<IFactory>(), Mock.Of<IClipboardService>(), Mock.Of<IMessageForUserTools>());
                var vm = new SchemaSearchViewModel(Mock.Of<IFactory>(), appData.Object, Mock.Of<IMessageForUserTools>(), logVm)
                {
                    ConnectionName = connectionName
                };

                await vm.RefreshDbCmd.ExecuteAsync(null);
                Assert.NotEmpty(vm.SchemaSearchItemCollections);

                // The dock creates the tool view before assigning its DataContext; reproduce
                // that order so bindings are evaluated once with a null source.
                var view = new SchemaSearchView();
                var window = new Window { Width = 420, Height = 640, Content = view };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                view.DataContext = vm;
                Dispatcher.UIThread.RunJobs();

                vm.SelectedSearchItem = vm.SchemaSearchItemCollections[0];
                Dispatcher.UIThread.RunJobs();

                Button? button = view.GetVisualDescendants()
                    .OfType<Button>()
                    .FirstOrDefault(candidate => Equals(candidate.Content, "Go to object"));

                Assert.NotNull(button);
                Assert.Same(vm.RevealSelectedCommand, button!.Command);

                // Re-docking the tool clears and reassigns the DataContext while the details
                // pane is still selected; the command binding must survive that cycle silently.
                view.DataContext = null;
                Dispatcher.UIThread.RunJobs();
                view.DataContext = vm;
                Dispatcher.UIThread.RunJobs();
                Assert.Same(vm.RevealSelectedCommand, button.Command);

                window.Close();
                Dispatcher.UIThread.RunJobs();
                DatabaseServiceHelpers.RemoveCachedConnection(connectionName);

                foreach (string message in sink.Messages)
                {
                    _output.WriteLine("BINDING LOG: " + message);
                }

                Assert.DoesNotContain(sink.Messages, message => message.Contains("RevealSelectedCommand", StringComparison.Ordinal));
            }
            finally
            {
                Logger.Sink = previous;
            }
        });
    }

    private sealed class RecordingLogSink : ILogSink
    {
        public List<string> Messages { get; } = [];

        public bool IsEnabled(LogEventLevel level, string area) =>
            level >= LogEventLevel.Warning
            && (area == LogArea.Binding || area == LogArea.Layout);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
            Messages.Add($"{area}/{level}: {messageTemplate} (source={source?.GetType().Name})");

        public void Log(
            LogEventLevel level,
            string area,
            object? source,
            string messageTemplate,
            params object?[] propertyValues)
        {
            string arguments = string.Join(
                ", ",
                propertyValues.Select(static value => value?.ToString() ?? "<null>"));
            Messages.Add($"{area}/{level}: {messageTemplate} (source={source?.GetType().Name}; {arguments})");
        }
    }
}
