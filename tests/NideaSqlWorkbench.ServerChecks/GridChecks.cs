using System.Reflection;
using Avalonia;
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

        /// <summary>Clicks a column's header.</summary>
        public void ClickHeader(int column, RawInputModifiers keys = RawInputModifiers.None)
        {
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
            var canvas = (Control)typeof(DataGridView).GetField("_canvas", hidden)!.GetValue(Grid)!;
            var left = ((double[])canvas.GetType().GetField("_lefts", hidden)!.GetValue(canvas)!)[column];
            var at = canvas.TranslatePoint(new Point((double)canvas.GetType().GetProperty("RowHeaderWidth")!.GetValue(canvas)! + left + 12, 8), _window)!.Value;
            _window.MouseDown(at, MouseButton.Left, keys);
            _window.MouseUp(at, MouseButton.Left, keys);
            Pump();
        }

        /// <summary>The first column of every row, as shown.</summary>
        public string Ids => string.Join(",", Enumerable.Range(0, Rows.RowCount).Select(r => Rows.GetValue(r, 0)));

        public void Shot(string name)
        {
            if (Environment.GetEnvironmentVariable("NSW_CHECK_SHOTS") is { } folder)
                _window.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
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
            g.Rows.Sort([new(1, 1)]);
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
            g.Rows.Sort([new(1, -1)]);
            Pump();
            g.Grid.CommitEdit();
            c.Same("sorted while a cell is open", $"{update}`so` SET `price` = 55 WHERE `id` = 1 LIMIT 1", g.Changes);
        }
        using (var g = new Shown(c, "SELECT * FROM so"))
        {
            g.Rows.Sort([new(1, -1)]);
            g.Rows.AddRowCommand.Execute(null);
            g.Edit(3, 1, "New");
            g.Rows.DeleteRows([0]);
            c.Same("add a row and delete another", $"DELETE FROM `{c.Schema}`.`so` WHERE `id` = 3 LIMIT 1; INSERT INTO `{c.Schema}`.`so` (`name`) VALUES ('New')", g.Changes);
            g.Rows.RevertCommand.Execute(null);
            c.Check("  and revert", g.Changes == "" && g.Rows.RowCount == 3, g.Changes);
        }
        c.Sql("CREATE TABLE ms(id int primary key, a int, b varchar(5))");
        c.Sql("INSERT INTO ms VALUES(1, 2, 'x'), (2, 1, 'y'), (3, 2, 'y'), (4, 1, 'x'), (5, NULL, 'x')");
        using (var g = new Shown(c, "SELECT * FROM ms ORDER BY id"))
        {
            const RawInputModifiers shift = RawInputModifiers.Shift;
            g.ClickHeader(1);
            c.Same("click a header: sorted by it", "5,2,4,1,3", g.Ids);
            g.ClickHeader(2, shift);
            c.Same("  Shift+click another: then by that", "5,4,2,1,3", g.Ids);
            g.Shot("grid-two-sorts");
            g.ClickHeader(2, shift);
            c.Same("  again: that one descending", "5,2,4,3,1", g.Ids);
            g.ClickHeader(1, shift);
            c.Same("  the first one descending, still first", "3,1,2,4,5", g.Ids);
            g.ClickHeader(1, shift);
            c.Same("  a third time drops it, keeping the other", "2,3,1,4,5", g.Ids);
            g.ClickHeader(1, shift);
            g.ClickHeader(2, RawInputModifiers.Control);
            c.Check("  Ctrl+click selects the column and leaves the sort", g.Grid.Selection == (0, 2, 4, 2) && g.Ids == "2,3,5,4,1", $"{g.Grid.Selection} {g.Ids}");
            g.ClickHeader(1);
            c.Same("  a plain click: by that column alone, ascending", "5,2,4,1,3", g.Ids);
            g.ClickHeader(1);
            g.ClickHeader(1);
            c.Same("  and twice more: back to the query's order", "1,2,3,4,5", g.Ids);
        }
        using (var g = new Shown(c, "SELECT * FROM so"))
        {
            g.Edit(0, 2, "11");
            g.Rows.DeleteRows([0, 1]);
            g.Rows.UndeleteRows([0, 2]);
            c.Same("one of two deleted rows kept after all, with its edit", $"DELETE FROM `{c.Schema}`.`so` WHERE `id` = 2 LIMIT 1; {update}`so` SET `price` = 11 WHERE `id` = 1 LIMIT 1", g.Changes);
            g.Rows.UndeleteRows([1]);
            g.Edit(0, 2, "10");
            c.Check("  both kept, the edit undone: nothing to apply", g.Changes == "" && !g.Rows.HasChanges, g.Changes);
        }
        using (var g = new Shown(c, "SELECT a.id, b.name FROM so a JOIN so b ON b.id = a.id + 1"))
            c.Check("a self-join is read only", !g.Rows.CanEdit);
        using (var g = new Shown(c, "SELECT x.id, x.name FROM so x"))
            c.Check("  a plain alias isn't", g.Rows.CanEdit, g.Rows.ReadOnlyReason);
    }
}
