using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using NideaSqlWorkbench.Controls;
using NideaSqlWorkbench.ViewModels;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>Typing in the results grid: the edit has to land on the record that was on screen.</summary>
internal static class GridChecks
{
    private sealed class Shown : IDisposable
    {
        private readonly Window _window;

        public Shown(CheckContext c, string sql)
        {
            Rows = new ResultSetViewModel(c.Query(sql), 1, c.Schema, _ => Task.CompletedTask);
            Grid = new DataGridView { Source = Rows };
            _window = new Window { Width = 600, Height = 300, Content = Grid };
            _window.Show();
            Pump();
        }

        public ResultSetViewModel Rows { get; }
        public DataGridView Grid { get; }
        public TextBox Editor => (TextBox)typeof(DataGridView).GetField("_editor", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Grid)!;
        public string Changes => string.Join("; ", Rows.Data.GenerateStatements());

        /// <summary>Opens a cell, puts text in it (null: leaves it), and presses a key.</summary>
        public void Edit(int row, int column, string? text, PhysicalKey key = PhysicalKey.Enter)
        {
            Grid.SelectCell(row, column);
            EditCurrent(text, key);
        }

        public void EditCurrent(string? text, PhysicalKey key = PhysicalKey.Enter)
        {
            Grid.BeginEdit();
            Pump();
            if (text is not null) Editor.Text = text;
            _window.KeyPressQwerty(key, RawInputModifiers.None);
            Pump();
        }

        public void Dispose() => _window.Close();
    }

    public static void Run(CheckContext c)
    {
        c.Sql("CREATE TABLE so(id int primary key, name varchar(20), price int)");
        c.Sql("INSERT INTO so VALUES(1, 'Apple', 10), (2, 'Banana', 20), (3, 'Cherry', 30)");
        c.Sql("CREATE TABLE nn(id int primary key, a varchar(10), m text, bl blob, sm blob)");
        c.Sql("INSERT INTO nn VALUES(1, NULL, 'line1\\nline2', REPEAT('x', 2000), 'hi')");
        var update = $"UPDATE `{c.Schema}`.";

        foreach (var (column, what) in new[] { (1, "NULL"), (2, "several lines"), (3, "a blob"), (4, "a few bytes") })
            using (var g = new Shown(c, "SELECT * FROM nn"))
            {
                g.Edit(0, column, null);
                c.Same($"opening and leaving {what} changes nothing", "", g.Changes);
            }
        using (var g = new Shown(c, "SELECT * FROM nn"))
        {
            var asked = 0;
            g.Grid.EditInWindow += () => asked++;
            g.Grid.SelectCell(0, 3);
            g.Grid.BeginEdit("z");
            Pump();
            c.Check("typing on a blob asks for the value window", asked == 1 && !g.Grid.IsEditing && g.Changes == "", g.Changes);
        }
        using (var g = new Shown(c, "SELECT * FROM so"))
        {
            g.Rows.Sort(1, 1);
            g.Edit(0, 1, "Zucchini", PhysicalKey.Tab);
            g.EditCurrent("99");
            c.Same("editing the sorted column, then the next", $"{update}`so` SET `name` = 'Zucchini', `price` = 99 WHERE `id` = 1 LIMIT 1", g.Changes);
        }
        using (var g = new Shown(c, "SELECT * FROM so"))
        {
            g.Rows.FilterText = "an";
            g.Edit(0, 1, "Kiwi", PhysicalKey.Tab);
            g.EditCurrent("77");
            c.Same("editing a row out of the filter, then its next cell", $"{update}`so` SET `name` = 'Kiwi', `price` = 77 WHERE `id` = 2 LIMIT 1", g.Changes);
        }
        using (var g = new Shown(c, "SELECT * FROM so"))
        {
            g.Grid.SelectCell(0, 2);
            g.Grid.BeginEdit("55");
            g.Rows.Sort(1, -1);
            Pump();
            g.Grid.CommitEdit();
            c.Same("sorted while a cell is open", $"{update}`so` SET `price` = 55 WHERE `id` = 1 LIMIT 1", g.Changes);
        }
        using (var g = new Shown(c, "SELECT * FROM so"))
        {
            g.Rows.Sort(1, -1);
            g.Rows.AddRowCommand.Execute(null);
            g.Edit(3, 1, "New");
            g.Rows.DeleteRows([0]);
            c.Same("add a row and delete another", $"DELETE FROM `{c.Schema}`.`so` WHERE `id` = 3 LIMIT 1; INSERT INTO `{c.Schema}`.`so` (`name`) VALUES ('New')", g.Changes);
            g.Rows.RevertCommand.Execute(null);
            c.Check("  and revert", g.Changes == "" && g.Rows.RowCount == 3, g.Changes);
        }
        using (var g = new Shown(c, "SELECT a.id, b.name FROM so a JOIN so b ON b.id = a.id + 1"))
            c.Check("a self-join is read only", !g.Rows.CanEdit);
        using (var g = new Shown(c, "SELECT x.id, x.name FROM so x"))
            c.Check("  a plain alias isn't", g.Rows.CanEdit, g.Rows.ReadOnlyReason);
    }
}
