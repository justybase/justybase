using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.Services.Schema;

namespace JustyBase.Tests;

public class SchemaContextMenuCatalogTests
{
    [Fact]
    public void EveryEntry_HasASensibleGroup()
    {
        Assert.All(
            SchemaContextMenuCatalog.Entries,
            entry => Assert.True(
                Enum.IsDefined(entry.Group),
                $"{entry.Title} has an undefined group"));
        Assert.Equal(8, Enum.GetValues<SchemaContextMenuGroup>().Length);
        Assert.All(
            Enum.GetValues<SchemaContextMenuGroup>(),
            group => Assert.False(string.IsNullOrWhiteSpace(SchemaContextMenuCatalog.GroupTitle(group))));
    }

    [Fact]
    public void ForType_Table_IncludesCriticalNzActions()
    {
        var kinds = SchemaContextMenuCatalog.ForType(TypeInDatabaseEnum.Table)
            .Select(e => e.Kind)
            .ToHashSet();

        Assert.Contains(SchemaContextActionKind.ImportData, kinds);
        Assert.Contains(SchemaContextActionKind.Groom, kinds);
        Assert.Contains(SchemaContextActionKind.GenerateStatistics, kinds);
        Assert.Contains(SchemaContextActionKind.DistributionShow, kinds);
    }

    [Fact]
    public void ForType_Table_IncludesEditingHelpers()
    {
        var kinds = SchemaContextMenuCatalog.ForType(TypeInDatabaseEnum.Table)
            .Select(e => e.Kind)
            .ToHashSet();

        Assert.Contains(SchemaContextActionKind.Comment, kinds);
        Assert.Contains(SchemaContextActionKind.Drop, kinds);
        Assert.Contains(SchemaContextActionKind.PrimaryKey, kinds);
        Assert.Contains(SchemaContextActionKind.Unique, kinds);
        Assert.Contains(SchemaContextActionKind.Rename, kinds);
        Assert.Contains(SchemaContextActionKind.CreateTableFrom, kinds);
        Assert.Contains(SchemaContextActionKind.Explain, kinds);
        Assert.Contains(SchemaContextActionKind.Compare, kinds);
        Assert.Contains(SchemaContextActionKind.FindUsages, kinds);
        Assert.Contains(SchemaContextActionKind.ImpactAnalysis, kinds);
        Assert.Contains(SchemaContextActionKind.CopyToConnection, kinds);
        Assert.Contains(SchemaContextActionKind.ExportDdlAndData, kinds);
    }

    [Theory]
    [InlineData(SchemaContextActionKind.Comment, TypeInDatabaseEnum.Table, "COMMENT")]
    [InlineData(SchemaContextActionKind.Drop, TypeInDatabaseEnum.Table, "DROP")]
    [InlineData(SchemaContextActionKind.Drop, TypeInDatabaseEnum.Index, "DROP_INDEX")]
    [InlineData(SchemaContextActionKind.Drop, TypeInDatabaseEnum.Trigger, "DROP_TRIGGER")]
    [InlineData(SchemaContextActionKind.PrimaryKey, TypeInDatabaseEnum.Table, "KEY")]
    [InlineData(SchemaContextActionKind.Unique, TypeInDatabaseEnum.Table, "UNIQUE")]
    [InlineData(SchemaContextActionKind.Rename, TypeInDatabaseEnum.Table, "RENAME")]
    [InlineData(SchemaContextActionKind.Explain, TypeInDatabaseEnum.Table, "EXPLAIN")]
    [InlineData(SchemaContextActionKind.Compare, TypeInDatabaseEnum.Table, "COMPARE_DDL")]
    [InlineData(SchemaContextActionKind.FindUsages, TypeInDatabaseEnum.Table, "FIND_USAGES")]
    [InlineData(SchemaContextActionKind.CreateTableFrom, TypeInDatabaseEnum.Table, "CREATE_FROM")]
    public void GetCommandParameter_MapsEditingHelpers(SchemaContextActionKind kind, TypeInDatabaseEnum type, string expected)
    {
        Assert.Equal(expected, SchemaContextMenuCatalog.GetCommandParameter(kind, type));
    }

    [Theory]
    [InlineData(SchemaContextActionKind.ImportData, TypeInDatabaseEnum.Table, "IMPORT_DATA")]
    [InlineData(SchemaContextActionKind.Groom, TypeInDatabaseEnum.Table, "GROOM")]
    [InlineData(SchemaContextActionKind.GenerateStatistics, TypeInDatabaseEnum.Table, "STATS")]
    [InlineData(SchemaContextActionKind.DistributionShow, TypeInDatabaseEnum.Table, "DISTRIBUTE_CHART_NZ")]
    [InlineData(SchemaContextActionKind.Top100, TypeInDatabaseEnum.View, "SELECT_VIEW")]
    [InlineData(SchemaContextActionKind.DdlToTab, TypeInDatabaseEnum.ExternalTable, "DDL_EXTERNAL")]
    [InlineData(SchemaContextActionKind.CountRows, TypeInDatabaseEnum.Table, "COUNT_ROWS")]
    public void GetCommandParameter_MapsExpected(SchemaContextActionKind kind, TypeInDatabaseEnum type, string expected)
    {
        Assert.Equal(expected, SchemaContextMenuCatalog.GetCommandParameter(kind, type));
    }

    [Fact]
    public void Entries_HaveUniqueSortOrders()
    {
        var orders = SchemaContextMenuCatalog.Entries.Select(e => e.SortOrder).ToList();
        Assert.Equal(orders.Count, orders.Distinct().Count());
    }

    [Fact]
    public void ForType_WithDb2Capabilities_HidesNetezzaOnlyActions()
    {
        var kinds = SchemaContextMenuCatalog.ForType(TypeInDatabaseEnum.Table, DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.DB2))
            .Select(e => e.Kind)
            .ToHashSet();

        Assert.Contains(SchemaContextActionKind.Groom, kinds);
        Assert.Contains(SchemaContextActionKind.GenerateStatistics, kinds);
        Assert.Contains(SchemaContextActionKind.Recreate, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.DistributionShow, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.DistributionChange, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.DeletedRows, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.GrantTemplate, kinds);
    }

    [Fact]
    public void ForType_WithNetezzaCapabilities_KeepsNetezzaActions()
    {
        var kinds = SchemaContextMenuCatalog.ForType(TypeInDatabaseEnum.Table, DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.NetezzaSQL))
            .Select(e => e.Kind)
            .ToHashSet();

        Assert.Contains(SchemaContextActionKind.DistributionShow, kinds);
        Assert.Contains(SchemaContextActionKind.DeletedRows, kinds);
        Assert.Contains(SchemaContextActionKind.GrantTemplate, kinds);
        Assert.Contains(SchemaContextActionKind.Recreate, kinds);
    }

    [Theory]
    [InlineData("GROOM", "Reorganize table (REORG)…")]
    [InlineData("STATS", "Run statistics (RUNSTATS)…")]
    [InlineData("CREATE_SYNONYM", "Create alias template")]
    public void ResolveTitle_Db2_ReplacesNetezzaLabels(string parameter, string expected)
    {
        Assert.Equal(expected, SchemaContextMenuCatalog.ResolveTitle(parameter, "default", DatabaseTypeEnum.DB2));
    }

    [Fact]
    public void ForType_WithDb2Capabilities_KeepsEditingHelpers()
    {
        var kinds = SchemaContextMenuCatalog.ForType(TypeInDatabaseEnum.Table, DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.DB2))
            .Select(e => e.Kind)
            .ToHashSet();

        Assert.Contains(SchemaContextActionKind.Comment, kinds);
        Assert.Contains(SchemaContextActionKind.Drop, kinds);
        Assert.Contains(SchemaContextActionKind.PrimaryKey, kinds);
        Assert.Contains(SchemaContextActionKind.Unique, kinds);
        Assert.Contains(SchemaContextActionKind.Rename, kinds);
        Assert.Contains(SchemaContextActionKind.CreateTableFrom, kinds);
        Assert.Contains(SchemaContextActionKind.Explain, kinds);
        Assert.Contains(SchemaContextActionKind.Compare, kinds);
        Assert.Contains(SchemaContextActionKind.FindUsages, kinds);
    }

    [Fact]
    public void ResolveTitle_OtherEngines_KeepDefaultLabel()
    {
        Assert.Equal("GROOM…", SchemaContextMenuCatalog.ResolveTitle("GROOM", "GROOM…", DatabaseTypeEnum.NetezzaSQL));
    }

    [Theory]
    [InlineData(DatabaseTypeEnum.PostgreSql, "GROOM", "Vacuum table (VACUUM)…")]
    [InlineData(DatabaseTypeEnum.PostgreSql, "STATS", "Analyze table (ANALYZE)…")]
    [InlineData(DatabaseTypeEnum.Sqlite, "GROOM", "Vacuum database (VACUUM)…")]
    [InlineData(DatabaseTypeEnum.Sqlite, "STATS", "Update statistics (ANALYZE)…")]
    public void ResolveTitle_UsesEngineMaintenanceLabels(
        DatabaseTypeEnum databaseType, string parameter, string expected)
    {
        Assert.Equal(expected, SchemaContextMenuCatalog.ResolveTitle(parameter, "default", databaseType));
    }

    [Fact]
    public void PostgreSql_KeepsVacuumAnalyzeAndHidesUnimplementedActions()
    {
        var kinds = SchemaContextMenuCatalog
            .ForType(TypeInDatabaseEnum.Table, DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.PostgreSql))
            .Select(e => e.Kind)
            .ToHashSet();

        Assert.Contains(SchemaContextActionKind.Groom, kinds);
        Assert.Contains(SchemaContextActionKind.GenerateStatistics, kinds);
        Assert.Contains(SchemaContextActionKind.Drop, kinds);
        Assert.Contains(SchemaContextActionKind.PrimaryKey, kinds);
        Assert.Contains(SchemaContextActionKind.Unique, kinds);

        Assert.DoesNotContain(SchemaContextActionKind.DeletedRows, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.DistributionShow, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.GrantTemplate, kinds);
    }

    [Fact]
    public void Oracle_KeepsMaintenanceHelpersButHidesDistribution()
    {
        var kinds = SchemaContextMenuCatalog
            .ForType(TypeInDatabaseEnum.Table, DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.Oracle))
            .Select(e => e.Kind)
            .ToHashSet();

        Assert.Contains(SchemaContextActionKind.Groom, kinds);
        Assert.Contains(SchemaContextActionKind.GenerateStatistics, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.DistributionShow, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.DeletedRows, kinds);

        Assert.Contains(SchemaContextActionKind.Comment, kinds);
        Assert.Contains(SchemaContextActionKind.Explain, kinds);
        Assert.Contains(SchemaContextActionKind.Drop, kinds);
        Assert.Contains(SchemaContextActionKind.PrimaryKey, kinds);
        Assert.Contains(SchemaContextActionKind.CreateTableFrom, kinds);
        Assert.Contains(SchemaContextActionKind.Recreate, kinds);

        DatabaseCapabilities capabilities = DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.Oracle);
        Assert.True(SchemaContextMenuCatalog.IsActionEnabled("CREATE_INDEX", capabilities));
        Assert.True(SchemaContextMenuCatalog.IsActionEnabled("DDL_INDEX", capabilities));
        Assert.True(SchemaContextMenuCatalog.IsActionEnabled("DROP_INDEX", capabilities));
        Assert.True(SchemaContextMenuCatalog.IsActionEnabled("DROP_TRIGGER", capabilities));
    }

    [Fact]
    public void OracleMaterializedView_OffersRefreshAndDdl()
    {
        var kinds = SchemaContextMenuCatalog
            .ForType(TypeInDatabaseEnum.MaterializedView, DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.Oracle))
            .Select(e => e.Kind)
            .ToHashSet();

        Assert.Contains(SchemaContextActionKind.RefreshMaterializedView, kinds);
        Assert.Contains(SchemaContextActionKind.DdlToTab, kinds);
        Assert.True(SchemaContextMenuCatalog.IsActionEnabled(
            "REFRESH_MVIEW",
            DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.Oracle)));
        Assert.False(SchemaContextMenuCatalog.IsActionEnabled(
            "REFRESH_MVIEW",
            DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.NetezzaSQL)));
    }

    [Fact]
    public void OraclePackageAndObjectType_OfferProcedureDdl()
    {
        foreach (TypeInDatabaseEnum type in new[] { TypeInDatabaseEnum.Package, TypeInDatabaseEnum.ObjectType })
        {
            Assert.Equal(
                "DDL_PROCEDURE",
                SchemaContextMenuCatalog.GetCommandParameter(SchemaContextActionKind.DdlToTab, type));
            Assert.Equal(
                "DDL_PROCEDURE_CLIP",
                SchemaContextMenuCatalog.GetCommandParameter(SchemaContextActionKind.DdlToClipboard, type));
        }
    }

    [Fact]
    public void MySql_OffersDdlAndKeepsQueryAndCleanupActions()
    {
        var kinds = SchemaContextMenuCatalog
            .ForType(TypeInDatabaseEnum.Table, DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.MySql))
            .Select(e => e.Kind)
            .ToHashSet();

        // MySQL DDL is implemented via the shared JustyBase.MySql loader (SHOW CREATE TABLE)
        // and the preset advertises SupportsDdl, so the templates are offered.
        Assert.Contains(SchemaContextActionKind.DdlToTab, kinds);
        Assert.Contains(SchemaContextActionKind.DdlToClipboard, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.Comment, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.Groom, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.GenerateStatistics, kinds);

        Assert.Contains(SchemaContextActionKind.Top100, kinds);
        Assert.Contains(SchemaContextActionKind.CountRows, kinds);
        Assert.Contains(SchemaContextActionKind.EmptyTable, kinds);
        Assert.Contains(SchemaContextActionKind.Rename, kinds);
        Assert.Contains(SchemaContextActionKind.Drop, kinds);
        Assert.Contains(SchemaContextActionKind.PrimaryKey, kinds);
        Assert.Contains(SchemaContextActionKind.ExportData, kinds);
    }

    [Fact]
    public void Access_HidesCommentExplainAndDuplicates()
    {
        var kinds = SchemaContextMenuCatalog
            .ForType(TypeInDatabaseEnum.Table, DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.Access))
            .Select(e => e.Kind)
            .ToHashSet();

        Assert.DoesNotContain(SchemaContextActionKind.Comment, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.Explain, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.Duplicates, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.Groom, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.GenerateStatistics, kinds);

        Assert.Contains(SchemaContextActionKind.Top100, kinds);
        Assert.Contains(SchemaContextActionKind.EmptyTable, kinds);
        Assert.Contains(SchemaContextActionKind.CreateTableFrom, kinds);
        Assert.Contains(SchemaContextActionKind.Drop, kinds);
    }

    [Fact]
    public void Excel_HidesDestructiveActions()
    {
        var kinds = SchemaContextMenuCatalog
            .ForType(TypeInDatabaseEnum.Table, DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.Excel))
            .Select(e => e.Kind)
            .ToHashSet();

        Assert.DoesNotContain(SchemaContextActionKind.Drop, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.EmptyTable, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.ImportData, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.Rename, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.PrimaryKey, kinds);

        Assert.Contains(SchemaContextActionKind.DdlToTab, kinds);
        Assert.Contains(SchemaContextActionKind.Top100, kinds);
        Assert.Contains(SchemaContextActionKind.ExportData, kinds);
    }

    [Fact]
    public void Sqlite_HidesConstraintTemplatesItCannotAlter()
    {
        var kinds = SchemaContextMenuCatalog
            .ForType(TypeInDatabaseEnum.Table, DatabaseCapabilitiesCatalog.For(DatabaseTypeEnum.Sqlite))
            .Select(e => e.Kind)
            .ToHashSet();

        Assert.DoesNotContain(SchemaContextActionKind.PrimaryKey, kinds);
        Assert.DoesNotContain(SchemaContextActionKind.Unique, kinds);

        Assert.Contains(SchemaContextActionKind.Groom, kinds);
        Assert.Contains(SchemaContextActionKind.GenerateStatistics, kinds);
        Assert.Contains(SchemaContextActionKind.CreateTableFrom, kinds);
    }
}
