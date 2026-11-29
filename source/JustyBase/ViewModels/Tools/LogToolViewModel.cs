using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Core;
using Dock.Model.Mvvm.Controls;
using JustyBase.Common.Contracts;
using JustyBase.Common.Models;
using JustyBase.Models.Tools;
using JustyBase.PluginCommon.Contracts;
using System.Collections.ObjectModel;
using System.Text;
namespace JustyBase.ViewModels.Tools;

public sealed partial class LogToolViewModel : Tool
{
    /// <summary>Messages currently visible in the log list (newest first, filtered by source).</summary>
    public ObservableCollection<LogMessage> LogCollectionView { get; } = [];

    private readonly ObservableCollection<LogMessage> _logItems = [];

    [ObservableProperty]
    public partial LogMessage SelectedLogItem { get; set; }

    private readonly IClipboardService _clipboardService;
    private readonly IMessageForUserTools _messageForUserTools;
    public LogToolViewModel(IFactory factory, IClipboardService clipboardService, IMessageForUserTools messageForUserTools)
    {
        this.Factory = factory;
        _clipboardService = clipboardService;
        _messageForUserTools = messageForUserTools;
    }

    private bool FilterRecords(LogMessage? item)
    {
        if (string.IsNullOrEmpty(CurrentId))
        {
            return true;
        }
        return item is not null && item.Source == CurrentId;
    }

    private void RebuildLogView()
    {
        LogCollectionView.Clear();
        foreach (LogMessage message in _logItems.OrderByDescending(static item => item.Timestamp))
        {
            if (FilterRecords(message))
            {
                LogCollectionView.Add(message);
            }
        }
    }

    public string CurrentId { get; set; } = "";


    private void AddNewLog(LogMessage message)
    {
        _logItems.Add(message);
        if (FilterRecords(message))
        {
            LogCollectionView.Insert(0, message);
        }
    }

    public void AddLog(string message, LogMessageType MessageType, string title, DateTime dateTime, string source)
    {
        AddLog(new LogMessage(_messageForUserTools)
        {
            Message = message,
            MessageType = MessageType,
            Title = title,
            Timestamp = dateTime,
            Source = source
        });
    }

    public void AddLog(LogMessage logMessage)
    {
        _messageForUserTools.DispatcherActionInstance(() =>
        {
            AddNewLog(logMessage);
            SelectedLogItem = logMessage;
        });
    }

    public IReadOnlyList<LogMessage> GetLogSnapshot()
    {
        return _logItems.ToList();
    }

    public void SwitchLogs(string id)
    {
        _messageForUserTools.DispatcherActionInstance(() =>
        {
            CurrentId = id;
            RebuildLogView();
        });
    }


    [RelayCommand]
    private void ClearLog()
    {
        _logItems.Clear();
        LogCollectionView.Clear();
    }
    [RelayCommand]
    private async Task Copy()
    {
        if (SelectedLogItem is not null)
        {
            StringBuilder sb = new();
            sb.AppendLine("################################");
            sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"Title: {SelectedLogItem.Title}");
            sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"Message: {SelectedLogItem.Message}");
            sb.AppendLine("##Inner messages##");
            foreach (var item in SelectedLogItem.InnerMessages)
            {
                sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"   title:{item.PairTitle}");
                sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"   message:{item.PairMessage}");
                sb.AppendLine();
            }
            sb.AppendLine("################################");
            await _clipboardService.SetTextAsync(sb.ToString());
        }
    }
}
