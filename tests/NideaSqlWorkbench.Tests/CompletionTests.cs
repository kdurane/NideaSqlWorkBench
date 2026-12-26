using NideaSqlWorkbench.Core.Completion;
using NideaSqlWorkbench.Core.Schema;

namespace NideaSqlWorkbench.Tests;

public class CompletionTests
{
    private static CompletionEngine Engine()
    {
        var cache = new SchemaCache(null);
        var shop = new SchemaInfo("shop");
        var customers = new TableInfo("shop", "customers", TableKind.Table);
        customers.Columns.Add(Col("id", "PRI"));
        customers.Columns.Add(Col("name"));
        customers.Columns.Add(Col("email"));
        var orders = new TableInfo("shop", "orders", TableKind.Table);
        orders.Columns.Add(Col("id", "PRI"));
        orders.Columns.Add(Col("customer_id"));
        orders.Columns.Add(Col("total"));
        shop.Tables.Add(customers);
        shop.Tables.Add(orders);
        shop.Routines.Add(new RoutineInfo("refresh_totals", false, "", ""));
        cache.Seed(shop);
        cache.Seed(new SchemaInfo("other"));
        return new CompletionEngine(cache);
    }

    private static ColumnInfo Col(string name, string key = "") =>
        new(name, 1, "int(11)", "int", false, null, key, "", "", null, null, null);

    private static async Task<List<string>> Labels(string sqlWithCaret)
    {
        var caret = sqlWithCaret.IndexOf('|');
        var sql = sqlWithCaret.Remove(caret, 1);
        var r = await Engine().CompleteAsync(sql, caret, "shop");
        return r.Items.Select(i => i.Label).ToList();
    }

    [Fact]
    public async Task TablesAfterFrom()
    {
        var l = await Labels("select * from |");
        Assert.Contains("customers", l);
        Assert.Contains("orders", l);
        Assert.Contains("other", l);
    }

    [Fact]
    public async Task ColumnsByAlias()
    {
        var l = await Labels("select c.| from customers c");
        Assert.Equal(["email", "id", "name"], l);
    }

    [Fact]
    public async Task ColumnsInWhere_AmbiguousAreQualified()
    {
        var l = await Labels("select * from customers c join orders o on o.customer_id = c.id where |");
        Assert.Contains("c.id", l);
        Assert.Contains("o.id", l);
        Assert.Contains("email", l);
        Assert.Contains("total", l);
    }

    [Fact]
    public async Task ColumnsInSelectListBeforeFrom()
    {
        var l = await Labels("select n| from customers");
        Assert.Contains("name", l);
    }

    [Fact]
    public async Task SchemaQualifiedTables()
    {
        var l = await Labels("select * from shop.|");
        Assert.Contains("customers", l);
        Assert.Contains("refresh_totals", l);
    }

    [Fact]
    public async Task InsertColumnList()
    {
        var l = await Labels("insert into orders (customer_id, |");
        Assert.Contains("total", l);
        Assert.DoesNotContain("email", l);
    }

    [Fact]
    public async Task StatementStartAfterSemicolon()
    {
        var l = await Labels("select 1; |");
        Assert.Contains("SELECT", l);
        Assert.Contains("CREATE TABLE", l);
    }

    [Fact]
    public async Task UseGivesSchemas()
    {
        var l = await Labels("use |");
        Assert.Equal(["other", "shop"], l);
    }

    [Fact]
    public async Task NothingInsideString()
    {
        var l = await Labels("select 'abc|");
        Assert.Empty(l);
    }

    [Fact]
    public async Task DataTypeInCreateTable()
    {
        var l = await Labels("create table t (id |");
        Assert.Contains("INT", l);
        Assert.Contains("VARCHAR", l);
    }

    [Fact]
    public async Task CallGivesProcedures()
    {
        var l = await Labels("call |");
        Assert.Contains("refresh_totals", l);
    }

    [Fact]
    public async Task UpdateSetColumns()
    {
        var l = await Labels("update customers set |");
        Assert.Contains("email", l);
    }
}
