using JustyBase.Core.Database;
using JustyBase.PluginCommon.Enums;

namespace JustyBase.PluginCommon.Models;

/// <summary>Maps the Avalonia engine enum onto the shared Core <see cref="EngineKind"/> (identity-preserving).</summary>
public static class EngineKindMapping
{
    public static EngineKind ToEngineKind(this DatabaseTypeEnum databaseType) => databaseType switch
    {
        DatabaseTypeEnum.NetezzaSQL => EngineKind.Netezza,
        DatabaseTypeEnum.DB2 => EngineKind.Db2,
        DatabaseTypeEnum.MsSqlTrusted => EngineKind.MsSql,
        DatabaseTypeEnum.Oracle => EngineKind.Oracle,
        DatabaseTypeEnum.Sqlite => EngineKind.Sqlite,
        DatabaseTypeEnum.PostgreSql => EngineKind.PostgreSql,
        DatabaseTypeEnum.DuckDB => EngineKind.DuckDb,
        DatabaseTypeEnum.MySql => EngineKind.MySql,
        DatabaseTypeEnum.Excel => EngineKind.Excel,
        DatabaseTypeEnum.Access => EngineKind.Access,
        _ => EngineKind.NotSupported,
    };
}

/// <summary>Converts Avalonia capability presets onto the shared Core model.</summary>
public static class EngineCapabilitiesMapping
{
    /// <summary>
    /// Converts a preset onto the shared Core <see cref="EngineCapabilities"/>
    /// (the desktop host consumes the same flags). Desktop-only flags keep defaults.
    /// </summary>
    public static EngineCapabilities ToEngineCapabilities(this DatabaseCapabilities c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new EngineCapabilities(
            SupportsDdl: c.SupportsDdl,
            SupportsImport: c.SupportsImport,
            SupportsSynonyms: c.SupportsSynonyms,
            SupportsExternalTables: c.SupportsExternalTables,
            SupportsFunctions: c.SupportsFunctions,
            SupportsAggregates: c.SupportsAggregates,
            SupportsProcedures: c.SupportsProcedures,
            SupportsSequences: c.SupportsSequences,
            SupportsIndexes: c.SupportsIndexes,
            SupportsMaterializedViews: c.SupportsMaterializedViews,
            SupportsPackages: c.SupportsPackages,
            SupportsTriggers: c.SupportsTriggers,
            SupportsTablespaces: c.SupportsTablespaces,
            SupportsTruncateTable: c.SupportsTruncateTable,
            SupportsGrants: c.SupportsGrants,
            SupportsGroomTable: c.SupportsGroomTable,
            SupportsTableStatistics: c.SupportsTableStatistics,
            SupportsDdlToClipboard: c.SupportsDdlToClipboard,
            SupportsComments: c.SupportsComments,
            SupportsExplain: c.SupportsExplain,
            SupportsFindUsages: c.SupportsFindUsages,
            SupportsTop100Select: c.SupportsTop100Select,
            SupportsRowCount: c.SupportsRowCount,
            SupportsDuplicateSearch: c.SupportsDuplicateSearch,
            SupportsDeletedRows: c.SupportsDeletedRows,
            SupportsTableDistribution: c.SupportsTableDistribution,
            SupportsRecreateTable: c.SupportsRecreateTable,
            SupportsRecreateAllTables: c.SupportsRecreateAllTables,
            SupportsExport: c.SupportsExport,
            SupportsIndexDdl: c.SupportsIndexDdl,
            SupportsPartitions: c.SupportsPartitions,
            SupportsTriggerDdl: c.SupportsTriggerDdl,
            SupportsObjectTypes: c.SupportsObjectTypes,
            SupportsFluids: c.SupportsFluids,
            SupportsCreateTemplates: c.SupportsCreateTemplates,
            SupportsSchemaValueSearch: c.SupportsSchemaValueSearch,
            SupportsCreateTableFrom: c.SupportsCreateTableFrom,
            SupportsDropObject: c.SupportsDropObject,
            SupportsConstraints: c.SupportsConstraints,
            SupportsReadOnlySession: c.SupportsReadOnlySession,
            SupportsExplainPlanTree: c.SupportsExplainPlanTree,
            SupportsColumnProfile: c.SupportsColumnProfile);
    }
}
