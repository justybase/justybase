using CommunityToolkit.Mvvm.ComponentModel;
using JustyBase.Common.Contracts;
using JustyBase.Helpers;
using JustyBase.Services;
using JustyBase.Services.Explain;

namespace JustyBase.ViewModels.Documents;

/// <summary>
/// EXPLAIN plan document: the parsed plan tree when the output has structure,
/// otherwise the raw plan lines as text.
/// </summary>
public sealed partial class ExplainPlanDocumentViewModel : DocumentBaseVM
{
    public const string DocumentId = "ExplainPlan";

    [ObservableProperty]
    public partial IReadOnlyList<ExplainPlanNode> Roots { get; private set; } = [];

    [ObservableProperty]
    public partial bool HasTree { get; private set; }

    [ObservableProperty]
    public partial string RawText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SummaryText { get; private set; } = string.Empty;

    public ExplainPlanDocumentViewModel(
        IGeneralApplicationData generalApplicationData,
        IMessageForUserTools messageForUserTools,
        IDocumentCloseDecisionService documentCloseDecisionService,
        IActiveDocumentManager activeDocumentManager)
        : base(generalApplicationData, messageForUserTools, documentCloseDecisionService, activeDocumentManager)
    {
        Id = DocumentId;
        Title = "Explain plan";
        CanClose = true;
        CanFloat = false;
        DockCapabilityHelper.SyncOverridesFromFlags(this);
    }

    public void SetPlan(IReadOnlyList<string> planLines, string? sourceTitle)
    {
        ArgumentNullException.ThrowIfNull(planLines);

        var (roots, hasStructure, summaryLines) = ExplainPlanParser.Parse(planLines);
        Roots = roots;
        HasTree = hasStructure && roots.Count > 0;
        RawText = string.Join(Environment.NewLine, planLines);
        string summary = string.Join("  ·  ", summaryLines);
        SummaryText = HasTree || summary.Length > 0 || planLines.Count == 0
            ? summary
            : "No plan structure detected — showing the raw output.";
        Title = string.IsNullOrWhiteSpace(sourceTitle)
            ? "Explain plan"
            : $"Explain plan: {Truncate(sourceTitle.Trim(), 48)}";
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..Math.Max(0, maxLength - 1)] + "…";
}
