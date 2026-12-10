using JustyBase.NetezzaSqlParser.Completion;

namespace JustyBase.Editor.CompletionProviders;

/// <summary>
/// Host-side completion usage signal. The completion engine reads
/// <see cref="ICompletionUsageProvider.GetUsageRank"/> as a tie-breaker inside
/// one priority/match tier; the editor reports accepted items afterwards.
/// Implementations must stay cheap and thread-safe: the engine queries ranks
/// while building every list.
/// </summary>
public interface ICompletionUsageTracker : ICompletionUsageProvider
{
    /// <summary>Records that the user inserted the item from the completion list.</summary>
    void RecordAcceptance(CompletionKind kind, string label);
}
