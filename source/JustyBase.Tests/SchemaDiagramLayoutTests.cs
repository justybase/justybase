using Avalonia;
using JustyBase.PluginCommon.Models;
using JustyBase.ViewModels.Documents;
using JustyBase.Views.Documents;

namespace JustyBase.Tests;

public sealed class SchemaDiagramLayoutTests
{
    private static (string Name, IReadOnlyList<string> Columns, IReadOnlyList<string> PrimaryKeyColumns) Table(
        string name, params string[] columns) =>
        (name, columns, []);

    private static DatabaseForeignKey Fk(
        string name, string table, string column, string referencedTable, string referencedColumn,
        string? referencedDatabase = null, string? referencedSchema = null) =>
        new(name, table, [column], referencedTable, [referencedColumn], referencedDatabase, referencedSchema);

    [Fact]
    public void Compute_places_referenced_tables_in_earlier_levels()
    {
        (IReadOnlyList<SchemaDiagramTable> tables, double width, double height) = SchemaDiagramLayout.Compute(
            [Table("ORDERS", "Id", "CustomerId"), Table("CUSTOMERS", "Id", "Name")],
            [Fk("fk_orders_customer", "ORDERS", "CustomerId", "CUSTOMERS", "Id")]);

        SchemaDiagramTable customers = tables.Single(table => table.Name == "CUSTOMERS");
        SchemaDiagramTable orders = tables.Single(table => table.Name == "ORDERS");

        Assert.Equal(0, customers.X);
        Assert.True(orders.X > customers.X + customers.Width);
        Assert.Equal(["CustomerId"], orders.ForeignKeyColumns);
        Assert.True(width >= orders.X + orders.Width);
        Assert.True(height >= customers.Height);
    }

    [Fact]
    public void Compute_breaks_fk_cycles_without_hanging()
    {
        (IReadOnlyList<SchemaDiagramTable> tables, _, _) = SchemaDiagramLayout.Compute(
            [Table("A", "Id", "BId"), Table("B", "Id", "AId")],
            [
                Fk("fk_a_b", "A", "BId", "B", "Id"),
                Fk("fk_b_a", "B", "AId", "A", "Id"),
            ]);

        Assert.Equal(2, tables.Count);
        Assert.Equal(2, tables.Select(static table => table.X).Distinct().Count());
    }

    [Fact]
    public void Compute_empty_schema_has_zero_canvas()
    {
        (IReadOnlyList<SchemaDiagramTable> tables, double width, double height) =
            SchemaDiagramLayout.Compute([], []);

        Assert.Empty(tables);
        Assert.Equal(0, width);
        Assert.Equal(0, height);
    }

    [Fact]
    public void Compute_represents_external_targets_as_qualified_boxes()
    {
        DatabaseForeignKey fk = Fk(
            "fk_orders_customer", "ORDERS", "CustomerId", "CUSTOMERS", "Id",
            referencedDatabase: "OTHERDB", referencedSchema: "SALES");

        (IReadOnlyList<SchemaDiagramTable> tables, _, _) = SchemaDiagramLayout.Compute(
            [Table("ORDERS", "Id", "CustomerId"), Table("CUSTOMERS", "Id", "Name")],
            [fk],
            "JUST_DATA",
            "PUBLIC");

        SchemaDiagramTable external = Assert.Single(tables.Where(static table => table.IsExternal));
        SchemaDiagramTable localCustomers = tables.Single(static table =>
            !table.IsExternal && table.Name == "CUSTOMERS");
        SchemaDiagramTable orders = tables.Single(static table => table.Name == "ORDERS");

        Assert.Equal("OTHERDB.SALES.CUSTOMERS", external.Name);
        Assert.Equal(["Id"], external.Columns);
        Assert.Contains(SchemaDiagramLayout.ReferenceKey(fk), external.ReferenceKeys);
        Assert.DoesNotContain(SchemaDiagramLayout.ReferenceKey(fk), localCustomers.ReferenceKeys);
        Assert.True(external.X < orders.X);
    }

    [Fact]
    public void Compute_schema_qualified_foreign_key_inside_the_diagram_stays_local()
    {
        DatabaseForeignKey fk = Fk(
            "fk_orders_customer", "ORDERS", "CustomerId", "CUSTOMERS", "Id",
            referencedDatabase: "JUST_DATA", referencedSchema: "PUBLIC");

        (IReadOnlyList<SchemaDiagramTable> tables, _, _) = SchemaDiagramLayout.Compute(
            [Table("ORDERS", "Id", "CustomerId"), Table("CUSTOMERS", "Id")],
            [fk],
            "JUST_DATA",
            "PUBLIC");

        Assert.DoesNotContain(tables, static table => table.IsExternal);
        Assert.Contains(SchemaDiagramLayout.ReferenceKey(fk), tables.Single(static table => table.Name == "CUSTOMERS").ReferenceKeys);
    }

    [Fact]
    public void Compute_merges_multiple_external_references_into_one_box()
    {
        (IReadOnlyList<SchemaDiagramTable> tables, _, _) = SchemaDiagramLayout.Compute(
            [Table("ORDERS", "Id", "CustomerId", "CustomerCode")],
            [
                Fk("fk_orders_customer", "ORDERS", "CustomerId", "CUSTOMERS", "Id",
                    referencedSchema: "SALES"),
                Fk("fk_orders_customer_code", "ORDERS", "CustomerCode", "CUSTOMERS", "Code",
                    referencedSchema: "SALES"),
            ],
            "JUST_DATA",
            "PUBLIC");

        SchemaDiagramTable external = Assert.Single(tables.Where(static table => table.IsExternal));
        Assert.Equal("SALES.CUSTOMERS", external.Name);
        Assert.Equal(["Id", "Code"], external.Columns);
    }

    [Fact]
    public void ReferenceKey_qualifies_with_the_fields_the_engine_reported()
    {
        Assert.Equal("CUSTOMERS", SchemaDiagramLayout.ReferenceKey(Fk("f", "T", "C", "CUSTOMERS", "Id")));
        Assert.Equal("SALES.CUSTOMERS", SchemaDiagramLayout.ReferenceKey(
            Fk("f", "T", "C", "CUSTOMERS", "Id", referencedSchema: "SALES")));
        Assert.Equal("OTHERDB.SALES.CUSTOMERS", SchemaDiagramLayout.ReferenceKey(
            Fk("f", "T", "C", "CUSTOMERS", "Id", referencedDatabase: "OTHERDB", referencedSchema: "SALES")));
    }

    private static SchemaDiagramTable DiagramTable(string name, double x, params string[] columns) => new()
    {
        Name = name,
        Columns = columns,
        PrimaryKeyColumns = [],
        ForeignKeyColumns = [],
        X = x,
    };

    [Fact]
    public void Edge_anchors_face_each_other_when_the_parent_is_left()
    {
        SchemaDiagramTable customers = DiagramTable("CUSTOMERS", 0, "Id");
        SchemaDiagramTable orders = DiagramTable("ORDERS", 320, "CustomerId");

        (Point start, Point end, double elbowX) = SchemaDiagramControl.ComputeEdgeAnchors(
            orders, childY: 50, customers, parentY: 40);

        Assert.Equal(320, start.X);   // child's left edge
        Assert.Equal(50, start.Y);
        Assert.Equal(230, end.X);     // parent's right edge
        Assert.Equal(40, end.Y);
        Assert.True(elbowX > end.X && elbowX < start.X);
    }

    [Fact]
    public void Edge_anchors_flip_when_a_table_was_dragged_past_its_parent()
    {
        SchemaDiagramTable orders = DiagramTable("ORDERS", 0, "CustomerId");
        SchemaDiagramTable customers = DiagramTable("CUSTOMERS", 320, "Id");

        (Point start, Point end, double elbowX) = SchemaDiagramControl.ComputeEdgeAnchors(
            orders, childY: 50, customers, parentY: 40);

        Assert.Equal(230, start.X);   // child's right edge
        Assert.Equal(320, end.X);     // parent's left edge
        Assert.True(elbowX > start.X && elbowX < end.X);
    }
}
