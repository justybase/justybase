using System.Collections;
using System.Data.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustyBase.Common.Contracts;
using JustyBase.Helpers;
using JustyBase.Models;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommons;
using JustyBase.Services.ResultGrid;
using JustyBase.ViewModels.Documents;

namespace JustyBase.ViewModels.Tools;

/// <summary>
/// Export and toolbar actions of <see cref="SqlResultsViewModel"/>. The clipboard text
/// itself is built by <see cref="JustyBase.Services.ResultGrid.IResultGridClipboardService"/>;
/// this file only orchestrates dialogs, file writers and clipboard writes.
/// </summary>
public sealed partial class SqlResultsViewModel
{
    private CancellationTokenSource? _exportCts;
    private IProgress<int>? _exportProgress;

    /// <summary>True while an export is streaming rows; drives the cancel button.</summary>
    [ObservableProperty]
    public partial bool IsExportInProgress { get; set; }

    [RelayCommand]
    private void CancelExport()
    {
        if (_exportCts is null || _exportCts.IsCancellationRequested)
        {
            return;
        }

        _exportCts.Cancel();
        RowsLoadingMessage = "Cancelling export…";
    }

    private void BeginExport()
    {
        _exportCts?.Cancel();
        _exportCts?.Dispose();
        _exportCts = new CancellationTokenSource();
        _exportProgress = new Progress<int>(rows =>
        {
            if (IsExportInProgress)
            {
                RowsLoadingMessage = $"Exporting… {rows:N0} rows";
            }
        });
        IsExportInProgress = true;
        RowsLoadingMessage = "Exporting…";
    }

    private void EndExport()
    {
        bool cancelled = _exportCts?.IsCancellationRequested == true;
        _exportCts?.Dispose();
        _exportCts = null;
        _exportProgress = null;
        IsExportInProgress = false;
        RowsLoadingMessage = cancelled
            ? "Export cancelled"
            : IsSpillMode
                ? BuildSpillStatusMessage()
                : $"{CurrentResultsTable.FilteredRows.Count:N0} rows";
    }

    private CancellationToken ExportToken => _exportCts?.Token ?? default;

    /// <summary>
    /// Returns a reader over the full result: the spill store when the result is
    /// spilled, otherwise the in-memory table. Export writers consume this so a
    /// large result is never truncated to the visible page.
    /// </summary>
    private DbDataReader CreateResultReader(
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress ??= _exportProgress;
        if (cancellationToken == default)
        {
            cancellationToken = ExportToken;
        }

        if (IsSpillMode && _spillStore is not null)
        {
            return new SpillResultReader(
                _spillStore,
                _spillSort,
                _spillFilter,
                progress,
                cancellationToken);
        }

        return new DBReaderWithMessagesTable(
            CurrentResultsTable,
            null,
            progress,
            cancellationToken);
    }

    /// <summary>
    /// Builds the "copy all rows" clipboard text from the full result, streaming
    /// spilled pages instead of copying only the bound page.
    /// </summary>
    public async Task<string> BuildAllRowsClipboardTextAsync(IReadOnlyList<string> columnHeaders)
    {
        BeginExport();
        try
        {
            using var reader = CreateResultReader();
            return await _resultGridClipboardService.BuildAllRowsTextAsync(columnHeaders, reader);
        }
        finally
        {
            EndExport();
        }
    }

    [RelayCommand]
    private async Task ExportAllResults()
    {
        string? randomName = await _messageForUserTools.ShowAskForFileNameDialogAsync();
        if (string.IsNullOrWhiteSpace(randomName))
        {
            return;
        }

        var filePathToExport = Path.Combine(IGeneralApplicationData.DataDirectory, $"{randomName}{_resultHelperService.DefaultExcelExtension}");
        List<(DbDataReader, string)> listOfResults = [];

        if (!_generalApplicationData.TryGetDocumentById(this.RelatedSqlDocumentId, out var docRes))
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance("ExportAllResults - error", "Warning");
            return;
        }

        SqlDocumentViewModel? relatedDocument = docRes.HotDocumentViewModelAsT<SqlDocumentViewModel>();
        if (relatedDocument is null)
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance("ExportAllResults - the source document is not open", "Warning");
            return;
        }

        List<SqlResultsViewModel> results = _activeDocumentManager.GetDocumentResults(relatedDocument);
        if (results is null || results.Count == 0)
        {
            return;
        }

        bool exportCancelled = false;
        BeginExport();
        try
        {
            try
            {
                foreach (var item in results)
                {
                    listOfResults.Add((item.CreateResultReader(_exportProgress, ExportToken), item.SQL));
                }

                if (listOfResults.Count > 0)
                {
                    await _resultHelperService.CreateXlsbOrXlsxFile(filePathToExport, listOfResults, ExportToken);
                }
            }
            finally
            {
                foreach (var (reader, _) in listOfResults)
                    reader.Dispose();
            }
        }
        finally
        {
            exportCancelled = _exportCts?.IsCancellationRequested == true;
            EndExport();
        }

        if (!exportCancelled && listOfResults.Count > 0)
        {
            try
            {
                await _avaloniaSpecificHelpers.CopyFileToClipboard(filePathToExport);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
            {
                _simpleLogger.LogAndShowError(ex, _messageForUserTools);
            }
        }
    }

    [RelayCommand]
    private async Task ActionFromButton(string whatAction)
    {
        bool canceled = false;
        ResultGridToolbarAction action = _actionRoutingService.Resolve(whatAction);
        bool tracksExport = action is ResultGridToolbarAction.CopyAsCsvClipboard
            or ResultGridToolbarAction.CopyAsCsvClipboardHeaders
            or ResultGridToolbarAction.CopyAsExcelFileClipboard
            or ResultGridToolbarAction.OpenAsExcelFileClipboard
            or ResultGridToolbarAction.SaveAsExcelFile
            or ResultGridToolbarAction.CopyAsHtml;

        if (tracksExport)
        {
            BeginExport();
        }

        try
        {
            if (_actionRoutingService.RequiresTableReader(action))
            {
                if (CurrentResultsTable.TypeCodes is null)
                {
                    ShowFlyoutCommand?.Execute("ERROR");
                    return;
                }

                using var rdr = CreateResultReader();

                string randomName = StringExtension.RandomSuffix();

                string filePathToExport = Path.Combine(IGeneralApplicationData.DataDirectory, $"{randomName}{_resultHelperService.DefaultExcelExtension}");
                if (action is ResultGridToolbarAction.CopyAsCsvClipboard or ResultGridToolbarAction.CopyAsCsvClipboardHeaders)
                {
                    using StringWriter stringWriter = new StringWriter();

                    bool headers = action == ResultGridToolbarAction.CopyAsCsvClipboardHeaders;
                    try
                    {
                        _resultHelperService.CreateCsvFile(stringWriter, rdr, headers, ExportToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        _simpleLogger.LogAndShowError(ex, _messageForUserTools);
                    }

                    await _clipboardService.SetTextAsync(stringWriter.ToString());
                }
                else if (action is ResultGridToolbarAction.CopyAsExcelFileClipboard
                         or ResultGridToolbarAction.OpenAsExcelFileClipboard
                         or ResultGridToolbarAction.SaveAsExcelFile)
                {
                    if (action == ResultGridToolbarAction.CopyAsExcelFileClipboard)
                    {
                        string? clipboardName = await _messageForUserTools.ShowAskForFileNameDialogAsync(showInTaskbar: false);
                        if (String.IsNullOrWhiteSpace(clipboardName))
                        {
                            canceled = true;
                        }
                        else
                        {
                            filePathToExport = Path.Combine(IGeneralApplicationData.DataDirectory, $"{clipboardName}{_resultHelperService.DefaultExcelExtension}");
                        }
                    }
                    else if (action == ResultGridToolbarAction.SaveAsExcelFile)
                    {
                        if (_avaloniaSpecificHelpers.GetStorageProvider() is not { } storageProvider)
                        {
                            return;
                        }

                        var saveFile = await storageProvider.SaveFilePickerAsync(
                            new FilePickerSaveOptions()
                            {
                                FileTypeChoices =
                                [
                                    new("excel file") { Patterns = [".xlsb"] },
                                    new("excel file") { Patterns = [".xlsx"] },
                                    new("csv file") { Patterns = [".csv"] },
                                    new("tsv file") { Patterns = [".tsv"] },
                                    new("json file") { Patterns = [".json"] },
                                    new("xml file") { Patterns = [".xml"] },
                                    new("sql insert script") { Patterns = [".sql"] },
                                    new("zstd csv file") { Patterns = [".csv.zst"] },
                                    new("parquet file") { Patterns = [".parquet"] },
                                    new("zipped csv file") { Patterns = [".csv.zip"] },
                                    new("brotli csv file") { Patterns = [".csv.br"] },
                                    new("gzip csv file") { Patterns = [".csv.gz"] },
                                ],
                                DefaultExtension = ".xlsb",
                                ShowOverwritePrompt = true
                            }
                        );

                        if (saveFile is null)
                        {
                            return;
                        }
                        filePathToExport = saveFile.Path.LocalPath;
                    }

                    if (string.IsNullOrWhiteSpace(filePathToExport))
                    {
                        return;
                    }

                    if (!canceled)
                    {
                        await _resultHelperService.CreateExcelFileAsync(filePathToExport, rdr, SQL, ExportToken);

                        if (action == ResultGridToolbarAction.CopyAsExcelFileClipboard)
                        {
                            try
                            {
                                await _avaloniaSpecificHelpers.CopyFileToClipboard(filePathToExport);
                            }
                            catch (Exception ex)
                            {
                                _simpleLogger.TrackError(ex, isCrash: false);
                            }
                        }
                        else if (action == ResultGridToolbarAction.OpenAsExcelFileClipboard)
                        {
                            _messageForUserTools.OpenInExplorerHelper(filePathToExport.Replace("/", "\\").Replace("\\\\", "\\"));
                        }
                    }
                }
                else if (action == ResultGridToolbarAction.CopyAsHtml)
                {
                    IReadOnlyList<string> headers = CurrentResultsTable.Headers;
                    byte[] html;
                    try
                    {
                        html = await Task.Run(
                            () => CopyHtmlOrTextClipboard.GetHtmlBytesOfReader(rdr, headers),
                            ExportToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    using var dataTransfer = new DataTransfer();
                    DataFormat<byte[]> _customBinaryDataFormat = DataFormat.CreateBytesPlatformFormat("HTML Format");
                    dataTransfer.Add(DataTransferItem.Create(_customBinaryDataFormat, html));
                    if (_avaloniaSpecificHelpers.GetClipboard() is { } clipboard)
                    {
                        await clipboard.SetDataAsync(dataTransfer);
                    }
                }
                else if (action == ResultGridToolbarAction.CopySelectedCellsCurrentColumn)
                {
                    await _clipboardService.SetTextAsync(_resultGridClipboardService.BuildSelectedCellsColumnText(SelectedColumnCells));
                }
                else if (action == ResultGridToolbarAction.CopySelectedCellsCurrentColumnRange)
                {
                    try
                    {
                        if (CurrentResultsTable?.Headers is { Count: > 0 } headers
                            && SelectedItems is not null
                            && PrevCols.Count >= 2
                            && PrevCols.TryDequeue(out int prev1)
                            && PrevCols.TryDequeue(out int prev2))
                        {
                            string rangeText = _resultGridClipboardService.BuildSelectedRangeText(
                                headers,
                                SelectedItems.OfType<TableRow>(),
                                prev1,
                                prev2);

                            await _clipboardService.SetTextAsync(rangeText);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
                    {
                        _simpleLogger.LogAndShowError(ex, _messageForUserTools);
                    }
                }
                else if (action == ResultGridToolbarAction.CopyRowValues)
                {
                    IList selectedRows = SelectedItems;
                    if (selectedRows.Count == 1 && selectedRows[0] is TableRow selectedRow)
                    {
                        await _clipboardService.SetTextAsync(_resultGridClipboardService.BuildRowValuesText(selectedRow));
                    }
                }
            }
        }
        finally
        {
            if (tracksExport)
            {
                EndExport();
            }
        }

        if (canceled)
        {
            return;
        }


        ShowFlyoutCommand?.Execute(whatAction);
    }
}
