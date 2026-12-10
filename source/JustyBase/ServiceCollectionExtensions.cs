using Dock.Model.Core;
#if AI
using JustyBase.Ai.Chat;
#endif
using JustyBase.Ai.Ports;
using JustyBase.Ai.Services;
using JustyBase.Common;
using JustyBase.Common.Contracts;
using JustyBase.Common.Helpers;
using JustyBase.Common.Services;
using JustyBase.Core.Database;
using JustyBase.Helpers;
using JustyBase.Helpers.Interactions;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginDatabaseBase.Database;
using JustyBase.Services;
#if AI
using JustyBase.Services.Ai;
#endif
using JustyBase.Services.Credentials;
using JustyBase.Services.Docking;
using JustyBase.Services.ResultGrid;
using JustyBase.Services.Documents;
#if AI
using JustyBase.Services.Embedded;
#endif
using JustyBase.Ai.Git;
using JustyBase.Services.Ui;
using JustyBase.Services.Logging;
using JustyBase.Themes;
using JustyBase.ViewModels;
using JustyBase.ViewModels.Documents;
using JustyBase.ViewModels.Tools;
using JustyBase.NetezzaSqlParser.Authoring;
using JustyBase.NetezzaSqlParser.Caching;
using JustyBase.NetezzaSqlParser.Completion;
using JustyBase.NetezzaSqlParser.Visitor;
using JustyBase.Editor.CompletionProviders;
using Microsoft.Extensions.DependencyInjection;
using SqlEditor.Avalonia.AvaloniaSpecificHelpers;
using HostSimpleLogger = JustyBase.PluginCommon.Contracts.ISimpleLogger;
using JustyBase.Services.Updates;

namespace JustyBase;

public static class ServiceCollectionExtensions
{
    public static void AddCommonServices(this IServiceCollection collection)
    {
        var generalApplicationDataState = new GeneralApplicationDataInitializationState();

        collection.AddSingleton<IEncryptionHelper, WindowsLinuxEncryptionHelper>();
        collection.AddSingleton<IThemeManager, FluentThemeManager>();
        collection.AddSingleton<IOtherHelpers, OtherHelpers>();
        collection.AddSingleton<HostSimpleLogger>(sp =>
            new FileSimpleLogger(
                IGeneralApplicationData.LogsPath,
                openMessagesInNotepad: true,
                isEnabled: () =>
                {
                    try
                    {
                        // GeneralApplicationData receives this logger in its constructor. Do not
                        // resolve the same service while that constructor is still running.
                        if (!generalApplicationDataState.IsReady)
                        {
                            return false;
                        }

                        return sp.GetService<IGeneralApplicationData>()?.Config.EnableFileLogging == true;
                    }
                    catch
                    {
                        return false;
                    }
                }));
        collection.AddSingleton<INetezzaMaintenanceDialogService, NetezzaMaintenanceDialogService>();
        collection.AddSingleton<ICredentialSecretStore>(sp =>
            CredentialSecretStoreFactory.Create(sp.GetRequiredService<HostSimpleLogger>()));
        collection.AddSingleton<IMessageForUserTools, MessageForUserTools>();
        collection.AddSingleton<IDocumentCloseDecisionService, DocumentCloseDecisionService>();
        collection.AddSingleton<IDockViewModelFactory, DockViewModelFactory>();
        collection.AddTransient<ISnippetEditorService, SnippetEditorService>();
        collection.AddTransient<SnippetControlViewModel>();
        collection.AddSingleton<IGeneralApplicationData>(sp =>
        {
            var generalApplicationData = new GeneralApplicationData(
                sp.GetRequiredService<IMessageForUserTools>(),
                sp.GetRequiredService<IOtherHelpers>(),
                sp.GetRequiredService<HostSimpleLogger>(),
                sp.GetRequiredService<IEncryptionHelper>(),
                sp.GetRequiredService<ICredentialSecretStore>());
            generalApplicationDataState.IsReady = true;
            return generalApplicationData;
        });
        collection.AddSingleton(sp =>
            new Services.Results.ResultStoreService(sp.GetRequiredService<IGeneralApplicationData>().Config));
        collection.AddSingleton<IApplicationUpdateService, ApplicationUpdateService>();
        collection.AddSingleton<IApplicationRestartPreparation, ApplicationRestartPreparation>();
        collection.AddSingleton<IAvaloniaSpecificHelpers, AvaloniaSpecificHelpers>();
        collection.AddSingleton<Services.FileExplorer.IFileIconProvider, Services.FileExplorer.FileIconProvider>();
        collection.AddSingleton<Services.Dialogs.IQuickOpenDialogService, Services.Dialogs.QuickOpenDialogService>();
        collection.AddSingleton<Services.Actions.ActionRegistry>();
        collection.AddSingleton<Services.Actions.KeymapService>();
        collection.AddSingleton<Services.Dialogs.IActionPaletteService, Services.Dialogs.ActionPaletteService>();
        collection.AddSingleton<Services.Dialogs.IKeymapDialogService, Services.Dialogs.KeymapDialogService>();
        collection.AddSingleton<IMainWindowActivationService, MainWindowActivationService>();
        collection.AddSingleton<IDockableCleanupService, DockableCleanupService>();
        collection.AddSingleton<IDockDocumentActivationService, DockDocumentActivationService>();
        collection.AddSingleton<IDockSessionPersistenceService, DockSessionPersistenceService>();
        collection.AddSingleton<IDockSqlDocumentFactory, DockSqlDocumentFactory>();
        collection.AddSingleton<IDockResultRoutingService, DockResultRoutingService>();
        collection.AddSingleton<IDockFileOpenService, DockFileOpenService>();
        collection.AddSingleton<IProgramErrorHandlingService, ProgramErrorHandlingService>();
        collection.AddSingleton<IDocumentFontService, DocumentFontService>();
        collection.AddSingleton<IClipboardService, ClipboardService>();
        collection.AddSingleton<ISearchInFiles, SearchInFiles>();
        collection.AddSingleton<IContentSearchService, ContentSearchService>();
        collection.AddSingleton<AutocompleteService>();
        collection.AddSingleton<ISqlDbWordListProvider>(sp =>
        {
            var generalData = sp.GetRequiredService<IGeneralApplicationData>();
            var resolver = sp.GetService<IDatabaseServiceResolver>();
            return new DbWordListProvider(
                sp.GetRequiredService<AutocompleteService>(),
                connectionName =>
                {
                    try
                    {
                        // F1: prefer DI resolver; fall back to static helpers.
                        if (resolver is not null)
                        {
                            return resolver.GetDatabaseService(generalData, connectionName);
                        }

                        return DatabaseServiceHelpers.GetDatabaseService(generalData, connectionName);
                    }
                    catch
                    {
                        // Unknown connection / driver not loaded — treat as no word list.
                        return null;
                    }
                });
        });
        collection.AddSingleton<DocumentParsingCoordinator>();
        collection.AddSingleton<NzLinterService>();
        collection.AddSingleton<ICompletionUsageTracker>(_ =>
            new SqlCompletionUsageTracker(SqlCompletionUsageTracker.DefaultFilePath));
        collection.AddSingleton<SqlDiagnosticsViewModel>();
        collection.AddSingleton<SqlOutlineViewModel>();
        collection.AddSingleton<NetezzaMetadataCache>();
        collection.AddSingleton<LiveMetadataSchemaProvider>(sp => new LiveMetadataSchemaProvider(
            sp.GetRequiredService<NetezzaMetadataCache>(),
            sp.GetRequiredService<InMemorySchemaProvider>()));
        collection.AddSingleton<NetezzaSessionMonitorService>();
        collection.AddSingleton<NetezzaSessionMonitorViewModel>();
        collection.AddSingleton<Services.Schema.SourceIndexService>();
        collection.AddSingleton<Services.Workspace.ISqlSymbolIndexService, Services.Workspace.SqlSymbolIndexService>();
        collection.AddSingleton<Services.DataCopy.DataCopyService>();
        collection.AddSingleton<Services.DataCopy.IDataCopyDialogService, Services.DataCopy.DataCopyDialogService>();
        collection.AddSingleton<Services.Export.TableScriptExportService>();
        collection.AddSingleton<Services.Schema.SchemaCompareService>();
        collection.AddSingleton<Services.Schema.ISchemaCompareDialogService, Services.Schema.SchemaCompareDialogService>();
        collection.AddSingleton<Services.Schema.ColumnProfileService>();
        collection.AddSingleton<Services.Schema.IColumnProfileDialogService, Services.Schema.ColumnProfileDialogService>();
        collection.AddSingleton<SqlResultSessionStore>();
        collection.AddSingleton<NzCompletionEngine>(sp =>
        {
            var schema = sp.GetRequiredService<ISchemaProvider>();
            var coordinator = sp.GetRequiredService<DocumentParsingCoordinator>();
            return new NzCompletionEngine(schema, coordinator);
        });
        collection.AddSingleton<NzSemanticTokenClassifier>(sp =>
        {
            var schema = sp.GetRequiredService<ISchemaProvider>();
            var coordinator = sp.GetRequiredService<DocumentParsingCoordinator>();
            return new NzSemanticTokenClassifier(schema, coordinator);
        });
        collection.AddSingleton<InMemorySchemaProvider>();
        collection.AddSingleton<ISchemaProvider>(sp => sp.GetRequiredService<InMemorySchemaProvider>());
        collection.AddSingleton<AboutViewModel>();
        collection.AddSingleton<HistoryService>();
        collection.AddSingleton<BookmarkService>(sp =>
            new BookmarkService(
                () => sp.GetRequiredService<IGeneralApplicationData>().Config,
                () => sp.GetRequiredService<IGeneralApplicationData>().SaveAppConfig()));
        collection.AddSingleton<JustyBase.Services.History.ILocalHistoryService, JustyBase.Services.History.LocalHistoryService>();
        collection.AddSingleton<Services.Dialogs.ILocalHistoryDialogService, Services.Dialogs.LocalHistoryDialogService>();
        collection.AddSingleton<DockFactory>();
        collection.AddSingleton<IFactory>(sp => sp.GetRequiredService<DockFactory>());
        collection.AddSingleton<IActiveDocumentManager>(sp => (IActiveDocumentManager)sp.GetRequiredService<DockFactory>());
        collection.AddSingleton<IGitDiffPresentationService>(sp => (IGitDiffPresentationService)sp.GetRequiredService<DockFactory>());
        collection.AddSingleton<ISqlResultManager>(sp => (ISqlResultManager)sp.GetRequiredService<DockFactory>());
        collection.AddSingleton<VariablesViewModel>();
        collection.AddSingleton<ImportViewModel>();
        collection.AddSingleton<LogToolViewModel>();
        collection.AddTransient<SettingsViewModel>();
        collection.AddTransient<MainWindowViewModel>();
        collection.AddTransient<FileExplorerViewModel>();
        collection.AddTransient<FileSearchViewModel>();
        collection.AddSingleton<JustyBase.Core.Git.IGitService, JustyBase.Core.Git.SystemGitService>();
#if AI
        collection.AddSingleton<JustyBase.Ai.Git.IGitCommitMessageAiService>(sp =>
        {
            var settingsStore = sp.GetRequiredService<JustyBase.Ai.Embedded.Settings.IFimSettingsStore>();
            if (!settingsStore.Settings.EnableFimAi)
            {
                return new JustyBase.Ai.Git.UnavailableGitCommitMessageAiService();
            }

            var store = sp.GetRequiredKeyedService<JustyBase.Ai.Embedded.Download.IModelStore>(
                JustyBase.Services.Embedded.EmbeddedAiServiceCollectionExtensions.FimStoreKey);
            return new JustyBase.Ai.Git.LlamaServerGitCommitMessageAiService(
                sp.GetRequiredService<JustyBase.Ai.Embedded.Server.LlamaServerManager>(),
                store,
                settingsStore);
        });
#else
        collection.AddSingleton<JustyBase.Ai.Git.IGitCommitMessageAiService, JustyBase.Ai.Git.UnavailableGitCommitMessageAiService>();
#endif
        collection.AddTransient<GitViewModel>();
        collection.AddTransient<TerminalViewModel>();
        collection.AddTransient<GitDiffDocumentViewModel>();
        collection.AddTransient<SchemaDiagramDocumentViewModel>();
        collection.AddTransient<SqlResultsFastViewModel>();
        collection.AddTransient<DbSchemaViewModel>();
        collection.AddTransient<AddNewConnectionViewModel>();
        collection.AddTransient<SqlDocumentViewModel>();
        collection.AddTransient<SqlResultsViewModel>();
        collection.AddTransient<HistoryViewModel>();
        collection.AddSingleton<Services.Audit.IAuditService>(_ => Services.Audit.SqliteAuditService.Shared);
        collection.AddSingleton<Services.Schema.SchemaDiagramLayoutStore>(_ => Services.Schema.SchemaDiagramLayoutStore.Shared);
        collection.AddTransient<AuditDocumentViewModel>();
        collection.AddTransient<ResultChartDocumentViewModel>();
        collection.AddTransient<ExplainPlanDocumentViewModel>();
#if AI
        collection.AddSingleton<AiChatViewModel>();
        collection.AddSingleton<Services.Ai.IAiChatNavigator, Services.Ai.AiChatNavigator>();
        collection.AddSingleton<IChatSettingsStore, AppOptionsChatSettingsStore>();
        collection.AddSingleton<JustyBase.Ai.Embedded.Settings.IFimSettingsStore, AppOptionsFimSettingsStore>();
        collection.AddSingleton<IChatDatabaseAccessProvider, ChatDatabaseAccessProvider>();
        collection.AddSingleton<ISqlDiagnosticsProvider>(sp =>
            new SqlDiagnosticsProviderAdapter(sp.GetRequiredService<SqlDiagnosticsViewModel>()));
        collection.AddSingleton<JustyBase.Ai.Ports.ISimpleLogger>(sp =>
            new ChatLoggerAdapter(sp.GetRequiredService<JustyBase.PluginCommon.Contracts.ISimpleLogger>()));
        collection.AddSingleton<IChatEnvironment, ChatEnvironmentAdapter>();
        collection.AddSingleton<OpenAiCompatibleChatBackend>();
        collection.AddSingleton<ILocalChatBackend>(sp => sp.GetRequiredService<OpenAiCompatibleChatBackend>());
        collection.AddSingleton<LocalChatClientFactory>();
        collection.AddSingleton<ILocalStateProvider, LocalStateProvider>();
        collection.AddSingleton<ILocalModelConfigurationService, LocalModelConfigurationService>();
        collection.AddSingleton<CodexAppServerClient>();
        // LocalChatService depends on the concrete Copilot backend as well as the
        // ICopilotChatService facade. Without this registration startup fails while
        // the default dock layout creates the optional AI Chat panel.
        collection.AddSingleton<CopilotClient>();
        collection.AddSingleton<ICopilotChatService, LocalChatService>();

        collection.AddEmbeddedLlamaServerServices();
#endif
        collection.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
        collection.AddSingleton<SqlExecutionErrorStore>();

        collection.AddTransient<ISqlCodeFormatterService, SqlCodeFormatterService>();
        collection.AddTransient<ISqlVariableProcessor, SqlVariableProcessor>();
        collection.AddTransient<ISqlFileWatcherService, SqlFileWatcherService>();
        collection.AddTransient<IDbObjectExplorerService, DbObjectExplorerService>();
        collection.AddTransient<ISqlImportService, SqlImportService>();
        collection.AddTransient<ISqlExportOperations, SqlExportOperations>();
        collection.AddTransient<ISqlConnectionManager, SqlConnectionManager>();
        collection.AddTransient<IDbObjectActionService, DbObjectActionService>();
        collection.AddTransient<ISqlExecutionService, SqlExecutionService>();
        collection.AddTransient<ISqlExecutionStateService, SqlExecutionStateService>();
        collection.AddTransient<ISqlResultDispatcherService, SqlResultDispatcherService>();
        collection.AddTransient<ISqlDocumentExecutionServices, SqlDocumentExecutionServices>();
        collection.AddTransient<ISqlDocumentInteractionServices, SqlDocumentInteractionServices>();
        collection.AddTransient<ISqlDocumentUiServices, SqlDocumentUiServices>();
        collection.AddSingleton(DatabaseServiceRegistry.UseSharedInstance());
        collection.AddSingleton<IDatabaseServiceResolver, DatabaseServiceResolver>();
        collection.AddTransient<IDatabaseListSyncService, DatabaseListSyncService>();
        collection.AddTransient<ISqlRunPreparationService, SqlRunPreparationService>();
        collection.AddTransient<ISqlRunLifecycleService, SqlRunLifecycleService>();
        collection.AddTransient<ISqlRunOrchestrationService, SqlRunOrchestrationService>();
        collection.AddSingleton<IDockLayoutBuilder, DockLayoutBuilder>();
        collection.AddSingleton<IDockSidePanelService, DockSidePanelService>();

        collection.AddSingleton<INotificationManagerProvider, NotificationManagerProvider>();

        collection.AddSingleton<IResultGridSelectionService, ResultGridSelectionService>();
        collection.AddSingleton<IResultGridClipboardService, ResultGridClipboardService>();
        collection.AddSingleton<IResultGridActionRoutingService, ResultGridActionRoutingService>();
        collection.AddSingleton<IResultGridStatsService, ResultGridStatsService>();

        // SqlResultsView services aggregator for DI
        collection.AddSingleton<ISqlResultsViewServices, SqlResultsViewServices>();

    }

    private sealed class GeneralApplicationDataInitializationState
    {
        public volatile bool IsReady;
    }
}
