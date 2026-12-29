using NideaSqlWorkbench.ViewModels;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>An SQL tab: connections that drop, transactions, and saving grid edits.</summary>
internal static class SqlEditorChecks
{
    public static void Run(CheckContext c)
    {
        c.Sql("CREATE TABLE tx(id int primary key, v int, s varchar(20))");
        c.Sql("INSERT INTO tx VALUES(1, 0, 'a'), (2, 0, 'b')");
        string Values() => c.Value("SELECT GROUP_CONCAT(id, '=', v ORDER BY id) FROM tx");
        var errors = c.Dialogs.Errors;
        var editor = new SqlEditorViewModel(c.Connection, c.Shell, "check", c.Schema, "");
        PumpUntil(() => !editor.IsConnecting);

        void Run(string sql)
        {
            errors.Clear();
            editor.Document.Text = sql;
            Await(editor.ExecuteAllCommand.ExecuteAsync(null));
            Pump(50);
        }
        void Commit()
        {
            errors.Clear();
            Await(editor.CommitCommand.ExecuteAsync(null));
        }

        Run("START TRANSACTION; UPDATE tx SET v = 1 WHERE id = 1");
        c.Drop(editor);
        Run("UPDATE tx SET v = 1 WHERE id = 2");
        c.Check("a script after a lost transaction isn't run", Values() == "1=0,2=0" && errors.Count == 1 && !editor.IsBusy, Values());
        Run("UPDATE tx SET v = 2 WHERE id = 2");
        c.Check("  but is the next time", Values() == "1=0,2=2" && errors.Count == 0, Values());
        Run("START TRANSACTION; UPDATE tx SET v = 3 WHERE id = 1; COMMIT");
        c.Drop(editor);
        Run("UPDATE tx SET v = 3 WHERE id = 2");
        c.Check("a drop after COMMIT is no matter", Values() == "1=3,2=3" && errors.Count == 0, Values());
        Run("SET @x = 5");
        c.Drop(editor);
        Run("UPDATE tx SET v = @x");
        c.Check("a script after a lost variable isn't run", Values() == "1=3,2=3" && errors.Count == 1, Values());
        Run("START TRANSACTION; UPDATE tx SET v = 9");
        c.Drop(editor);
        Commit();
        c.Check("COMMIT of a lost transaction says so", Values() == "1=3,2=3" && errors.Count == 1, Values());

        Run("SELECT * FROM tx");
        var grid = editor.Results[0];
        PumpUntil(() => grid.CanEdit);
        void Apply()
        {
            errors.Clear();
            Await(grid.ApplyCommand.ExecuteAsync(null));
        }
        Run("START TRANSACTION; UPDATE tx SET v = 9 WHERE id = 1");
        c.Drop(editor);
        grid.TrySetValue(1, 1, "77");
        Apply();
        c.Check("grid edits after a lost transaction aren't saved, but kept", Values() == "1=3,2=3" && errors.Count == 1 && grid is { HasChanges: true, CanEdit: true }, Values());

        c.Dialogs.OnConfirm = () =>
        {
            grid.TrySetValue(0, 2, "LATE");
            grid.AddRowCommand.Execute(null);
            grid.RevertCommand.Execute(null);
        };
        Apply();
        c.Dialogs.OnConfirm = null;
        c.Check("no edits while saving", Values() == "1=3,2=77" && grid.GetValue(0, 2) is "a" && grid is { RowCount: 2, HasChanges: false, CanEdit: true }, Values());
        grid.TrySetValue(0, 2, "a'");
        Apply();
        c.Same("an apostrophe at the end is saved", "a'", c.Value("SELECT s FROM tx WHERE id = 1"));

        editor.AutoCommit = false;
        Pump(200);
        grid.TrySetValue(1, 1, "80");
        Apply();
        c.Same("autocommit off: grid edits wait", "1=3,2=77", Values());
        Commit();
        c.Same("  for COMMIT", "1=3,2=80", Values());
        grid.TrySetValue(1, 1, "81");
        Apply();
        c.Same("  the next ones too", "1=3,2=80", Values());
        c.Drop(editor);
        Commit();
        c.Check("  and their loss is noticed", Values() == "1=3,2=80" && errors.Count == 1, Values());
        editor.Closed();
        Pump(50);
    }
}
