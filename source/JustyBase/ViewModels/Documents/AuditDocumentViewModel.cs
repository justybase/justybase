using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustyBase.Common.Contracts;
using JustyBase.Helpers;
using JustyBase.PluginCommon.Contracts;
using JustyBase.Services;
using JustyBase.Services.Audit;

namespace JustyBase.ViewModels.Documents;

/// <summary>
/// Audit log document: newest-first list of stored audit events with free-text
/// and correlation-id filters. SQL text is never shown — events carry only a
/// fingerprint, length and classification (see <see cref="IAuditService"/>).
/// </summary>
public sealed partial class AuditDocumentViewModel : DocumentBaseVM
{
    public const string DocumentId = "AuditLog";

    private readonly IAuditService _auditService;
    private readonly IClipboardService _clipboardService;
    private readonly IMessageForUserTools _ui;
    private DispatcherTimer? _searchTimer;
    private DispatcherTimer? _changeRefreshTimer;
    private bool _closed;

    [ObservableProperty]
    public partial TextDocument Doc { get; set; } = new TextDocument();

    public string SearchText
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                ScheduleRefresh();
            }
        }
    } = string.Empty;

    public string CorrelationFilter
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                ScheduleRefresh();
            }
        }
    } = string.Empty;

    public AuditEventRecord? SelectedEntry
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                Doc.Text = BuildDetailText(field);
                OnPropertyChanged(nameof(Doc));
                (CopySelectedJsonCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            }
        }
    }

    public ObservableCollection<AuditEventRecord> Entries { get; } = [];

    public ICommand RefreshCommand { get; }

    public ICommand CopySelectedJsonCommand { get; }

    public AuditDocumentViewModel(
        IAuditService auditService,
        IClipboardService clipboardService,
        IGeneralApplicationData generalApplicationData,
        IMessageForUserTools messageForUserTools,
        IDocumentCloseDecisionService documentCloseDecisionService,
        IActiveDocumentManager activeDocumentManager)
        : base(generalApplicationData, messageForUserTools, documentCloseDecisionService, activeDocumentManager)
    {
        _auditService = auditService;
        _clipboardService = clipboardService;
        _ui = messageForUserTools;
        Id = DocumentId;
        Title = "Audit Log";
        CanClose = true;
        CanFloat = false;
        DockCapabilityHelper.SyncOverridesFromFlags(this);

        RefreshCommand = new RelayCommand(RefreshEntries);
        CopySelectedJsonCommand = new AsyncRelayCommand(CopySelectedJsonAsync, () => SelectedEntry is not null);

        _auditService.Changed += OnAuditChanged;
        RefreshEntries();
    }

    /// <summary>Sets the correlation filter (e.g. from a "view in audit" entry point) and refreshes immediately.</summary>
    public void ApplyCorrelationFilter(string? correlationId)
    {
        CorrelationFilter = correlationId ?? string.Empty;
        RefreshEntries();
    }

    public void RefreshEntries()
    {
        long? selectedId = SelectedEntry?.Id;
        IReadOnlyList<AuditEventRecord> rows = _auditService.Query(new AuditQueryFilter(
            SearchText: SearchText,
            CorrelationId: CorrelationFilter,
            Limit: 1000));

        Entries.Clear();
        foreach (AuditEventRecord row in rows)
        {
            Entries.Add(row);
        }

        SelectedEntry = selectedId is not null
            ? Entries.FirstOrDefault(entry => entry.Id == selectedId)
            : Entries.FirstOrDefault();
    }

    public override bool OnClose()
    {
        _closed = true;
        _auditService.Changed -= OnAuditChanged;
        _searchTimer?.Stop();
        _changeRefreshTimer?.Stop();
        return base.OnClose();
    }

    private void OnAuditChanged(object? sender, EventArgs e)
        => _ui.DispatcherActionInstance(ScheduleChangeRefresh);

    /// <summary>
    /// Coalesces bursts of audit events: a long script records one row per
    /// statement, and refreshing the full list for each of them would queue
    /// thousands of UI callbacks. The latest event wins after a short pause.
    /// </summary>
    private void ScheduleChangeRefresh()
    {
        if (_closed)
        {
            return;
        }

        _changeRefreshTimer ??= CreateChangeRefreshTimer();
        _changeRefreshTimer.Stop();
        _changeRefreshTimer.Start();
    }

    private DispatcherTimer CreateChangeRefreshTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_closed)
            {
                RefreshEntries();
            }
        };
        return timer;
    }

    private void ScheduleRefresh()
    {
        _searchTimer ??= CreateSearchTimer();
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private DispatcherTimer CreateSearchTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            RefreshEntries();
        };
        return timer;
    }

    private async Task CopySelectedJsonAsync()
    {
        if (SelectedEntry is null)
        {
            return;
        }

        string json = JsonSerializer.Serialize(SelectedEntry, AuditJsonContext.Default.AuditEventRecord);
        await _clipboardService.SetTextAsync(json);
    }

    private static string BuildDetailText(AuditEventRecord? entry)
    {
        if (entry is null)
        {
            return string.Empty;
        }

        var lines = new List<string>
        {
            $"Time (local):   {entry.LocalTimeText}",
            $"Actor:          {entry.Actor}",
            $"Connection:     {entry.ConnectionName}",
            $"Database:       {entry.DatabaseName}",
            $"Driver:         {entry.Driver}",
            $"Class:          {entry.StatementClass}",
            $"Outcome:        {entry.Outcome}",
            $"Duration:       {(entry.DurationMs is null ? "—" : $"{entry.DurationMs} ms")}",
            $"Rows affected:  {(entry.RowsAffected is null ? "—" : entry.RowsAffected.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}",
            $"SQL fingerprint:{entry.Fingerprint}  (length {entry.SqlLength})",
            $"Correlation:    {entry.CorrelationId}",
        };

        if (!string.IsNullOrWhiteSpace(entry.ErrorMessage))
        {
            lines.Add(string.Empty);
            lines.Add("-- ERROR --");
            lines.Add(entry.ErrorMessage);
        }

        return string.Join(Environment.NewLine, lines);
    }
}
