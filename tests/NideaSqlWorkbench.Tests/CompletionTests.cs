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

    /// <summary>What hovering the character after | says: the titles.</summary>
    private static async Task<string> Hover(string sqlWithPointer)
    {
        var at = sqlWithPointer.IndexOf('|');
        var r = await Engine().DescribeAsync(sqlWithPointer.Remove(at, 1), at, "shop");
        return r is null ? "" : string.Join(",", r.Items.Select(i => i.Title));
    }

    [Theory]
    [InlineData("select c.na|me from customers c", "customers.name")]
    [InlineData("select |c.name from customers c", "shop.customers")]
    [InlineData("select email from customers |c", "shop.customers")]
    [InlineData("select `em|ail` from customers", "customers.email")]
    [InlineData("select |id from customers c join orders o on o.customer_id = c.id", "customers.id,orders.id")]
    [InlineData("select 1 from |orders", "shop.orders")]
    [InlineData("select 1 from shop.|orders", "shop.orders")]
    [InlineData("select 1 from |shop.orders", "shop")]
    [InlineData("select shop.orders.|total from shop.orders", "orders.total")]
    [InlineData("insert into orders (|total) values (1)", "orders.total")]
    [InlineData("insert into |orders (total) values (1)", "shop.orders")]
    [InlineData("update orders set |total = 1", "orders.total")]
    [InlineData("call |refresh_totals()", "shop.refresh_totals")]
    [InlineData("use |other", "other")]
    [InlineData("|select id from orders", "")]
    [InlineData("select 'to|tal' from orders", "")]
    [InlineData("select 1 from orders -- |total", "")]
    [InlineData("select id| from orders", "")]
    [InlineData("select id as |total from orders", "")]
    [InlineData("select |nothing from orders", "")]
    public async Task HoverSaysWhatANameIs(string sql, string expected) => Assert.Equal(expected, await Hover(sql));

    private const string LeftPage = "Syntax\n------\n\nLEFT(str,len)\n\nDescription\n-----------\n\nReturns the leftmost _len_ characters from the\nstring str.\n\nMore.\n\n" +
        "Examples\n--------\n\nSELECT LEFT('MariaDB', 5);\n+--------------------+\n| LEFT('MariaDB', 5) |\n+--------------------+\n| Maria              |\n+--------------------+\n\nURL: https://x";

    [Fact]
    public void FunctionHelpIsTheShortVersion() =>
        Assert.Equal(new FunctionHelp("LEFT(str,len)", "Returns the leftmost len characters from the string str.", "LEFT('MariaDB', 5)  →  Maria"), FunctionHelp.Parse("LEFT", LeftPage));

    [Theory]
    [InlineData("select |left(name, 2) from customers", "LEFT(str,len)")]
    [InlineData("select 1 from customers |left join orders o on 1", "")]
    [InlineData("select |lcase(name) from customers", "LCASE")]
    [InlineData("select |insert(name, 1, 1, 'x') from customers", "INSERT")]
    [InlineData("|insert into customers (id) values (1)", "")]
    [InlineData("create table x (a |char(10))", "")]
    [InlineData("select |current_date from customers", "CURRENT_DATE")]
    public async Task HoverExplainsFunctions(string sql, string expected)
    {
        var engine = Engine();
        engine.HelpPage = topic => Task.FromResult(topic switch
        {
            "LEFT" => LeftPage,
            "LCASE" => "Description\n-----------\n\nLCASE() is a synonym for LEFT().",
            "INSERT Function" or "CHAR" or "CURRENT_DATE" => "Description\n-----------\n\nThe function.",
            "INSERT" => "Description\n-----------\n\nThe statement.",
            _ => (string?)null,
        });
        var at = sql.IndexOf('|');
        var info = (await engine.DescribeAsync(sql.Remove(at, 1), at, "shop"))?.Items[0];
        Assert.Equal(expected, info?.Title ?? "");
        if (expected == "LCASE") Assert.Contains("leftmost", info!.Comment);
        if (expected == "INSERT") Assert.Equal("The function.", info!.Comment);
    }

    [Fact]
    public async Task HoverCoversTheWholeName()
    {
        const string sql = "select customer_id from orders";
        var r = await Engine().DescribeAsync(sql, 12, "shop");
        Assert.Equal("customer_id", sql.Substring(r!.Start, r.Length));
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

    // everyday statements: (sql with caret, a label that must come first among names, a label that must not be offered)
    [Theory]
    [InlineData("UPDATE customers SET |", "email", "total")]
    [InlineData("DELETE FROM orders WHERE |", "customer_id", "email")]
    [InlineData("SELECT * FROM customers c JOIN orders o ON o.|", "customer_id", "email")]
    [InlineData("SELECT * FROM orders o LEFT JOIN customers c USING (|", "", "")]
    [InlineData("SELECT o.| FROM orders AS o", "total", "email")]
    [InlineData("SELECT * FROM `shop`.`customers` WHERE |", "email", "total")]
    [InlineData("SELECT * FROM customers WHERE name = 'it''s | here'", "", "email")]
    [InlineData("SELECT * FROM customers -- note |", "", "email")]
    [InlineData("SELECT * FROM customers WHERE id IN (SELECT customer_id FROM orders WHERE |", "total", "")]
    [InlineData("WITH big AS (SELECT * FROM orders) SELECT * FROM big b JOIN customers c ON c.|", "email", "total")]
    [InlineData("SELECT COUNT(*) FROM orders GROUP BY |", "customer_id", "")]
    [InlineData("SELECT * FROM orders ORDER BY total DESC LIMIT 10;\nSELECT * FROM customers WHERE |", "email", "total")]
    [InlineData("INSERT INTO orders (customer_id, |", "total", "email")]
    [InlineData("SELECT * FROM customers WHERE email LIKE \"a|", "", "email")]
    public async Task EverydayStatements(string sql, string offered, string notOffered)
    {
        var labels = await Labels(sql);
        if (offered.Length > 0) Assert.Contains(offered, labels);
        if (notOffered.Length > 0) Assert.DoesNotContain(notOffered, labels);
    }
}
