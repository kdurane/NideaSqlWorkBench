using System.Text;
using NideaSqlWorkbench.Core.Transfer;
using NideaSqlWorkbench.ViewModels;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>What asks before something is lost, and what must never run or be rewritten by itself.</summary>
internal static class SafetyChecks
{
    private sealed class FakeView : ISqlEditorView
    {
        public int CaretOffset { get; set; }
        public int SelectionStart { get; set; }
        public int SelectionLength { get; set; }
        public void Select(int start, int length) { }
        public void MarkError(int start, int length, string message) { }
        public void ClearErrors() { }
        public void FocusEditor() { }
    }

    public static void Run(CheckContext c)
    {
        c.Sql("CREATE TABLE s(id int primary key, v int)");
        c.Sql("INSERT INTO s VALUES(1, 1), (2, 2), (3, 3)");
        var asked = c.Dialogs.Questions;
        var editor = new SqlEditorViewModel(c.Connection, c.Shell, "check", c.Schema, "") { View = new FakeView() };
        var view = (FakeView)editor.View!;
        PumpUntil(() => !editor.IsConnecting);
        void Run(string sql)
        {
            view.SelectionLength = 0;
            editor.Document.Text = sql;
            Await(editor.ExecuteAllCommand.ExecuteAsync(null));
            Pump(50);
        }
        bool Closes(WorkbenchDocument d)
        {
            asked.Clear();
            return Await(d.ConfirmCloseAsync());
        }

        // ---- explain
        foreach (var sql in new[] { "SELECT * FROM s; DELETE FROM s", "SELECT 1; ; DROP TABLE s;", "DELETE FROM s; SELECT 1" })
        {
            editor.Document.Text = sql;
            view.SelectionLength = sql.Length;
            Await(editor.ExplainCommand.ExecuteAsync(null));
        }
        c.Same("explaining several statements runs none of them", "3", c.Value("SELECT COUNT(*) FROM s"));
        editor.Document.Text = "DELETE FROM s WHERE id = 1;";
        view.SelectionLength = 0;
        Await(editor.ExplainCommand.ExecuteAsync(null));
        c.Check("explaining a DELETE shows its plan and deletes nothing", c.Value("SELECT COUNT(*) FROM s") == "3" && c.Shell.ActiveDocument is ExplainViewModel, c.Shell.ActiveDocument);

        // ---- safe updates
        Run("DELETE FROM s");
        c.Same("safe updates is on by default", "3", c.Value("SELECT COUNT(*) FROM s"));

        // ---- closing
        editor.IsScratch = true;
        c.Check("nothing open: closes without asking", Closes(editor) && asked.Count == 0, string.Join(",", asked));
        Run("START TRANSACTION; UPDATE s SET v = 10 WHERE id = 1");
        c.Dialogs.Choice = null;
        c.Check("an open transaction: asks, and Cancel keeps the tab", !Closes(editor) && asked is ["Open transaction"] && c.Value("SELECT v FROM s WHERE id = 1") == "1");
        c.Dialogs.Choice = 0;
        c.Check("  Commit and close commits", Closes(editor) && c.Value("SELECT v FROM s WHERE id = 1") == "10");
        Run("START TRANSACTION; UPDATE s SET v = 20 WHERE id = 1");
        c.Dialogs.Choice = 1;
        c.Check("  Roll back and close doesn't", Closes(editor) && c.Value("SELECT v FROM s WHERE id = 1") == "10");
        Run("START TRANSACTION; UPDATE s SET v = 30 WHERE id = 1");
        c.Drop(editor);
        c.Dialogs.Choice = 0;
        c.Dialogs.Errors.Clear();
        c.Check("  a COMMIT that fails keeps the tab", !Closes(editor) && c.Dialogs.Errors.Count == 1);

        var table = new TableEditorViewModel(c.Connection, c.Shell, c.Schema, "s");
        PumpUntil(() => table.Columns.Count == 2 && !table.IsNew);
        Pump(300);
        c.Check("an unchanged table editor closes without asking", Closes(table) && asked.Count == 0);
        table.Columns[1].Name = "renamed";
        c.Dialogs.Answer = _ => false;
        c.Check("  a changed one asks", !Closes(table) && asked is ["Unapplied changes"]);
        var fresh = new TableEditorViewModel(c.Connection, c.Shell, c.Schema, null);
        Pump(300);
        c.Check("  an untouched new one doesn't", Closes(fresh) && asked.Count == 0, string.Join(",", asked));
        fresh.Comment = "x";
        c.Check("  a filled-in one does", !Closes(fresh) && asked.Count == 1);

        // ---- running work
        var big = Path.Combine(c.Folder, "slow.sql");
        File.WriteAllText(big, "SELECT SLEEP(30);\n");
        var import = new DataImportViewModel(c.Connection, c.Shell) { Path = big };
        c.Dialogs.Answer = _ => true;
        var running = import.StartCommand.ExecuteAsync(null);
        PumpUntil(() => import.IsRunning);
        c.Dialogs.Answer = _ => false;
        c.Check("a running restore asks before closing", !Closes(import) && asked is ["Still running"] && import.IsRunning);
        c.Dialogs.Answer = _ => true;
        c.Check("  and stops if told to", Closes(import) && !import.IsRunning, import.Status);
        Await(running);

        // ---- name clash
        c.Sql("CREATE VIEW mine AS SELECT 1 AS one");
        var view2 = new ObjectEditorViewModel(c.Connection, c.Shell, c.Schema, "VIEW", null, "CREATE VIEW mine AS SELECT 2 AS two", savedEdited: true);
        c.Dialogs.Answer = q => q != "Name in use";
        asked.Clear();
        Await(view2.ApplyCommand.ExecuteAsync(null));
        c.Check("a new view doesn't replace another of that name unasked", asked is ["Name in use"] && c.Value("SELECT GROUP_CONCAT(COLUMN_NAME) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = '" + c.Schema + "' AND TABLE_NAME = 'mine'") == "one", string.Join(",", asked));
        c.Dialogs.Answer = _ => true;

        // ---- production
        c.Profile.IsProduction = true;
        c.Dialogs.Answer = q => q != "Production server";
        asked.Clear();
        Run("SELECT 1; TRUNCATE TABLE s");
        c.Check("production: TRUNCATE asks, and No runs nothing", asked is ["Production server"] && c.Value("SELECT COUNT(*) FROM s") == "3");
        asked.Clear();
        Run("SELECT * FROM s; UPDATE s SET v = 5 WHERE id = 2");
        c.Check("  ordinary statements don't", asked.Count == 0 && c.Value("SELECT v FROM s WHERE id = 2") == "5");
        c.Profile.IsProduction = false;
        c.Dialogs.Answer = _ => true;

        // ---- many results
        Run(string.Concat(Enumerable.Range(0, 70).Select(i => $"SELECT {i};\n")));
        c.Same("result tabs are capped", SqlEditorViewModel.MaxResults.ToString(), editor.Results.Count.ToString());

        // ---- keep-alive
        var session = SessionOf(editor);
        var before = session.ConnectionId;
        Await(Task.Run(() => session.ExecuteAsync("SET SESSION wait_timeout = 28800")));
        typeof(Core.Db.DbSession).GetField("_lastUsed", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(session, Environment.TickCount64 - 400_000);
        c.Sql($"SET @n = (SELECT TIME_MS FROM information_schema.PROCESSLIST WHERE ID = {before})");
        Pump(500);
        Await(session.KeepAliveAsync(300));
        c.Check("an idle connection is pinged", c.Value($"SELECT TIME_MS < 450 FROM information_schema.PROCESSLIST WHERE ID = {before}") == "1");

        Encodings(c, editor);
        editor.Closed();
        Pump(50);
    }

    private static void Encodings(CheckContext c, SqlEditorViewModel editor)
    {
        var path = Path.Combine(c.Folder, "script.sql");
        var original = Encoding.Latin1.GetBytes("SELECT 'caf\xE9';\r\n-- \x80 euro\n");
        File.WriteAllBytes(path, original);
        editor.Document.Text = "";
        c.Dialogs.Open = c.Dialogs.SaveAs = path;
        c.Dialogs.Choice = 0;
        c.Dialogs.Questions.Clear();
        Await(editor.OpenFileCommand.ExecuteAsync(null));
        c.Check("a Windows-1252 script opens right", editor.Document.Text == "SELECT 'café';\r\n-- € euro\n" && c.Dialogs.Questions.Count == 1, editor.Document.Text);
        editor.Document.Insert(0, "/* ü */ ");
        Await(editor.SaveCommand.ExecuteAsync(null));
        c.Same("  and is saved as it was", Convert.ToHexString([.. Encoding.Latin1.GetBytes("/* \xFC */ "), .. original]), Convert.ToHexString(File.ReadAllBytes(path)));
        Await(editor.CheckFileChangedAsync());
        c.Check("  its own save isn't a change", !editor.IsDirty);
        editor.Document.Insert(0, "😀");
        c.Dialogs.Answer = _ => false;
        Await(editor.SaveCommand.ExecuteAsync(null));
        c.Check("  what it can't hold isn't written as '?'", File.ReadAllBytes(path).Length == original.Length + 8 && editor.IsDirty);
        c.Dialogs.Answer = _ => true;
        Await(editor.SaveCommand.ExecuteAsync(null));
        c.Check("  but as UTF-8 if wanted", File.ReadAllText(path) == editor.Document.Text);
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. "SELECT 1"u8]);
        editor.Document.Text = "";
        editor.FilePath = null;
        Await(editor.OpenFileCommand.ExecuteAsync(null));
        Await(editor.SaveCommand.ExecuteAsync(null));
        c.Same("a byte order mark is kept", "EFBBBF53454C4543542031", Convert.ToHexString(File.ReadAllBytes(path)));
    }
}
