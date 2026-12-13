using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Core;
using JustyBase.Common.Contracts;
using JustyBase.Core.Database;
using Microsoft.Extensions.DependencyInjection;
using JustyBase.Common.Models;
using JustyBase.Common.Services;
using JustyBase.Editor;
using JustyBase.Editor.CompletionProviders;
using JustyBase.Editor.InlineCompletion;
using JustyBase.Helpers;
using JustyBase.Models.Tools;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommons;
using JustyBase.Services;
using JustyBase.Services.Actions;
using JustyBase.Services.Files;
using JustyBase.Services.History;
using JustyBase.Services.Dialogs;
using JustyBase.Helpers.Shared;
using JustyBase.ViewModels.Tools;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Data;
using JustyBase.Services.Documents;
using JustyBase.Services.Workspace;
using JustyBase.NetezzaSqlParser.Completion;
using JustyBase.NetezzaSqlParser.Authoring;
using JustyBase.NetezzaSqlParser.Caching;
using JustyBase.NetezzaSqlParser.Dialects;
using JustyBase.NetezzaSqlParser.Visitor;
using JustyBase.NetezzaSqlParser.Authoring;
using JustyBase.Editor.InlineCompletion;
#if AI
using JustyBase.Services.Fim;
#endif

namespace JustyBase.ViewModels.Documents;

public sealed class FileChangedInfo
{
    public required string FilePath { get; init; }
    public required string CurrentText { get; init; }
    public required string NewText { get; init; }
    public required Action ReloadAction { get; init; }
    public required Action KeepCurrentAction { get; init; }
}

[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "Document cleanup is owned by ICleanableViewModel and DockableCleanupService.")]
public sealed partial class SqlDocumentViewModel : DocumentBaseVM, ISqlAutocompleteData, ICleanableViewModel, IHotDocumentVm
{
    private readonly LogToolViewModel _logToolViewModel;
    private readonly IGeneralApplicationData _generalApplicationData;
    private readonly ISimpleLogger _simpleLogger;
    private readonly HistoryService _historyService;
    private readonly ISqlCodeFormatterService _sqlCodeFormatterService;
    private readonly ISqlVariableProcessor _sqlVariableProcessor;
    private readonly IMessageForUserTools _messageForUserTools;
    private readonly ISqlDocumentExecutionServices _executionServices;
    private readonly ISqlDocumentInteractionServices _interactionServices;
    private readonly ISqlDocumentUiServices _uiServices;
    private readonly ISqlResultManager _resultManager;
    private readonly INetezzaMaintenanceDialogService? _netezzaMaintenanceDialogService;
    private readonly NzLinterService? _linterService;
    private readonly NzCompletionEngine? _completionEngine;
    private readonly InMemorySchemaProvider? _parserSchema;
    private readonly DocumentParsingCoordinator? _parsingCoordinator;
    private readonly ISqlDbWordListProvider? _wordListProvider;
    private readonly ILocalHistoryService? _localHistoryService;
    private readonly BookmarkService? _bookmarks;
    private readonly ILocalHistoryDialogService? _localHistoryDialogs;
    private readonly JustyBase.Services.Workspace.ISqlSymbolIndexService? _symbolIndex;
    private readonly ActionRegistry? _actions;
    private readonly KeymapService? _keymap;
    private readonly ICompletionUsageTracker? _completionUsageTracker;
    private InlineCompletionController? _localInlineCompletion;
    private CancellationTokenSource? _symbolIndexDebounce;
    private static readonly TimeSpan SymbolIndexDebounceDelay = TimeSpan.FromMilliseconds(750);
#if AI
    private readonly JustyBase.Services.Ai.IAiChatNavigator? _aiChatNavigator;
    private readonly FimEditorAttachment _fimAttachment;
#endif
    private readonly Queue<string> _pendingSnippetTexts = [];
    private int _cleanupStarted;
    private List<SymbolOccurrence> _lastReferenceOccurrences = [];
    private int _referenceNavigateIndex;
    private SqlDialect _documentDialect = SqlDialect.Netezza;
    private DatabaseTypeEnum _documentDatabaseType = DatabaseTypeEnum.NotSupportedDatabase;
    private TextFileFormat? _fileFormat;

    /// <summary>The encoding, BOM and line ending detected for the file on disk, or null for a new
    /// unsaved document. The status bar reads this without touching the private save format.</summary>
    public TextFileFormat? FileFormat => _fileFormat;

    public SqlDocumentViewModel(IFactory factory,
       IGeneralApplicationData generalApplicationData, HistoryService historyService,
         ISqlCodeFormatterService sqlCodeFormatterService, IMessageForUserTools messageForUserTools, ISimpleLogger simpleLogger,
         ISqlVariableProcessor sqlVariableProcessor,
          LogToolViewModel logToolViewModel,
          IDocumentCloseDecisionService documentCloseDecisionService,
          ISqlDocumentExecutionServices executionServices,
          ISqlDocumentInteractionServices interactionServices,
          ISqlDocumentUiServices uiServices,
          IActiveDocumentManager activeDocumentManager,
          ISqlResultManager resultManager,
          INetezzaMaintenanceDialogService? netezzaMaintenanceDialogService = null,
          NzLinterService? linterService = null,
          NzCompletionEngine? completionEngine = null,
          InMemorySchemaProvider? parserSchema = null,
          DocumentParsingCoordinator? parsingCoordinator = null,
#if AI
           FimInlineCompletionBridge? fimBridge = null,
#endif
           ISqlDbWordListProvider? wordListProvider = null,
           ILocalHistoryService? localHistoryService = null,
           ILocalHistoryDialogService? localHistoryDialogs = null,
           BookmarkService? bookmarks = null,
           JustyBase.Services.Workspace.ISqlSymbolIndexService? symbolIndex = null,
           ActionRegistry? actions = null,
           KeymapService? keymap = null
#if AI
           , JustyBase.Services.Ai.IAiChatNavigator? aiChatNavigator = null
#endif
           , ICompletionUsageTracker? completionUsageTracker = null
            )
        : base(generalApplicationData, messageForUserTools, documentCloseDecisionService, activeDocumentManager)
    {
        // SQL documents can be reordered as tabs, but never split or floated. A single document
        // host lets Dock retain each cached editor view without reparenting it.
        CanFloat = false;
        CanDrag = true;
        AllowedDockOperations = DockOperationMask.Fill;
        DockCapabilityHelper.SyncOverridesFromFlags(this);

        _generalApplicationData = generalApplicationData;
        _historyService = historyService;
        _sqlCodeFormatterService = sqlCodeFormatterService;
        _messageForUserTools = messageForUserTools;
        _simpleLogger = simpleLogger;
        _resultManager = resultManager;
        _netezzaMaintenanceDialogService = netezzaMaintenanceDialogService;
        _linterService = linterService;
        _completionEngine = completionEngine;
        _parserSchema = parserSchema;
        _parsingCoordinator = parsingCoordinator;
        _wordListProvider = wordListProvider;
        _localHistoryService = localHistoryService;
        _localHistoryDialogs = localHistoryDialogs;
        _bookmarks = bookmarks;
        _symbolIndex = symbolIndex;
        _actions = actions;
        _keymap = keymap;
        _completionUsageTracker = completionUsageTracker;
        if (_keymap is not null)
        {
            _keymap.Changed += OnKeymapChanged;
        }
#if AI
        _aiChatNavigator = aiChatNavigator;
        _fimAttachment = new FimEditorAttachment(fimBridge);
#endif
        this.Factory = factory;
        _sqlVariableProcessor = sqlVariableProcessor;
        _logToolViewModel = logToolViewModel;
        _executionServices = executionServices;
        _interactionServices = interactionServices;
        _uiServices = uiServices;
        _interactionServices.LoadTextFromChangedFileAction = filePath => _uiServices.LoadTextFromChangedFile(SqlEditor, filePath);
        if (ActiveDocumentManager.ActiveSqlDocumentViewModel is null)
        {
            ActiveDocumentManager.ActiveSqlDocumentViewModel = this;
        }

        SqlDocumentViewModelHelper.SetConnectionList(_generalApplicationData, _messageForUserTools, _simpleLogger);
        RefreshConnectionList();

        WordWrap = false;


        CutCommand = new RelayCommand(() =>
        {
            if (EditorAdapter is not null)
            {
                EditorAdapter.Cut();
            }
            else
            {
                SqlEditor?.Cut();
            }
        });
        CopyCommand = new RelayCommand(() =>
        {
            if (EditorAdapter is not null)
            {
                EditorAdapter.Copy();
            }
            else
            {
                SqlEditor?.Copy();
            }
        });
        CopyWithFormatsCommand = new AsyncRelayCommand(CopyWithFormats);
        PasteCommand = new AsyncRelayCommand(PasteFromClipboardAsync);
        UndoCommand = new RelayCommand(() =>
        {
            if (EditorAdapter is not null)
            {
                EditorAdapter.Undo();
            }
            else
            {
                SqlEditor?.Undo();
            }
        });
        RedoCommand = new RelayCommand(() =>
        {
            if (EditorAdapter is not null)
            {
                EditorAdapter.Redo();
            }
            else
            {
                SqlEditor?.Redo();
            }
        });
        ContinueOnError = false;
        IsRunEnabled = true;
        VmSharedPreparation();
        InsertTextAction = InsertTextRequest;

        GetCurrentTextFunc = () => EditorAdapter?.Text ?? SqlEditor?.Text ?? string.Empty;
        GetCurrentTextDispatcherFunc = () => JustyBase.Helpers.UiThreadMarshal.InvokeAsync(() => EditorAdapter?.Text ?? SqlEditor?.Text ?? string.Empty);
        OnFileChangedExternalDispatcher = info => { _ = _uiServices.ShowFileDiffDialogAsync(info); };
        UiThreadInvoker = action => Dispatcher.UIThread.Post(action);
    }
    public void InsertTextRequest(object data, bool rawMode) => InsertTextCore(data, rawMode, focusEditor: false);

    /// <summary>
    /// Inserts text at the caret of the editor and moves keyboard focus back to it, with the caret
    /// right behind the inserted text. Used when the insert starts in another focusable surface
    /// (for example a double-clicked result-grid column header) and the user keeps typing SQL.
    /// </summary>
    public void InsertTextRequestAndFocus(object data, bool rawMode) => InsertTextCore(data, rawMode, focusEditor: true);

    private void InsertTextCore(object data, bool rawMode, bool focusEditor)
    {
        string textToInsert = rawMode
            ? data?.ToString() ?? string.Empty
            : FormatSqlLiteral(data);

        // F2: prefer UI-free adapter; fall back to concrete control for legacy view wiring.
        if (EditorAdapter is not null)
        {
            EditorAdapter.SelectedText = string.Empty;
            EditorAdapter.Insert(EditorAdapter.CaretOffset, textToInsert);
            if (focusEditor)
            {
                FocusEditorAfterInsert();
            }

            return;
        }

        var editor = SqlEditor;
        if (editor?.Document is null)
        {
            AppendTextToColdDocumentState(textToInsert);
            return;
        }

        //SqlEditor.Focus();
        editor.TextArea?.Focus();
        editor.SelectedText = "";
        editor.Document.Insert(editor.CaretOffset, textToInsert);
        if (focusEditor)
        {
            FocusEditorAfterInsert();
        }
    }

    /// <summary>
    /// Formats a value as a SQL literal. Integer and floating-point values are written with the
    /// invariant culture, so no thousand separators or culture-specific decimal commas leak into
    /// the statement; strings and dates are single-quoted with embedded quotes doubled.
    /// </summary>
    internal static string FormatSqlLiteral(object? data)
    {
        if (data is null || data is DBNull)
        {
            return "NULL";
        }

        if (data is string text)
        {
            return "'" + text.Replace("'", "''") + "'";
        }

        if (data is char character)
        {
            return "'" + character.ToString().Replace("'", "''") + "'";
        }

        if (data is bool boolean)
        {
            return boolean ? "TRUE" : "FALSE";
        }

        if (data is byte[] bytes)
        {
            return "X'" + Convert.ToHexString(bytes) + "'";
        }

        if (data is Guid guid)
        {
            return "'" + guid.ToString("D", CultureInfo.InvariantCulture) + "'";
        }

        if (data is TimeSpan timeSpan)
        {
            return "'" + timeSpan.ToString("c", CultureInfo.InvariantCulture) + "'";
        }

        if (data is DateTime dateTime)
        {
            return "'" + dateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "'";
        }

        if (data is DateTimeOffset dateTimeOffset)
        {
            return "'" + dateTimeOffset.DateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "'";
        }

        if (data is DateOnly dateOnly)
        {
            return "'" + dateOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "'";
        }

        if (data is TimeOnly timeOnly)
        {
            return "'" + timeOnly.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "'";
        }

        if (data is IFormattable formattable
            && data is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal)
        {
            string? formatted = formattable.ToString(null, CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(formatted))
            {
                return formatted;
            }
        }

        return "'" + (data.ToString() ?? string.Empty).Replace("'", "''") + "'";
    }

    /// <summary>
    /// Returns the caret to the editor after an insert triggered elsewhere. Posted so the pointer
    /// gesture that started the insert finishes its own focus handling first (a grid column header
    /// is a focusable button and would otherwise keep keyboard focus).
    /// </summary>
    private void FocusEditorAfterInsert()
    {
        void Focus()
        {
            if (EditorAdapter is { } adapter)
            {
                adapter.Focus();
            }
            else
            {
                SqlEditor?.TextArea?.Focus();
            }
        }

        if (UiThreadInvoker is { } invoke)
        {
            invoke(Focus);
        }
        else
        {
            Focus();
        }
    }

    [ObservableProperty]
    public partial SqlCodeEditor SqlEditor { get; set; }

    /// <summary>
    /// F2: UI-free facade over <see cref="SqlEditor"/>. New document logic should
    /// prefer this over the concrete control so VMs are unit-testable.
    /// Synced in <c>OnSqlEditorChanged</c>; null until the view attaches.
    /// </summary>
    public JustyBase.Editor.IEditorAdapter? EditorAdapter { get; private set; }

    private SqlCodeEditor? _wiredSqlEditor;
    /// <summary>True after first content hydrate (disk load / offline text / empty). Tab switch must not re-load.</summary>
    private bool _contentHydrated;

    private void OnCaretPositionChanged(object? sender, EventArgs e)
    {
        if (ActiveDocumentManager.IsActiveDockable(this) && GetCaretPosition() is { } caret)
        {
            ActiveDocumentManager.AtCharAction?.Invoke(caret);
        }
    }

    private void OnTextAreaGotFocusResults(object? sender, RoutedEventArgs e) =>
        ActiveDocumentManager.ResultsFromActiveTab(this);

    private void OnSqlEditorGotFocus(object? sender, RoutedEventArgs e) =>
        SqlCodeEditorHelpers.LastFocusedEditor = SqlEditor;

    private void DetachSqlEditorHandlers(SqlCodeEditor? editor)
    {
        if (editor is null)
        {
            return;
        }

        if (editor.TextArea is not null)
        {
            editor.TextArea.Caret.PositionChanged -= OnCaretPositionChanged;
            editor.TextArea.GotFocus -= OnTextAreaGotFocusResults;
            editor.TextArea.GotFocus -= OnSqlEditorGotFocus;
        }

        editor.KeyDown -= MarkTabEdited;
        editor.TextChanged -= OnEditorTextChangedForSymbolIndex;
        editor.GotFocus -= OnSqlEditorGotFocus;
        editor.ContolShiftvAction = null!;
        editor.PasteRequestHandler = null;
        editor.GoToLineAsyncAction = null!;
        editor.RenameRequested = null;
        editor.GoToDefinitionRequested = null;
        editor.FindReferencesRequested = null;
        _localInlineCompletion?.Dispose();
        _localInlineCompletion = null;
        CancelSymbolIndexDebounce();
        if (!string.IsNullOrWhiteSpace(FilePath))
        {
            _symbolIndex?.ReleaseDocument(FilePath);
        }
#if AI
        _fimAttachment.Detach();
#endif
    }

    partial void OnSqlEditorChanged(SqlCodeEditor value)
    {
        if (value is null)
        {
            DetachSqlEditorHandlers(_wiredSqlEditor);
            _wiredSqlEditor = null;
            EditorAdapter = null;
            ResetFontStyle = null;
            return;
        }

        SqlCodeEditor editor = value;
        // Dock tab reorder is Remove+Insert on VisibleDockables, which recreates SqlDocumentView
        // even with CacheDocumentTabContent. Preserve live text from the previous editor instance.
        var previous = _wiredSqlEditor;
        string? textToPreserve = null;
        int? caretToPreserve = null;
        int? selectionStartToPreserve = null;
        int? selectionLengthToPreserve = null;
        if (previous is not null && !ReferenceEquals(previous, editor))
        {
            textToPreserve = previous.Text;
            caretToPreserve = previous.CaretOffset;
            selectionStartToPreserve = previous.SelectionStart;
            selectionLengthToPreserve = previous.SelectionLength;
        }

        DetachSqlEditorHandlers(previous);
        _wiredSqlEditor = editor;
        // F2: keep the UI-free adapter in sync for testable logic paths.
        EditorAdapter = new JustyBase.Editor.SqlCodeEditorAdapter(editor);

        // Populate text before Initialize / AttachToEditor so Document.Text assignment does not
        // fire SemanticLineColorizer.WarmCache or NzLinterService.OnTextChanged as a side effect
        // of a non-user edit (tab reorder recreates the editor control).
        var contentWasSet = false;
        if (!_contentHydrated)
        {
            HydrateEditorContent(editor);
            _contentHydrated = true;
            contentWasSet = true;
        }
        else if (textToPreserve is not null)
        {
            TransferEditorContent(editor, textToPreserve, caretToPreserve, selectionStartToPreserve, selectionLengthToPreserve);
            contentWasSet = true;
        }

        var textArea = editor.TextArea;
        if (textArea is not null)
        {
            textArea.Caret.PositionChanged += OnCaretPositionChanged;
            textArea.GotFocus += OnTextAreaGotFocusResults;
            textArea.GotFocus += OnSqlEditorGotFocus;
        }
        editor.KeyDown += MarkTabEdited;
        editor.TextChanged += OnEditorTextChangedForSymbolIndex;
        editor.GotFocus += OnSqlEditorGotFocus;
        editor.ContolShiftvAction = ImportFromClipboardAsync;
        editor.PasteRequestHandler = HandlePasteRequestAsync;
        editor.GoToLineAsyncAction = GoToLineAsyncAction;
        editor.RenameRequested = () => _ = ExecuteRenameAsync();
        editor.GoToDefinitionRequested = () => NavigateSqlSymbol(definitionOnly: true);
        editor.FindReferencesRequested = () => NavigateSqlSymbol(definitionOnly: false);
        _documentDialect = GetCurrentSqlDialect();
        _documentDatabaseType = CurrentDatabaseType;
        var documentUri = $"sql-doc-{Id}";
        editor.Initialize(this, _generalApplicationData, _completionEngine, _parserSchema, _parsingCoordinator, documentUri,
            ensureTableColumns: (database, schema, table) => _linterService?.EnsureTableColumns(database, schema, table),
            dialect: _documentDialect,
            wordListProvider: _wordListProvider,
            connectionNameProvider: () => SelectedConnectionName,
            databaseNameProvider: () => SelectedDatabase,
            completionUsageTracker: _completionUsageTracker);
#if AI
        _fimAttachment.Attach(
            editor,
            () => _generalApplicationData.Config.EnableFimServer,
            () => InlineCompletionController.SnapDebounceMs(
                _generalApplicationData.Config.FimDebounceMs > 0
                    ? _generalApplicationData.Config.FimDebounceMs
                    : InlineCompletionController.DefaultDebounceMs),
            BuildFimSchemaHintProvider(documentUri),
            (ctx, ct) => CompleteLocalInlineAsync(documentUri, ctx, ct),
            () => _generalApplicationData.Config.EnableFimServer
                || _generalApplicationData.Config.EnableLocalInlineCompletion);
#else
        _localInlineCompletion = new InlineCompletionController(
            editor,
            (ctx, ct) => CompleteLocalInlineAsync(documentUri, ctx, ct),
            debounceMs: 400,
            getIsEnabled: () => _generalApplicationData.Config.EnableLocalInlineCompletion,
            completionHost: editor);
        _localInlineCompletion.Attach();
#endif
        _completionEngine?.SetDocumentUri(documentUri);
        if (!string.IsNullOrWhiteSpace(FilePath) && editor.Document is not null)
        {
            _symbolIndex?.IndexDocument(FilePath, editor.Document.Text);
        }
        _linterService?.AttachToEditor(editor, documentUri, _documentDialect, SelectedDatabase, CurrentDatabaseType);
        if (contentWasSet)
        {
            // One intentional pass after attach — text was set before handlers were wired.
            var document = editor.Document;
            if (document is not null && !string.IsNullOrEmpty(document.Text))
            {
                SemanticLineColorizer.ScheduleUpdate(document, documentUri, editor.TextArea.TextView, _documentDialect);
            }

            _linterService?.ForceReanalyze(editor);
        }

        _ = _linterService?.SyncSchemaFromAllConnectionsAsync();

        ApplyEditorChrome(editor);
        ProcessPendingSnippetInsertions(editor);

        ResetFontStyle = () => _messageForUserTools.DispatcherActionInstance(
            () => _uiServices.ResetFontInView(editor, _generalApplicationData.Config.DocumentFontName));
        ResetFontStyle.Invoke();
    }

#if AI
    /// <summary>
    /// Builds the per-document FIM schema-context hook: resolved from the in-memory schema
    /// snapshot + shared parse runtime for this document's URI/dialect, gated by the
    /// FimSchemaContext setting (no database round-trips in the completion hot path).
    /// </summary>
    private Func<string, int, string?>? BuildFimSchemaHintProvider(string documentUri)
    {
        if (_parsingCoordinator is null || _parserSchema is null)
        {
            return null;
        }

        return (text, caret) =>
        {
            var config = _generalApplicationData.Config;
            if (!config.FimSchemaContext)
            {
                return null;
            }

            var maxTokens = Math.Clamp(config.FimSchemaContextMaxTokens <= 0 ? 256 : config.FimSchemaContextMaxTokens, 64, 1024);
            return FimSchemaHintBuilder.Build(
                _parsingCoordinator,
                _parserSchema,
                documentUri,
                _documentDialect,
                text,
                caret,
                maxTokens * JustyBase.Ai.Embedded.Prompting.FimPresets.ApproxCharsPerToken);
        };
    }
#endif

    /// <summary>
    /// Local catalogue-driven ghost text shared by no-AI builds and the FIM fallback.
    /// Runs off the UI thread and never throws into the editor.
    /// </summary>
    private async Task<string?> CompleteLocalInlineAsync(
        string documentUri,
        InlineCompletionContext context,
        CancellationToken cancellationToken)
    {
        if (!_generalApplicationData.Config.EnableLocalInlineCompletion)
        {
            return null;
        }

        try
        {
            var suggestion = await NzInlineSuggestionService.GetSuggestionAsync(
                context.DocumentText,
                context.CaretOffset,
                _parserSchema,
                _documentDialect,
                SelectedDatabase,
                _parsingCoordinator,
                documentUri,
                _completionUsageTracker,
                cancellationToken).ConfigureAwait(false);
            return suggestion?.Text;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private static void TransferEditorContent(
        SqlCodeEditor editor,
        string text,
        int? caretOffset,
        int? selectionStart,
        int? selectionLength)
    {
        if (!string.Equals(editor.Document.Text, text, StringComparison.Ordinal))
        {
            editor.Document.Text = text;
        }

        var length = editor.Document.TextLength;
        if (selectionStart is int start && selectionLength is int selLen)
        {
            start = Math.Clamp(start, 0, length);
            selLen = Math.Clamp(selLen, 0, length - start);
            editor.Select(start, selLen);
        }

        if (caretOffset is int caret)
        {
            editor.CaretOffset = Math.Clamp(caret, 0, length);
        }
    }

    private void HydrateEditorContent(SqlCodeEditor editor)
    {
        if (!_stopReloadFileOnSaving
            && !string.IsNullOrWhiteSpace(FilePath)
            && File.Exists(FilePath))
        {
            TryDetectFileFormat(FilePath);
            _interactionServices.LoadEditorFromFile(editor, FilePath, SelectConnectionFromContext);
            RecordLocalHistory(FilePath, editor.Document.Text, "open");
            return;
        }

        if (_generalApplicationData.TryGetDocumentById(Id, out var offlineTabData)
            && offlineTabData.SqlText is not null)
        {
            editor.Document.Text = offlineTabData.SqlText;
        }
    }

    private void ApplyEditorChrome(SqlCodeEditor editor)
    {
        _interactionServices.ApplyEditorChrome(editor, FilePath, TxtPreview, SelectConnectionFromContext);
    }

    private void TryDetectFileFormat(string path)
    {
        try
        {
            _fileFormat = SafeFileWriter.Read(path).Format;
            OnPropertyChanged(nameof(FileFormat));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
        }
    }

    private void RecordLocalHistory(string path, string text, string reason)
    {
        if (_localHistoryService is null || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        BackgroundWork.Track(
            _localHistoryService.RecordAsync(path, text, reason),
            $"local history ({reason}): {Path.GetFileName(path)}");
    }


    private void MarkTabEdited(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.LeftCtrl || Title.EndsWith('*'))
        {
            return;
        }
        Title += "*";
    }

    /// <summary>
    /// Keeps the workspace symbol index close to the live buffer: unsaved edits
    /// reach Quick Open after a short idle, without re-tokenizing on every key.
    /// </summary>
    private void OnEditorTextChangedForSymbolIndex(object? sender, EventArgs e)
    {
        if (_symbolIndex is null
            || sender is not SqlCodeEditor editor
            || string.IsNullOrWhiteSpace(FilePath))
        {
            return;
        }

        ScheduleSymbolIndex(FilePath, editor.Text);
    }

    private void ScheduleSymbolIndex(string path, string text)
    {
        var cts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _symbolIndexDebounce, cts);
        previous?.Cancel();
        _ = IndexDocumentAfterDelayAsync(path, text, cts);
    }

    private async Task IndexDocumentAfterDelayAsync(
        string path,
        string text,
        CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(SymbolIndexDebounceDelay, cts.Token).ConfigureAwait(false);
            _symbolIndex?.IndexDocument(path, text);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer edit.
        }
        finally
        {
            Interlocked.CompareExchange(ref _symbolIndexDebounce, null, cts);
            cts.Dispose();
        }
    }

    private void CancelSymbolIndexDebounce()
    {
        var cts = Interlocked.Exchange(ref _symbolIndexDebounce, null);
        if (cts is null)
        {
            return;
        }

        cts.Cancel();
        cts.Dispose();
    }

    private async Task<int> GoToLineAsyncAction()
    {
        var lineNumber = await _messageForUserTools.ShowAskForFileNameDialogAsync(gotoLine: true);
        _ = int.TryParse(lineNumber, out var res);
        return res;
    }

    private async Task ExecuteRenameAsync()
    {
        var editor = SqlEditor;
        if (editor?.Document is null)
            return;

        var text = editor.Document.Text;
        var offset = editor.CaretOffset;

        var renameInfo = NzRenameService.GetRenameInfo(text, offset);
        if (renameInfo is null)
            return;

        var newName = await _messageForUserTools.ShowAskForFileNameDialogAsync(isRename: true);
        if (string.IsNullOrWhiteSpace(newName))
            return;

        if (!NzRenameService.IsValidIdentifier(newName))
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance(
                $"'{newName}' is not a valid identifier.", "Invalid Name");
            return;
        }

        var edits = NzRenameService.GetRenameEdits(text, offset, newName);
        if (edits is null || edits.Count == 0)
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance(
                "Rename blocked: the new name would capture another symbol or cannot be written safely in this dialect.",
                "Rename");
            return;
        }

        var newText = text;
        foreach (var edit in edits.OrderByDescending(static edit => edit.StartOffset))
        {
            if (edit.StartOffset < 0 || edit.EndOffset > newText.Length || edit.StartOffset > edit.EndOffset)
            {
                continue;
            }

            newText = newText[..edit.StartOffset] + edit.NewText + newText[edit.EndOffset..];
        }

        if (newText == text)
            return;

        editor.Document.Text = newText;
        editor.CaretOffset = Math.Clamp(
            edits[0].StartOffset + edits[0].NewText.Length, 0, newText.Length);
    }

    private void NavigateSqlSymbol(bool definitionOnly)
    {
        var editor = SqlEditor;
        if (editor?.Document is null)
            return;

        var text = editor.Document.Text;
        var offset = editor.CaretOffset;
        var symbol = NzSymbolService.GetSymbol(text, offset);
        if (symbol is null || symbol.Occurrences.Count == 0)
        {
            if (definitionOnly)
            {
                NavigateWorkspaceDefinition(text, offset);
            }

            return;
        }

        if (definitionOnly)
        {
            var definition = symbol.Occurrences.FirstOrDefault(o => o.IsDefinition)
                ?? symbol.Occurrences[0];
            MoveCaretToOffset(editor, definition.StartAbsolute);
            return;
        }

        var references = symbol.Occurrences
            .OrderBy(o => o.StartAbsolute)
            .ToList();

        if (_lastReferenceOccurrences.Count == 0
            || !ReferenceSetsEqual(_lastReferenceOccurrences, references))
        {
            _lastReferenceOccurrences = references;
            _referenceNavigateIndex = 0;
        }
        else
        {
            _referenceNavigateIndex = (_referenceNavigateIndex + 1) % references.Count;
        }

        var target = references[_referenceNavigateIndex];
        MoveCaretToOffset(editor, target.StartAbsolute);
        editor.Select(target.StartAbsolute, Math.Max(1, target.EndAbsolute - target.StartAbsolute));
    }

    /// <summary>
    /// Cross-file Go to Definition fallback: resolves the identifier under the
    /// caret against CREATE object/CTE/alias definitions in the workspace index.
    /// </summary>
    private void NavigateWorkspaceDefinition(string text, int offset)
    {
        if (_symbolIndex is null)
        {
            return;
        }

        if (GetIdentifierAt(text, offset) is not { } identifier)
        {
            return;
        }

        var definitions = _symbolIndex.FindDefinitions(identifier.Name);
        if (definitions.Count == 0)
        {
            return;
        }

        if (definitions.Count > 1)
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance(
                $"{definitions.Count} definitions of '{identifier.Name}' were found. Use Quick Open (Ctrl+P, @{identifier.Name}) to choose one.",
                "Go to Definition");
            return;
        }

        SqlIndexedSymbol definition = definitions[0];
        ActiveDocumentManager.OpenFileAtPosition(definition.FilePath, definition.Line, definition.Column);
    }

    /// <summary>
    /// Identifier under or immediately before <paramref name="offset"/>; for a
    /// qualified path only the final segment is returned. Plain SQL identifiers.
    /// </summary>
    internal static (string Name, int Start, int End)? GetIdentifierAt(string text, int offset)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        int probe = Math.Clamp(offset, 0, text.Length);
        if (probe < text.Length && IsSqlIdentifierChar(text[probe]))
        {
            // Caret inside the word: probe is the first character.
        }
        else if (probe > 0 && IsSqlIdentifierChar(text[probe - 1]))
        {
            probe--;
        }
        else
        {
            return null;
        }

        int start = probe;
        while (start > 0 && IsSqlIdentifierChar(text[start - 1]))
        {
            start--;
        }

        int end = probe;
        while (end < text.Length && IsSqlIdentifierChar(text[end]))
        {
            end++;
        }

        return end > start ? (text[start..end], start, end) : null;
    }

    private static bool IsSqlIdentifierChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    private static bool ReferenceSetsEqual(
        IReadOnlyList<SymbolOccurrence> left,
        List<SymbolOccurrence> right)
    {
        if (left.Count != right.Count)
            return false;

        for (var i = 0; i < left.Count; i++)
        {
            if (left[i].StartAbsolute != right[i].StartAbsolute
                || left[i].EndAbsolute != right[i].EndAbsolute)
                return false;
        }

        return true;
    }

    private static void MoveCaretToOffset(SqlCodeEditor editor, int offset)
    {
        editor.CaretOffset = Math.Clamp(offset, 0, editor.Document.TextLength);
        editor.TextArea.Caret.BringCaretToView();
    }

    private async Task CopyWithFormats()
    {
        await _uiServices.CopySelectionWithFormatsAsync(SqlEditor);
    }

    private string GetTile()
    {
        return Title;
    }

    public bool TxtPreview { get; set; }

    [ObservableProperty]
    public partial bool ShowDetails { get; set; }

    public ObservableCollection<string> DatabasesList => SelectedConnectionIndex == -1 || SelectedConnectionIndex >= SqlDocumentViewModelHelper.ConnectionsList.Count
        ? [] :
        SqlDocumentViewModelHelper.ConnectionsList[SelectedConnectionIndex].DatabaseList;


    public ICommand CutCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand CopyWithFormatsCommand { get; }
    public ICommand PasteCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }

    [RelayCommand]
#if AI
    private async Task SendToAiChatAsync()
    {
        if (!_generalApplicationData.Config.EnableAiChat)
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance(
                "AI Chat is disabled. Enable it in Preferences → AI Chat.",
                "AI Chat");
            return;
        }

        // F1: prefer DI navigator; fall back to ServiceLocator for legacy manual constructions.
        if (_aiChatNavigator is not null)
        {
            await _aiChatNavigator.SendToAiChatAsync();
            return;
        }

        var aiChatVm = Program.ServiceProvider?.GetService<AiChatViewModel>();
        if (aiChatVm is not null)
            await aiChatVm.SendToAiChatAsync();
    }
#else
    private Task SendToAiChatAsync()
    {
        _messageForUserTools.ShowSimpleMessageBoxInstance(
            "AI Chat is not available in this build.",
            "AI Chat");
        return Task.CompletedTask;
    }
#endif

    [RelayCommand]
    private async Task ImportFromClipboardAsync()
    {
        var clipboard = _uiServices.GetClipboard();
        if (clipboard is null)
        {
            return;
        }

        await _interactionServices.ImportFromClipboardAsync(
            clipboard,
            _generalApplicationData,
            SelectedConnectionName,
            SelectedDatabase,
            AddLogMessage,
            InsertTextRequest);
    }

    private async Task PasteFromClipboardAsync()
    {
        if (SqlEditor is not null)
        {
            await SqlEditor.PasteAsync();
            return;
        }

        EditorAdapter?.Paste();
    }

    /// <summary>
    /// Offered tabular clipboard data before the editor inserts it. Returning false lets the
    /// editor perform the normal text paste; true means the import flow (or cancel) handled it.
    /// </summary>
    private async Task<bool> HandlePasteRequestAsync(string text)
    {
        TabularPasteInfo? info = TabularPasteDetector.Detect(text);
        if (info is null)
        {
            return false;
        }

        TabularPasteChoice choice = await _uiServices.ShowTabularPastePromptAsync(
            $"The clipboard contains {TabularPasteDetector.Describe(info.Value)}. " +
            "Import it into a new table instead of pasting it as SQL?");

        switch (choice)
        {
            case TabularPasteChoice.ImportData:
                await _interactionServices.ImportPastedTextAsync(
                    text,
                    SelectedConnectionName,
                    SelectedDatabase);
                return true;

            case TabularPasteChoice.PasteAsText:
                return false;

            default:
                return true;
        }
    }

    /// <summary>Runs after Dock has made this document the active tab.</summary>
    public void OnActivated()
    {
        _uiServices.FocusEditorOnSelectedTab(SqlEditor);
    }

    public override void OnSelected()
    {
        base.OnSelected();
    }

    [RelayCommand]
    private async Task AbortSqlAsync()
    {
        // Show the cancelling state immediately, but do NOT reset running counters
        // or re-enable Run here: the running execution owns completion
        // (CompleteRunLifecycle + ReturnPhase in RunSqlAsync) and fires only after
        // the backend has actually unwound. On Netezza the server-side abort and
        // reader drain can take seconds; re-enabling Run early lets a new query
        // hit the still-active previous operation on the same connection.
        AddLogMessage("Aborting running query…", LogMessageType.inProgress, DateTime.Now, SelectedConnectionName);
        await _executionServices.ExecutionStateService.AbortAllAsync();
    }

    private async Task<string?> GetPathFromUser(string? ft, string? pattern, string? defaultExtension)
    {
        return await _uiServices.PickSavePathAsync(ft, pattern, defaultExtension);
    }

    private void AddLogMesage(LogMessage logItem)
    {
        LogItems?.Add(logItem);
        _logToolViewModel.AddLog(logItem);
    }


    private async Task ExpandTo(string[] toExpandPath)
    {
        DbSchemaViewModel? dbChemaViewModel = Factory?.Find(a => a is DbSchemaViewModel).FirstOrDefault() as DbSchemaViewModel;
        if (dbChemaViewModel is not null)
        {
            await dbChemaViewModel.ExpandToNodeFull(toExpandPath);
        }
    }

    public bool HasFileOnDisk => !string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath);

    public string? FilePath
    {
        get;
        set
        {
            if (!SetProperty(ref field, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasFileOnDisk));
            ShowInExplorerCommand.NotifyCanExecuteChanged();
            CopyFullFilePathCommand.NotifyCanExecuteChanged();
            var editor = SqlEditor;
            if (editor is null)
            {
                _interactionServices.MakeWatcher(FilePath);
                return;
            }

            if (_stopReloadFileOnSaving)
            {
                _interactionServices.MakeWatcher(FilePath);
                return;
            }

            // Path change before first hydrate (or after explicit Open resets hydration).
            if (!_contentHydrated)
            {
                HydrateEditorContent(editor);
                _contentHydrated = true;
            }

            ApplyEditorChrome(editor);
        }
    }

    private bool _stopReloadFileOnSaving;

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        string? filepath = await _uiServices.PickOpenSqlFilePathAsync();
        if (string.IsNullOrWhiteSpace(filepath))
        {
            return;
        }

        // Always open/focus via the dock manager. Never mutate this VM — HotKey may fire on a
        // cached inactive SqlDocumentView (CacheDocumentTabContent) while another tab is active.
        // Already-open paths are reused and activated; new files insert after the active tab.
        ActiveDocumentManager.AddNewDocumentFromFile([filepath]);
    }

    [RelayCommand]
    private async Task SaveFileAsync(string? option)
    {
        var editor = SqlEditor;
        if (editor is null)
        {
            return;
        }

        string? fileFullPath = FilePath;
        if (FilePath is null || option == "SaveAs")
        {
            fileFullPath = await _uiServices.PickSaveSqlFilePathAsync();
        }

        if (string.IsNullOrWhiteSpace(fileFullPath))
        {
            return;
        }

        _interactionServices.EnableRaisingEvents = false;
        string textToSave = editor.Document.Text;
        TextFileFormat format;
        try
        {
            bool sameTarget = string.Equals(FilePath, fileFullPath, StringComparison.Ordinal);
            format = sameTarget
                ? _fileFormat ?? (File.Exists(fileFullPath)
                    ? SafeFileWriter.Read(fileFullPath).Format
                    : TextFileFormat.Default)
                : File.Exists(fileFullPath)
                    ? SafeFileWriter.Read(fileFullPath).Format
                    : TextFileFormat.Default;

            await SafeFileWriter.WriteAsync(fileFullPath, textToSave, format).ConfigureAwait(true);
            _fileFormat = format;
            OnPropertyChanged(nameof(FileFormat));
            RecordLocalHistory(fileFullPath, textToSave, "save");
            _symbolIndex?.IndexDocument(fileFullPath, textToSave);
        }
        catch (ReadOnlyFileException)
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance(
                $"The file is read-only and was not saved:\n{fileFullPath}",
                "Save");
            if (File.Exists(fileFullPath))
            {
                _interactionServices.EnableRaisingEvents = true;
            }
            return;
        }
        catch (Exception ex)
        {
            _simpleLogger.LogAndShowError(ex, _messageForUserTools);
            if (File.Exists(fileFullPath))
            {
                _interactionServices.EnableRaisingEvents = true;
            }
            return;
        }

        Title = Path.GetFileName(fileFullPath);
        RefreshTitleSafetyPrefix();

        if (!string.Equals(FilePath, fileFullPath, StringComparison.Ordinal))
        {
            _stopReloadFileOnSaving = true;
            FilePath = fileFullPath;
            _stopReloadFileOnSaving = false;
        }

        if (File.Exists(fileFullPath))
        {
            _interactionServices.EnableRaisingEvents = true;
        }
    }

    /// <summary>Bookmark storage key: the file path, or a session-only untitled key.</summary>
    public string? BookmarkKey => !string.IsNullOrWhiteSpace(FilePath)
        ? FilePath
        : Id is { Length: > 0 } id ? BookmarkService.UntitledKeyPrefix + id : null;

    public BookmarkService? Bookmarks => _bookmarks;

    public override bool OnClose()
    {
        if (!base.OnClose())
        {
            return false;
        }

        // An unsaved document's key cannot be resolved after close (or save), so drop
        // its bookmarks instead of leaving entries that always fail to open.
        if (BookmarkService.IsUntitledKey(BookmarkKey))
        {
            _bookmarks?.RemoveAll(BookmarkKey);
        }

        return true;
    }

    public bool IsBookmarkedLine(int line) =>
        _bookmarks?.IsBookmarked(BookmarkKey, line) ?? false;

    [RelayCommand]
    private void ToggleBookmark()
    {
        if (_bookmarks is null || SqlEditor?.TextArea is null)
        {
            return;
        }

        int line = SqlEditor.TextArea.Caret.Line;
        if (line >= 1)
        {
            _bookmarks.Toggle(BookmarkKey, line);
            SqlEditor.RefreshBookmarkMargin();
        }
    }

    [RelayCommand]
    private void NextBookmark()
    {
        if (_bookmarks is null || SqlEditor?.TextArea is null)
        {
            return;
        }

        int target = _bookmarks.NextLine(BookmarkKey, SqlEditor.TextArea.Caret.Line);
        if (target > 0)
        {
            GotoBookmarkLine(target);
        }
    }

    [RelayCommand]
    private void PreviousBookmark()
    {
        if (_bookmarks is null || SqlEditor?.TextArea is null)
        {
            return;
        }

        int target = _bookmarks.PreviousLine(BookmarkKey, SqlEditor.TextArea.Caret.Line);
        if (target > 0)
        {
            GotoBookmarkLine(target);
        }
    }

    private void GotoBookmarkLine(int line)
    {
        if (SqlEditor?.TextArea is not { } textArea || line < 1 || line > SqlEditor.LineCount)
        {
            return;
        }

        textArea.Caret.Line = line;
        textArea.Caret.Column = 1;
        textArea.Caret.BringCaretToView();
        SqlEditor.Focus();
    }

    [RelayCommand]
    private async Task ShowLocalHistoryAsync()
    {
        if (_localHistoryService is null || _localHistoryDialogs is null)
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance(
                "Local History is not available in this build.",
                "Local History");
            return;
        }

        if (string.IsNullOrWhiteSpace(FilePath))
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance(
                "Save the document first; Local History records files on disk.",
                "Local History");
            return;
        }

        try
        {
            await _localHistoryDialogs.ShowAsync(
                FilePath,
                restoredText =>
                {
                    if (SqlEditor?.Document is not { } document)
                    {
                        return;
                    }

                    document.Text = restoredText;
                    RemoveAsterixFromTitleFromDocumentVM();
                    _symbolIndex?.IndexDocument(FilePath!, restoredText);
                },
                getCurrentText: () => EditorAdapter?.Text ?? SqlEditor?.Text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _simpleLogger.LogAndShowError(ex, _messageForUserTools);
        }
    }

    [RelayCommand]
    private async Task RunActionAsync(string? actionId)
    {
        if (_actions is null || string.IsNullOrWhiteSpace(actionId))
        {
            return;
        }

        try
        {
            await _actions.RunAsync(actionId, new ActionContext(this));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _simpleLogger.LogAndShowError(ex, _messageForUserTools);
        }
    }

    public string SaveShortcutText => ToolTipFor("save", SqlDocumentActions.Save, "Ctrl+S");
    public string SaveAsShortcutText => ToolTipFor("save as", SqlDocumentActions.SaveAs, "Ctrl+Shift+S");
    public string RunShortcutText => ToolTipFor("run query", SqlDocumentActions.RunSql, "F5");
    public string FormatShortcutText => ToolTipFor("format document", SqlDocumentActions.FormatSql, "Ctrl+Alt+F");
    public string CommentShortcutText => ToolTipFor("comment selected lines", SqlDocumentActions.CommentLines, "Ctrl+Oem2");
    public string LocalHistoryShortcutText => ToolTipFor("local history", SqlDocumentActions.LocalHistory, "Ctrl+Alt+H");

    public string? SaveShortcut => _keymap?.GetGesture(SqlDocumentActions.Save);
    public string? SaveAsShortcut => _keymap?.GetGesture(SqlDocumentActions.SaveAs);
    public string? LocalHistoryShortcut => _keymap?.GetGesture(SqlDocumentActions.LocalHistory);

    private string ToolTipFor(string label, string actionId, string fallback)
    {
        if (_keymap is null)
        {
            return $"{label} ({fallback})";
        }

        string? gesture = _keymap.GetGesture(actionId);
        // A null gesture with a keymap present means the action was deliberately unbound.
        return gesture is null ? label : $"{label} ({gesture})";
    }

    private void OnKeymapChanged(object? sender, EventArgs e)
        => _ = JustyBase.Helpers.UiThreadMarshal.InvokeAsync(RaiseShortcutProperties);

    private void RaiseShortcutProperties()
    {
        OnPropertyChanged(nameof(SaveShortcutText));
        OnPropertyChanged(nameof(SaveAsShortcutText));
        OnPropertyChanged(nameof(RunShortcutText));
        OnPropertyChanged(nameof(FormatShortcutText));
        OnPropertyChanged(nameof(CommentShortcutText));
        OnPropertyChanged(nameof(LocalHistoryShortcutText));
        OnPropertyChanged(nameof(SaveShortcut));
        OnPropertyChanged(nameof(SaveAsShortcut));
        OnPropertyChanged(nameof(LocalHistoryShortcut));
    }

    public string TitleFromDocumentVm => Title;

    public void RemoveAsterixFromTitleFromDocumentVM()
    {
        if (Title?.EndsWith('*') == true && (Title.Length > 1))
        {
            Title = Title[..^1] ?? "NO TITLE FOUND !";
        }
    }

    public void DoCleanup()
    {
        if (_keymap is not null)
        {
            _keymap.Changed -= OnKeymapChanged;
        }
        SharedCleanup();
    }

    public Action<FileChangedInfo>? OnFileChangedExternal
    {
        get => _interactionServices.OnFileChangedExternal;
        set => _interactionServices.OnFileChangedExternal = value;
    }
    public Action<FileChangedInfo>? OnFileChangedExternalDispatcher
    {
        get => _interactionServices.OnFileChangedExternalDispatcher;
        set => _interactionServices.OnFileChangedExternalDispatcher = value;
    }
    public Action<Action>? UiThreadInvoker
    {
        get => _interactionServices.UiThreadInvoker;
        set => _interactionServices.UiThreadInvoker = value;
    }
    public Func<string>? GetCurrentTextFunc
    {
        get => _interactionServices.GetCurrentTextFunc;
        set => _interactionServices.GetCurrentTextFunc = value;
    }
    public Func<Task<string>>? GetCurrentTextDispatcherFunc
    {
        get => _interactionServices.GetCurrentTextDispatcherFunc;
        set => _interactionServices.GetCurrentTextDispatcherFunc = value;
    }
    public ObservableCollection<ConnectionItem> ConnectionsList { get; set; } = [];
    public void RefreshConnectionList()
    {
        string selectedName = SelectedConnectionIndex >= 0 && SelectedConnectionIndex < ConnectionsList.Count
            ? ConnectionsList[SelectedConnectionIndex].Name
            : string.Empty;
        string selectedDatabase = SelectedDatabase;

        if (!string.IsNullOrEmpty(selectedName))
        {
            // The saved connection may have new credentials/server/safety mode;
            // drop the old physical connection so the next run reconnects.
            _executionServices.ConnectionManager.CloseConnection();
        }

        ConnectionsList.Clear();
        foreach (var item in SqlDocumentViewModelHelper.ConnectionsList)
        {
            ConnectionsList.Add(item);
        }

        int index = -1;
        if (!string.IsNullOrEmpty(selectedName))
        {
            for (int i = 0; i < ConnectionsList.Count; i++)
            {
                if (string.Equals(ConnectionsList[i].Name, selectedName, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }

        if (_selectedConnectionIndex != index)
        {
            _selectedConnectionIndex = index;
            OnPropertyChanged(nameof(SelectedConnectionIndex));
        }

        OnPropertyChanged(nameof(DatabasesList));
        if (index >= 0 && !string.IsNullOrEmpty(selectedDatabase))
        {
            SelectedDatabase = selectedDatabase;
        }

        RefreshConnectionSafetyBadge();
        RefreshTitleSafetyPrefix();
        UpdateDocumentDialect();
    }

    public Action<object, bool>? InsertTextAction { get; set; }

    [ObservableProperty]
    public partial bool WordWrap { get; set; }
    [ObservableProperty]
    public partial int FontSize { get; set; } = ISomeEditorOptions.DEFAULT_DOCUMENT_FONT_SIZE;

    public Action? ResetFontStyle { get; set; }

    [ObservableProperty]
    public partial string SqlGroup { get; set; } = "General";

    /// <summary>The caret position for the status bar and other readers; null until the editor exists.</summary>
    public CaretPositionInfo? GetCaretPosition()
    {
        if (SqlEditor?.TextArea?.Caret is not { } caret)
        {
            return null;
        }

        return new CaretPositionInfo(caret.Offset, caret.Line, caret.Column);
    }

    public List<MenuItemForCurrentOptions> CurrentOptionsList { get; init; } = [];

    public ICommand? CommentLinesCommand { get; set; }
    public ICommand? RenameCommand { get; set; }

    private void VmSharedPreparation()
    {
        CommentLinesCommand = new RelayCommand(() => EditorHelpers.CommentSelectedLines(SqlEditor));
        RenameCommand = new AsyncRelayCommand(ExecuteRenameAsync);
        LogItems = [];

        if (string.IsNullOrEmpty(SelectedDatabase))
        {
            SelectedConnectionIndexAdditionalLogic(SelectedConnectionIndex);
        }

        CurrentOptionsList.Clear();
        string[] optionHeaders =
        [
            SqlDocumentViewModelHelper.CurrentOptionsListDROP,
            SqlDocumentViewModelHelper.CurrentOptionsListDDL,
            SqlDocumentViewModelHelper.CurrentOptionsListRECREATE,
            SqlDocumentViewModelHelper.CurrentOptionsListRENAME,
            SqlDocumentViewModelHelper.CurrentOptionsListJUMP_TO,
            SqlDocumentViewModelHelper.CurrentOptionsListCREATE_FROM,
            SqlDocumentViewModelHelper.CurrentOptionsListGROOM,
            SqlDocumentViewModelHelper.CurrentOptionsListSELECT
        ];
        foreach (var optionHeader in optionHeaders)
        {
            AddCurrentOption(optionHeader);
        }
    }

    private void AddCurrentOption(string optionHeader)
    {
        CurrentOptionsList.Add(new MenuItemForCurrentOptions()
        {
            OptionHeader = optionHeader,
            OptionCommand = new AsyncRelayCommand<string>(o => GetFunctionForClickedItem(o ?? string.Empty))
        });
    }

    public async Task JumpToSelectedItem()
    {
        await GetFunctionForClickedItem(SqlDocumentViewModelHelper.CurrentOptionsListJUMP_TO);
    }
    public async Task DropSelectedItem()
    {
        await GetFunctionForClickedItem(SqlDocumentViewModelHelper.CurrentOptionsListDROP);
    }
    public async Task RenameSelectedItem()
    {
        await GetFunctionForClickedItem(SqlDocumentViewModelHelper.CurrentOptionsListRENAME);
    }
    public async Task GroomSelectedItem()
    {
        await RunMaintenanceWizardAsync(NetezzaMaintenanceDialogKind.Groom, SqlDocumentViewModelHelper.CurrentOptionsListGROOM);
    }
    public async Task GenerateStatsSelectedItem()
    {
        await RunMaintenanceWizardAsync(NetezzaMaintenanceDialogKind.GenerateStats, SqlDocumentViewModelHelper.CurrentOptionsListSTATS);
    }
    public async Task RecreateSelectedItem()
    {
        await GetFunctionForClickedItem(SqlDocumentViewModelHelper.CurrentOptionsListRECREATE);
    }
    public async Task DdlSelectedItem()
    {
        await GetFunctionForClickedItem(SqlDocumentViewModelHelper.CurrentOptionsListDDL);
    }
    public async Task CreateFromSelectedItem()
    {
        await GetFunctionForClickedItem(SqlDocumentViewModelHelper.CurrentOptionsListCREATE_FROM);
    }
    public async Task SelectSelectedItem()
    {
        await GetFunctionForClickedItem(SqlDocumentViewModelHelper.CurrentOptionsListSELECT);
    }

    private async Task GetFunctionForClickedItem(string optionName)
    {
        string tappedWord = this.SqlEditor.GetTappedWord();

        var result = await _interactionServices.ExecuteObjectActionAsync(
            optionName,
            tappedWord,
            SelectedConnectionName,
            SelectedDatabase,
            _databaseService);

        if (result.ShowWarningNoConnection)
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance("Please make connection to database");
            return;
        }

        if (result.UpdatedDatabaseService != null)
        {
            _databaseService = result.UpdatedDatabaseService;
        }

        if (result.PathToExpand != null && result.PathToExpand.Length > 0)
        {
            await ExpandTo(result.PathToExpand);
        }

        if (!string.IsNullOrWhiteSpace(result.TextToInsert))
        {
            SqlEditor.InsertTextToPrevLineAndSelect(result.TextToInsert);
        }
    }

    private async Task RunMaintenanceWizardAsync(NetezzaMaintenanceDialogKind kind, string fallbackOption)
    {
        string tappedWord = SqlEditor.GetTappedWord();
        if (string.IsNullOrWhiteSpace(tappedWord))
        {
            await GetFunctionForClickedItem(fallbackOption);
            return;
        }

        if (_netezzaMaintenanceDialogService is not null)
        {
            var sql = await _netezzaMaintenanceDialogService.ShowAsync(kind, tappedWord.Trim());
            if (!string.IsNullOrWhiteSpace(sql))
            {
                SqlEditor.InsertTextToPrevLineAndSelect(sql);
            }
            return;
        }

        await GetFunctionForClickedItem(fallbackOption);
    }

    public async Task ImportFromFilePath(string path)
    {
        await _interactionServices.ImportFromFilePathAsync(
            path,
            SelectedConnectionName,
            InsertTextRequest);
    }

    public string SelectedConnectionName => SelectedConnectionIndex < 0 || SelectedConnectionIndex >= SqlDocumentViewModelHelper.ConnectionsList.Count ? "" : SqlDocumentViewModelHelper.ConnectionsList[SelectedConnectionIndex].Name;

    public bool TrySetConnection(string name)
    {
        for (int i = 0; i < SqlDocumentViewModelHelper.ConnectionsList.Count; i++)
        {
            if (SqlDocumentViewModelHelper.ConnectionsList[i].Name == name)
            {
                SelectedConnectionIndex = i;
                return true;
            }
        }
        return false;
    }

    [RelayCommand]
    private void ReplaceVariable()
    {
        SqlEditor.ReplaceVariable();
    }

    [RelayCommand]

    private async Task PasteAsInAsync(string pasteType)
    {
        string? clipboardText = await _interactionServices.GetClipboardTextAsync();
        if (string.IsNullOrWhiteSpace(clipboardText))
        {
            return;
        }

        IsReadOnly = true;
        try
        {
            string result = _interactionServices.BuildPasteAsIn(pasteType, clipboardText.Trim());
            SqlEditor?.Document.Insert(SqlEditor.CaretOffset, result);
        }
        finally
        {
            IsReadOnly = false;
        }
    }

    [RelayCommand]
    private async Task PastClipAsSelectUnionAsync()
    {
        IsReadOnly = true;
        try
        {
            string? clipboardText = await _interactionServices.GetClipboardTextAsync();
            if (string.IsNullOrWhiteSpace(clipboardText))
            {
                _messageForUserTools.ShowSimpleMessageBoxInstance("clipboard is empty");
                return;
            }

            string result = _interactionServices.BuildSelectUnionFromClipboard(clipboardText);
            if (string.IsNullOrEmpty(result))
            {
                return;
            }

            SqlEditor.Document.Insert(SqlEditor.TextArea.Caret.Offset, result);
        }
        finally
        {
            IsReadOnly = false;
        }
    }

    public bool ShowDetailsButtonX => _generalApplicationData.Config.ShowDetailsButton;

#if AI
    public bool IsAiChatEnabled => _generalApplicationData.Config.EnableAiChat;
#else
    public bool IsAiChatEnabled => false;
#endif


    [ObservableProperty]
    public partial string SelectedDatabase { get; set; }

    partial void OnSelectedDatabaseChanged(string value)
    {
        _linterService?.SetActiveDatabase(value, $"sql-doc-{Id}");
    }

    private int _selectedConnectionIndex;

    public int SelectedConnectionIndex
    {
        get => _selectedConnectionIndex;
        set
        {
            if (_selectedConnectionIndex != value)
            {
                _executionServices.ConnectionManager.CloseConnection();
            }
            SelectedConnectionIndexAdditionalLogic(value);
        }
    }

    public void SelectedConnectionIndexAdditionalLogic(int value1)
    {
        if (value1 >= 0 && value1 < SqlDocumentViewModelHelper.ConnectionsList.Count)
        {
            SetProperty(ref _selectedConnectionIndex, value1, nameof(SelectedConnectionIndex));
        }
        OnPropertyChanged(nameof(DatabasesList));
        RefreshConnectionSafetyBadge();
        RefreshTitleSafetyPrefix();
        if (SelectedConnectionIndex >= 0 && SelectedConnectionIndex < SqlDocumentViewModelHelper.ConnectionsList.Count)
        {
            SelectedDatabase = SqlDocumentViewModelHelper.ConnectionsList[SelectedConnectionIndex].DefaultDatabase;
        }

        UpdateDocumentDialect();
        _ = _linterService?.SyncSchemaFromAllConnectionsAsync();
    }

    /// <summary>Engine of the selected connection, or NotSupportedDatabase when none is selected.</summary>
    public DatabaseTypeEnum CurrentDatabaseType
        => SelectedConnectionIndex >= 0 && SelectedConnectionIndex < ConnectionsList.Count
            ? ConnectionsList[SelectedConnectionIndex].DatabaseType
            : DatabaseTypeEnum.NotSupportedDatabase;

    /// <summary>
    /// Resolves the SQL dialect of the currently selected connection
    /// (native dialect for Db2, Oracle, PostgreSQL, MySQL, SQLite and Access;
    /// PostgreSQL is used as the DuckDB approximation).
    /// </summary>
    private SqlDialect GetCurrentSqlDialect()
    {
        if (SelectedConnectionIndex >= 0 && SelectedConnectionIndex < ConnectionsList.Count)
        {
            return SqlDialectResolver.ForDatabaseType(ConnectionsList[SelectedConnectionIndex].DatabaseType);
        }

        return SqlDialect.Netezza;
    }

    /// <summary>
    /// Propagates a connection-change dialect switch to the editor (completion,
    /// hover, semantic coloring) and the attached linter.
    /// </summary>
    private void UpdateDocumentDialect()
    {
        SqlDialect dialect = GetCurrentSqlDialect();
        DatabaseTypeEnum databaseType = CurrentDatabaseType;
        // PostgreSQL and DuckDB share the PostgreSQL dialect, so the engine type
        // must be tracked independently to refresh the diagnostic source label.
        if (_documentDialect == dialect && _documentDatabaseType == databaseType)
            return;

        bool dialectChanged = _documentDialect != dialect;
        _documentDialect = dialect;
        _documentDatabaseType = databaseType;
        if (SqlEditor is null)
            return;

        if (dialectChanged)
        {
            SqlEditor.SetSqlDialect(dialect);
        }
        _linterService?.AttachToEditor(SqlEditor, $"sql-doc-{Id}", dialect, SelectedDatabase, databaseType);
    }

    [ObservableProperty]
    public partial bool SingleCommand { get; set; } = false;

    [ObservableProperty]
    public partial bool ContinueOnError { get; set; }


    [ObservableProperty]
    public partial bool KeepConnectionOpen { get; set; } = true;

    partial void OnKeepConnectionOpenChanged(bool value)
    {
        if (KeepConnectionOpen) return;
        _executionServices.ConnectionManager.CloseConnection();
    }



    [ObservableProperty]
    public partial bool IsReadOnly { get; set; }

    [ObservableProperty]
    public partial bool DoPooling { get; set; }

    private object Evaluate(string expression)
    {
        object result = _sqlVariableProcessor.ReplaceSessionVariables(expression);
        try
        {
            using var tableToCompute = new DataTable();
            result = tableToCompute.Compute(expression, "");
        }
        catch (EvaluateException ex)
        {
            // Expression evaluation failed - return the variable-replaced result
            _simpleLogger.TrackError(ex, isCrash: false);
        }
        catch (SyntaxErrorException ex)
        {
            // Expression syntax error - return the variable-replaced result
            _simpleLogger.TrackError(ex, isCrash: false);
        }

        return result;
    }


    private IDatabaseService? _databaseService;
    public IAsyncEnumerable<CompletionDataSql> GetWordsList(string input, Dictionary<string, List<string>> aliasDbTable,
        Dictionary<string, List<string>> subqueriesHints,
        Dictionary<string, List<string>> withs,
        Dictionary<string, List<string>> tempTables)
    {
        _sqlCodeFormatterService.SelectedConnectionName = SelectedConnectionName;
        _sqlCodeFormatterService.SelectedDatabase = SelectedDatabase;
        return _sqlCodeFormatterService.GetWordsList(input, aliasDbTable, subqueriesHints, withs, tempTables);
    }

    private void AppendTextToColdDocumentState(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (!_generalApplicationData.TryGetDocumentById(Id, out var offlineTabData))
        {
            return;
        }

        try
        {
            string existingText = offlineTabData.SqlText ?? string.Empty;
            if (string.IsNullOrEmpty(existingText)
                && !string.IsNullOrWhiteSpace(offlineTabData.SqlFilePath)
                && File.Exists(offlineTabData.SqlFilePath))
            {
                existingText = File.ReadAllText(offlineTabData.SqlFilePath);
            }

            offlineTabData.SqlFilePath = null;
            offlineTabData.SqlText = string.Concat(existingText, text);
        }
        catch (Exception ex)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
        }
    }

    private static bool RequiresLiveSnippetEditor(string text)
    {
        return text.Contains("${", StringComparison.Ordinal);
    }

    private static void InsertSnippetIntoEditor(SqlCodeEditor editor, string text)
    {
        var snippet = new CodeSnippet("ABC", "DEF", text, "GHI");
        var editorSnippet = snippet.CreateAvalonEditSnippet();

        using (editor.TextArea.Document.RunUpdate())
        {
            editorSnippet.Insert(editor.TextArea);
        }
    }

    private void ProcessPendingSnippetInsertions(SqlCodeEditor editor)
    {
        while (_pendingSnippetTexts.Count > 0)
        {
            editor.CaretOffset = editor.Document.TextLength;
            InsertSnippetIntoEditor(editor, _pendingSnippetTexts.Dequeue());
        }
    }

    public void InserSnippet(string text)
    {
        var editor = SqlEditor;
        if (editor?.TextArea?.Document is null)
        {
            if (RequiresLiveSnippetEditor(text))
            {
                _pendingSnippetTexts.Enqueue(text);
            }
            else
            {
                AppendTextToColdDocumentState(text);
            }
            return;
        }

        InsertSnippetIntoEditor(editor, text);
    }

    [ObservableProperty]
    public partial ObservableCollection<LogMessage> LogItems { get; set; }

    public LogMessage AddLogMessage(string msg, LogMessageType logMessageType, DateTime dateTime, string title)
    {
        var logItem = new LogMessage(_messageForUserTools)
        {
            Timestamp = dateTime,
            Message = msg,
            Title = title,
            MessageType = logMessageType,
            Source = this.Id
        };
        AddLogMesage(logItem);
        return logItem;
    }

    [RelayCommand(CanExecute = nameof(CanUseFilePath))]
    private void ShowInExplorer()
    {
        if (!string.IsNullOrWhiteSpace(FilePath))
        {
            _messageForUserTools.ShowOrShowInExplorerHelper(FilePath);
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseFilePath))]
    private async Task CopyFullFilePathAsync()
    {
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            return;
        }

        var clipboard = _uiServices.GetClipboard();
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(FilePath);
        }
    }

    private bool CanUseFilePath() => HasFileOnDisk;



    private void RefreshDatabaseList(IDatabaseService actualDatabaseService)
    {
        var syncPlan = _executionServices.DatabaseListSyncService.BuildSyncPlan(
            actualDatabaseService.GetDatabases(""),
            DatabasesList,
            SelectedDatabase);

        foreach (var databaseName in syncPlan.DatabasesToAdd)
        {
            DatabasesList.Add(databaseName);
        }

        if (!string.IsNullOrWhiteSpace(syncPlan.UpdatedSelectedDatabase)
            && !string.Equals(SelectedDatabase, syncPlan.UpdatedSelectedDatabase, StringComparison.Ordinal))
        {
            SelectedDatabase = syncPlan.UpdatedSelectedDatabase;
        }
    }


    private async Task<string?> ChoseExportPath(string option)
    {
        var spec = SqlExportPathHelper.ResolveExportSpec(option);
        return await GetPathFromUser(spec.FileTypeLabel, spec.Pattern, spec.DefaultExtension);
    }

    private void AddToHistory(
        string serviceName,
        string database,
        string commandText,
        HistoryRunStatus status,
        long durationMs,
        string? errorMessage)
    {
        try
        {
            _historyService.AddHistoryEntry(commandText, database, serviceName, status, durationMs, errorMessage);
        }
        catch (Exception ex)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
        }
    }



    private readonly char[] _variavleEndings = [' ', '\r', '\n'];
    private void SelectConnectionFromContext()
    {
        if (SqlEditor.Text.Length > 50 && SqlEditor.Text.StartsWith("--", StringComparison.Ordinal))
        {
            var startPart = SqlEditor.Text.AsSpan().Slice(2, 48);
            int index = startPart.IndexOfAny(_variavleEndings);
            if (index > 0)
            {
                ReadOnlySpan<char> word = startPart[..index];

                SelectedConnectionIndex = SqlDocumentViewModelHelper.GetConnectionIndex(word);
            }
        }
    }
    private void SharedCleanup()
    {
        if (Interlocked.Exchange(ref _cleanupStarted, 1) != 0)
        {
            return;
        }

        _generalApplicationData.RemoveDocumentById(Id);
        _interactionServices.EnableRaisingEvents = false;
        _interactionServices.Dispose();
        _localInlineCompletion?.Dispose();
        _localInlineCompletion = null;
#if AI
        _fimAttachment.Dispose();
#endif

        _executionServices.ConnectionManager.EmergencyCleanup(async () => await AbortSqlAsync());
    }

    [RelayCommand]
    private void FormatSql()
    {
        IsReadOnly = true;
        try
        {
            _sqlCodeFormatterService.FormatSql(SqlEditor, _documentDialect);
        }
        finally
        {
            IsReadOnly = false;
        }
    }
    public string? TextFromDocumentVM => SqlEditor?.Text;
}
