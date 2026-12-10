using JustyBase.PluginCommon.Models;
using JustyBase.Services.Schema;
using JustyBase.ViewModels.Documents;

namespace JustyBase.Tests;

public sealed class SchemaDiagramExportTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "justybase-diagram-store-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Temp cleanup is best-effort.
        }
    }

    private static (IReadOnlyList<SchemaDiagramTable> Tables, IReadOnlyList<DatabaseForeignKey> Keys) Sample()
    {
        var customers = new SchemaDiagramTable
        {
            Name = "CUSTOMERS",
            Columns = ["ID", "NAME"],
            ColumnTypes = ["INTEGER", "VARCHAR(50)"],
            PrimaryKeyColumns = ["ID"],
            ForeignKeyColumns = [],
            X = 0,
            Y = 0,
            ReferenceKeys = ["CUSTOMERS"]
        };
        var orders = new SchemaDiagramTable
        {
            Name = "ORDERS",
            Columns = ["ID", "CUSTOMER_ID"],
            ColumnTypes = ["INTEGER", "INTEGER"],
            PrimaryKeyColumns = ["ID"],
            ForeignKeyColumns = ["CUSTOMER_ID"],
            X = 320,
            Y = 40,
            ReferenceKeys = ["ORDERS"]
        };
        var fk = new DatabaseForeignKey("FK1", "ORDERS", ["CUSTOMER_ID"], "CUSTOMERS", ["ID"]);
        return ([customers, orders], [fk]);
    }

    [Fact]
    public void BuildDbml_ContainsTablesPkMarkersAndRefs()
    {
        var (tables, keys) = Sample();

        string dbml = SchemaDiagramExport.BuildDbml(tables, keys, "DB.SCHEMA");

        Assert.Contains("Table CUSTOMERS {", dbml, StringComparison.Ordinal);
        Assert.Contains("ID INTEGER [pk]", dbml, StringComparison.Ordinal);
        Assert.Contains("NAME VARCHAR(50)", dbml, StringComparison.Ordinal);
        Assert.Contains("Ref: ORDERS.CUSTOMER_ID > CUSTOMERS.ID", dbml, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildDbml_QuotesNonSimpleNames()
    {
        var weird = new SchemaDiagramTable
        {
            Name = "Order Items",
            Columns = ["Order Id"],
            ColumnTypes = ["INTEGER"],
            PrimaryKeyColumns = [],
            ForeignKeyColumns = [],
            ReferenceKeys = ["Order Items"]
        };

        string dbml = SchemaDiagramExport.BuildDbml([weird], [], "DB.SCHEMA");

        Assert.Contains("Table \"Order Items\"", dbml, StringComparison.Ordinal);
        Assert.Contains("\"Order Id\" INTEGER", dbml, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSvg_ContainsBoxesAndConnector()
    {
        var (tables, keys) = Sample();

        string svg = SchemaDiagramExport.BuildSvg(tables, keys, 800, 400);

        Assert.Contains("<svg", svg, StringComparison.Ordinal);
        Assert.Contains("<rect", svg, StringComparison.Ordinal);
        Assert.Contains("CUSTOMERS", svg, StringComparison.Ordinal);
        Assert.Contains("<polyline", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildDbml_QuotesMultiWordCatalogTypes()
    {
        var table = new SchemaDiagramTable
        {
            Name = "EVENTS",
            Columns = ["ID", "LABEL", "AT"],
            ColumnTypes = ["INTEGER", "character varying(50)", "timestamp without time zone"],
            PrimaryKeyColumns = ["ID"],
            ForeignKeyColumns = [],
            ReferenceKeys = ["EVENTS"]
        };

        string dbml = SchemaDiagramExport.BuildDbml([table], [], "DB.SCHEMA");

        Assert.Contains("LABEL \"character varying(50)\"", dbml, StringComparison.Ordinal);
        Assert.Contains("AT \"timestamp without time zone\"", dbml, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildDbml_CompositeKeysUseIndexAndCompositeRef()
    {
        var customers = new SchemaDiagramTable
        {
            Name = "CUSTOMERS",
            Columns = ["TENANT", "ID"],
            ColumnTypes = ["INTEGER", "INTEGER"],
            PrimaryKeyColumns = ["TENANT", "ID"],
            ForeignKeyColumns = [],
            ReferenceKeys = ["CUSTOMERS"]
        };
        var orders = new SchemaDiagramTable
        {
            Name = "ORDERS",
            Columns = ["TENANT", "CUSTOMER_ID"],
            ColumnTypes = ["INTEGER", "INTEGER"],
            PrimaryKeyColumns = [],
            ForeignKeyColumns = ["TENANT", "CUSTOMER_ID"],
            ReferenceKeys = ["ORDERS"]
        };
        var fk = new DatabaseForeignKey(
            "FK_COMPOSITE",
            "ORDERS",
            ["TENANT", "CUSTOMER_ID"],
            "CUSTOMERS",
            ["TENANT", "ID"]);

        string dbml = SchemaDiagramExport.BuildDbml([customers, orders], [fk], "DB.SCHEMA");

        Assert.Contains("indexes {", dbml, StringComparison.Ordinal);
        Assert.Contains("(TENANT, ID) [pk]", dbml, StringComparison.Ordinal);
        Assert.DoesNotContain("TENANT INTEGER [pk]", dbml, StringComparison.Ordinal);
        Assert.Contains(
            "Ref: ORDERS.(TENANT, CUSTOMER_ID) > CUSTOMERS.(TENANT, ID)",
            dbml,
            StringComparison.Ordinal);
    }

    [Fact]
    public void LayoutStore_SaveAndLoad_RoundTripsPositions()
    {
        var store = new SchemaDiagramLayoutStore(Path.Combine(_directory, "layouts.json"));
        string key = SchemaDiagramLayoutStore.BuildKey("MAIN", "DB", "SCHEMA");

        store.Save(key, [("ORDERS", 320, 40), ("CUSTOMERS", 0, 0)]);

        var reloaded = new SchemaDiagramLayoutStore(Path.Combine(_directory, "layouts.json")).Load(key);
        Assert.Equal(320, reloaded["orders"].X);
        Assert.Equal(40, reloaded["ORDERS"].Y);
        Assert.Empty(store.Load(SchemaDiagramLayoutStore.BuildKey("MAIN", "DB", "OTHER")));
    }

    [Fact]
    public void ComputeWithTypes_PreservesColumnTypes()
    {
        var (tables, _, _) = SchemaDiagramLayout.ComputeWithTypes(
            [("T", ["A", "B"], ["INTEGER", "TEXT"], ["A"])],
            [],
            "DB",
            "SCHEMA");

        SchemaDiagramTable table = Assert.Single(tables);
        Assert.Equal(["INTEGER", "TEXT"], table.ColumnTypes);
    }
}
