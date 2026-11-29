using JustyBase.Common.Contracts;
using JustyBase.PluginCommon.Contracts;
using JustyBase.Services.ResultGrid;

namespace JustyBase.Services;

/// <summary>
/// Implementation of ISqlResultsViewServices that aggregates all services
/// required by SqlResultsView for proper dependency injection.
/// </summary>
public sealed class SqlResultsViewServices : ISqlResultsViewServices
{
    public IResultGridSelectionService SelectionService { get; }
    public IResultGridStatsService StatsService { get; }
    public ISimpleLogger SimpleLogger { get; }

    public SqlResultsViewServices(
        IResultGridSelectionService selectionService,
        IResultGridStatsService statsService,
        ISimpleLogger simpleLogger)
    {
        SelectionService = selectionService;
        StatsService = statsService;
        SimpleLogger = simpleLogger;
    }
}
