using NideaSqlWorkbench.Core.Db;

namespace NideaSqlWorkbench.Tests;

public class EditableResultTests
{
    private static QueryResult Result(bool withKey = true) => new()
    {
        Sql = "select * from t",
        Columns =
        [
            new ResultColumn("id", "INT", typeof(int), "t", "shop", "id", withKey, false, false, true, false, 11),
            new ResultColumn("name", "VARCHAR", typeof(string), "t", "shop", "name", false, false, true, false, false, 50),
        ],
        Rows = [[1, "a"], [2, "b'c"]],
    };

    [Fact]
    public void GeneratesUpdateInsertDelete()
    {
        var e = new EditableResult(Result(), "shop");
        Assert.True(e.CanEdit);
        e.SetValue(e.Rows[0], 1, "x");
        e.Delete(e.Rows[1]);
        var n = e.AddRow();
        e.SetValue(n, 1, "new");
        var sql = e.GenerateStatements();
        Assert.Equal([
            "DELETE FROM `shop`.`t` WHERE `id` = 2 LIMIT 1",
            "UPDATE `shop`.`t` SET `name` = 'x' WHERE `id` = 1 LIMIT 1",
            "INSERT INTO `shop`.`t` (`name`) VALUES ('new')",
        ], sql);
    }

    [Fact]
    public void UnchangedValueIsNotAnEdit()
    {
        var e = new EditableResult(Result(), "shop");
        e.SetValue(e.Rows[0], 0, "1");
        Assert.False(e.HasChanges);
    }

    [Theory]
    [InlineData("a'")]
    [InlineData("'a")]
    [InlineData("'a'")]
    public void QuoteAtTheEndIsAnEdit(string typed)
    {
        var e = new EditableResult(Result(), "shop");
        e.SetValue(e.Rows[0], 1, typed);
        Assert.Equal([$"UPDATE `shop`.`t` SET `name` = '{typed.Replace("'", "''")}' WHERE `id` = 1 LIMIT 1"], e.GenerateStatements());
        e.SetValue(e.Rows[0], 1, "a");
        Assert.False(e.HasChanges);
    }

    [Fact]
    public void NoEditsWhileSaving()
    {
        var e = new EditableResult(Result(), "shop");
        e.SetValue(e.Rows[0], 1, "x");
        e.IsSaving = true;
        e.SetValue(e.Rows[1], 1, "y");
        e.Delete(e.Rows[1]);
        e.AddRow();
        e.Revert();
        e.AcceptChanges([]);
        e.IsSaving = false;
        Assert.Equal(2, e.Rows.Count);
        Assert.Equal("x", e.Rows[0].Current[1]);
        Assert.Equal("b'c", e.Rows[1].Current[1]);
        e.SetValue(e.Rows[1], 1, "y");
        Assert.True(e.HasChanges);
    }

    [Fact]
    public void SelfJoinIsReadOnly()
    {
        // SELECT e.id, m.name FROM emp e JOIN emp m: the name belongs to another row than the id
        static ResultColumn Col(string name, string alias, bool key) =>
            new(name, "VARCHAR", typeof(string), "emp", "shop", name, key, false, true, false, false, 50) { TableAlias = alias };
        static QueryResult Of(string first, string second) => new() { Sql = "", Columns = [Col("id", first, true), Col("name", second, false)], Rows = [["2", "Ann"]] };
        Assert.False(new EditableResult(Of("e", "m"), "shop").CanEdit);
        Assert.True(new EditableResult(Of("e", "e"), "shop").CanEdit);
    }

    [Fact]
    public void ReadOnlyWithoutKey()
    {
        var e = new EditableResult(Result(withKey: false), "shop");
        Assert.False(e.CanEdit);
        Assert.Contains("primary key", e.ReadOnlyReason);
    }

    [Fact]
    public void AcceptFillsAutoIncrement()
    {
        var e = new EditableResult(Result(), "shop");
        var n = e.AddRow();
        e.SetValue(n, 1, "z");
        e.AcceptChanges([42]);
        Assert.Equal(42, n.Current[0]);   // as the column's type, like the rows read
        Assert.False(e.HasChanges);
    }

    private static ResultColumn Col(string name, Type type, string typeName = "INT", bool key = false) =>
        new(name, typeName, type, "t", "shop", name, key, false, true, false, type == typeof(byte[]), 11);

    [Fact]
    public void PartOfACompositeKeyIsReadOnly()
    {
        var r = new QueryResult { Sql = "q", Columns = [Col("a", typeof(int), key: true), Col("v", typeof(string), "VARCHAR")], Rows = [[1, "x"]], TableKey = ["a", "b"] };
        var e = new EditableResult(r, "shop");
        Assert.False(e.CanEdit);
        Assert.Contains("b", e.ReadOnlyReason);
    }

    [Fact]
    public void TableWithoutKeyIsReadOnly()
    {
        var r = new QueryResult { Sql = "q", Columns = [Col("a", typeof(int), key: true)], Rows = [[1]], TableKey = [] };
        Assert.False(new EditableResult(r, "shop").CanEdit);
    }

    [Fact]
    public void UsesTheTableKeyEvenWithAliases()
    {
        var r = new QueryResult
        {
            Sql = "q",
            Columns = [new("x", "INT", typeof(int), "t", "shop", "b", true, false, false, false, false, 11), Col("a", typeof(int), key: true), Col("v", typeof(string), "VARCHAR")],
            Rows = [[2, 1, "x"]], TableKey = ["a", "b"],
        };
        var e = new EditableResult(r, "shop");
        e.SetValue(e.Rows[0], 2, "y");
        Assert.Equal(["UPDATE `shop`.`t` SET `v` = 'y' WHERE `a` = 1 AND `b` = 2 LIMIT 1"], e.GenerateStatements());
    }

    [Fact]
    public void DateKeyIsWrittenAsSqlDate()
    {
        var r = new QueryResult { Sql = "q", Columns = [Col("d", typeof(MySqlConnector.MySqlDateTime), "DATE", key: true), Col("v", typeof(string), "VARCHAR")],
            Rows = [[new MySqlConnector.MySqlDateTime(2026, 1, 2, 0, 0, 0, 0), "x"]] };
        var e = new EditableResult(r, "shop");
        e.SetValue(e.Rows[0], 1, "y");
        Assert.Equal(["UPDATE `shop`.`t` SET `v` = 'y' WHERE `d` = '2026-01-02 00:00:00' LIMIT 1"], e.GenerateStatements());
    }

    [Fact]
    public void TypedTextBecomesTheColumnsType()
    {
        var r = new QueryResult { Sql = "q", Columns = [Col("id", typeof(int), key: true), Col("flag", typeof(ulong), "BIT"), Col("bin", typeof(byte[]), "VARBINARY"), Col("n", typeof(decimal), "NEWDECIMAL")],
            Rows = [[1, 1UL, new byte[] { 1 }, 1.5m]] };
        var e = new EditableResult(r, "shop");
        Assert.True(e.TrySetText(e.Rows[0], 1, "0", out _));
        Assert.True(e.TrySetText(e.Rows[0], 2, "0xABCD", out _));
        Assert.True(e.TrySetText(e.Rows[0], 3, " 2.25 ", out _));
        Assert.Equal(["UPDATE `shop`.`t` SET `flag` = 0, `bin` = 0xABCD, `n` = 2.25 WHERE `id` = 1 LIMIT 1"], e.GenerateStatements());
        Assert.False(e.TrySetText(e.Rows[0], 3, "abc", out var error));
        Assert.Contains("not a number", error);
        Assert.False(e.TrySetText(e.Rows[0], 0, "99999999999", out error));
        Assert.Contains("out of range", error);
        Assert.True(e.TrySetText(e.Rows[0], 1, "b'1'", out _));
        Assert.Equal(1UL, e.Rows[0].Current[1]);
        Assert.False(e.Rows[0].Modified[1]);   // back to the value as read
    }

    [Fact]
    public void WideDecimalKeepsEveryDigit()
    {
        var r = new QueryResult { Sql = "q", Columns = [Col("id", typeof(int), key: true), Col("n", typeof(decimal), "NEWDECIMAL")], Rows = [[1, 1m]] };
        var e = new EditableResult(r, "shop");
        Assert.True(e.TrySetText(e.Rows[0], 1, "12345678901234567890.0123456789", out _));
        Assert.Equal(["UPDATE `shop`.`t` SET `n` = '12345678901234567890.0123456789' WHERE `id` = 1 LIMIT 1"], e.GenerateStatements());
    }

    [Fact]
    public void SameColumnTwiceChangesTogether()
    {
        var r = new QueryResult { Sql = "q", Columns = [Col("id", typeof(int), key: true), Col("v", typeof(string), "VARCHAR"), Col("v", typeof(string), "VARCHAR")], Rows = [[1, "a", "a"]] };
        var e = new EditableResult(r, "shop");
        e.SetValue(e.Rows[0], 2, "b");
        Assert.Equal("b", e.Rows[0].Current[1]);
        Assert.Equal(["UPDATE `shop`.`t` SET `v` = 'b' WHERE `id` = 1 LIMIT 1"], e.GenerateStatements());
    }

    [Fact]
    public void ReadOnlyUntilTheKeyArrives()
    {
        var e = new EditableResult(Result(), "shop", keyPending: true);
        Assert.False(e.CanEdit);
        var changed = 0;
        e.Changed += () => changed++;
        e.SetTableKey(["id"]);
        Assert.True(e.CanEdit);
        Assert.Equal(1, changed);
        var partial = new EditableResult(Result(), "shop", keyPending: true);
        partial.SetTableKey(["id", "other"]);
        Assert.False(partial.CanEdit);
    }

    [Fact]
    public void UpdateAndDeleteCarryARowCheck()
    {
        var e = new EditableResult(Result(), "shop");
        e.SetValue(e.Rows[0], 1, "x");
        e.Delete(e.Rows[1]);
        e.AddRow();
        var changes = e.GenerateChanges();
        Assert.Equal("SELECT 1 FROM `shop`.`t` WHERE `id` = 2", changes[0].RowExistsSql);
        Assert.Equal("SELECT 1 FROM `shop`.`t` WHERE `id` = 1", changes[1].RowExistsSql);
        Assert.True(changes[2].IsInsert);
        Assert.Null(changes[2].RowExistsSql);
    }
}

public class TabWorkspaceStoreTests
{
    [Fact]
    public void RoundTrips()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mdbwb-ws-" + Guid.NewGuid());
        try
        {
            var store = new NideaSqlWorkbench.Core.Connections.TabWorkspaceStore(dir);
            Assert.Null(store.Load("abc"));
            store.Save("abc", new() { ActiveIndex = 1, Tabs = [new() { Title = "Query 1", Text = "select 1", Schema = "shop", Caret = 3 }, new() { Title = "x.sql", FilePath = "/x.sql", IsDirty = true }] });
            var ws = store.Load("abc")!;
            Assert.Equal(1, ws.ActiveIndex);
            Assert.Equal("select 1", ws.Tabs[0].Text);
            Assert.True(ws.Tabs[1].IsDirty);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
