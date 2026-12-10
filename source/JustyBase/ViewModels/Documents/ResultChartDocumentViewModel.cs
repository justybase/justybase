using CommunityToolkit.Mvvm.ComponentModel;
using JustyBase.Common.Contracts;
using JustyBase.Helpers;
using JustyBase.Services;
using JustyBase.Services.Charts;

namespace JustyBase.ViewModels.Documents;

/// <summary>
/// Chart document over one result snapshot. The snapshot (headers, type codes
/// and up to a few thousand rows) is captured by the results view when the
/// chart is opened, so rebuilding with another chart kind never re-reads the
/// spill store.
/// </summary>
public sealed partial class ResultChartDocumentViewModel : DocumentBaseVM
{
    public const string DocumentId = "ResultChart";

    private IReadOnlyList<string> _headers = [];
    private IReadOnlyList<TypeCode> _typeCodes = [];
    private IReadOnlyList<IReadOnlyList<object?>> _rows = [];
    private bool _hasSource;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(WarningText))]
    public partial ResultChartModel? Model { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorMessage { get; private set; } = string.Empty;

    public string SelectedChartKind
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                Rebuild();
            }
        }
    } = nameof(ResultChartKind.Line);

    public static IReadOnlyList<string> ChartKindOptions { get; } =
        [nameof(ResultChartKind.Line), nameof(ResultChartKind.Bar), nameof(ResultChartKind.Pie), nameof(ResultChartKind.Scatter)];

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public string WarningText => Model?.Warning ?? string.Empty;

    public ResultChartDocumentViewModel(
        IGeneralApplicationData generalApplicationData,
        IMessageForUserTools messageForUserTools,
        IDocumentCloseDecisionService documentCloseDecisionService,
        IActiveDocumentManager activeDocumentManager)
        : base(generalApplicationData, messageForUserTools, documentCloseDecisionService, activeDocumentManager)
    {
        Id = DocumentId;
        Title = "Chart";
        CanClose = true;
        CanFloat = false;
        DockCapabilityHelper.SyncOverridesFromFlags(this);
    }

    public void SetData(
        string title,
        IReadOnlyList<string> headers,
        IReadOnlyList<TypeCode> typeCodes,
        IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(typeCodes);
        ArgumentNullException.ThrowIfNull(rows);

        _headers = headers;
        _typeCodes = typeCodes;
        _rows = rows;
        _hasSource = true;
        Title = string.IsNullOrWhiteSpace(title) ? "Chart" : $"Chart: {Truncate(title, 56)}";
        Rebuild();
    }

    private void Rebuild()
    {
        if (!_hasSource)
        {
            return;
        }

        try
        {
            ResultChartKind kind = Enum.TryParse<ResultChartKind>(SelectedChartKind, ignoreCase: true, out ResultChartKind parsed)
                ? parsed
                : ResultChartKind.Line;
            Model = ResultChartBuilder.Build(_headers, _typeCodes, _rows, kind);
            ErrorMessage = string.Empty;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Model = null;
            ErrorMessage = ex.Message;
        }
        finally
        {
            OnPropertyChanged(nameof(WarningText));
        }
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..Math.Max(0, maxLength - 1)] + "…";
}
