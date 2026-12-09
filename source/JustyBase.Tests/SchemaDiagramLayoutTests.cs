using JustyBase.PluginCommon.Models;
using JustyBase.ViewModels.Documents;

namespace JustyBase.Tests;

public sealed class SchemaDiagramLayoutTests
{
    private static (string Name, IReadOnlyList<string> Columns, IReadOnlyList<string> PrimaryKeyColumns) Table(
        string name, params string[] columns) =>
        (name, columns, []);

    private static DatabaseForeignKey Fk(
        string name, string table, string column, string referencedTable, string referencedColumn) =>
        new(name, table, [column], referencedTable, [referencedColumn]);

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
}
