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
        Assert.Equal(42L, n.Current[0]);
        Assert.False(e.HasChanges);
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
