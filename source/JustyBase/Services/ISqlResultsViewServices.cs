using JustyBase.Common.Contracts;
using JustyBase.PluginCommon.Contracts;
using JustyBase.Services.ResultGrid;

namespace JustyBase.Services;

/// <summary>
/// Aggregates all services required by SqlResultsView to enable proper DI.
/// Reduces Service Locator pattern usage in code-behind.
/// </summary>
public interface ISqlResultsViewServices
{
    IResultGridSelectionService SelectionService { get; }
    IResultGridStatsService StatsService { get; }
    ISimpleLogger SimpleLogger { get; }
}
