namespace JustyBase.PluginCommon.Contracts;

/// <summary>
/// Optional driver capability: derive short tuning hints from an EXPLAIN
/// plan text (and optionally the original SQL). The host appends the hints
/// to the explain-plan document as summary lines.
/// </summary>
public interface IExplainTuningAdvisor
{
    IReadOnlyList<string> GetTuningHints(string planText, string? sql);
}
