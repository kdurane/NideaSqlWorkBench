using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Services;
using NideaSqlWorkbench.ViewModels;
using NideaSqlWorkbench.Views;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>The view models of the result views, partitioning and the administration and schema pages.</summary>
internal static class PageChecks
{
    public static void Run(CheckContext c)
    {
        c.Shell.Connections.Open.Add(c.Connection);
        Results(c);
        Editor(c);
        Partitions(c);
        SchemaTools(c);
        Help(c);
        ServerPages(c);
        Locks(c);
        Performance(c);
        AlterSchema(c);
    }

    private static ResultSetViewModel Open(CheckContext c, string sql) => new(c.Query(sql), 1, c.Schema, _ => Task.CompletedTask);
    private static string Changes(ResultSetViewModel r) => string.Join("; ", r.Data.GenerateStatements());

    private static void Results(CheckContext c)
    {
        c.Sql("CREATE TABLE r(id int auto_increment primary key, name varchar(20), n int, d date)");
        c.Sql("INSERT INTO r VALUES(1, 'Apple', 10, '2026-01-02'), (2, 'Ba|na\\'na', NULL, NULL), (3, 'Cherry', 30, '2026-03-04')");
        var t = $"`{c.Schema}`.`r`";

        var r = Open(c, "SELECT * FROM r");
        c.Check("paste over two rows", r.Paste("Kiwi\t7\nPlum\t8\n", 0, 1, false) == 2, r.Status);
        c.Same("  changes those cells", $"UPDATE {t} SET `name` = 'Kiwi', `n` = 7 WHERE `id` = 1 LIMIT 1; UPDATE {t} SET `name` = 'Plum', `n` = 8 WHERE `id` = 2 LIMIT 1", Changes(r));

        r = Open(c, "SELECT * FROM r");
        c.Check("a paste with one wrong value changes nothing", r.Paste("Kiwi\t7\nPlum\tx\n", 0, 1, false) == 0 && Changes(r) == "" && r.Status.Length > 0, Changes(r) + r.Status);
        c.Check("  nor one with too many columns", r.Paste("1\t2\t3\n", 0, 2, false) == 0 && Changes(r) == "", Changes(r));
        r.Paste("name\tn\nFig\t5\n", 2, 1, false);
        c.Same("the copied column names aren't pasted", $"UPDATE {t} SET `name` = 'Fig', `n` = 5 WHERE `id` = 3 LIMIT 1", Changes(r));

        r = Open(c, "SELECT * FROM r");
        r.FilterText = "Cherry";
        r.Paste("Fig\nPear\n", 0, 1, false);
        c.Same("past the end of a filtered list: the row shown, and a new one", $"UPDATE {t} SET `name` = 'Fig' WHERE `id` = 3 LIMIT 1; INSERT INTO {t} (`name`) VALUES ('Pear')", Changes(r));

        r = Open(c, "SELECT * FROM r");
        r.DuplicateRows([0]);
        c.Same("a duplicate leaves the AUTO_INCREMENT key to the server", $"INSERT INTO {t} (`name`, `n`, `d`) VALUES ('Apple', 10, '2026-01-02')", Changes(r));

        r = Open(c, "SELECT * FROM r");
        string Copy(CopyFormat f, int c1 = 0, int c2 = 3, int r1 = 0, int r2 = 1) => RowCopier.Copy(r, (r1, c1, r2, c2), f, out var why) ?? "no: " + why;
        c.Same("copy as INSERT", "INSERT INTO `r` (`id`, `name`, `n`, `d`) VALUES\n(1, 'Apple', 10, '2026-01-02'),\n(2, 'Ba|na''na', NULL, NULL);", Copy(CopyFormat.Insert).Replace("\\'", "''"));
        c.Same("copy as UPDATE", "UPDATE `r` SET `name` = 'Apple', `n` = 10, `d` = '2026-01-02' WHERE `id` = 1;", Copy(CopyFormat.Update, r2: 0));
        c.Same("copy as IN", "IN (1, 2)", Copy(CopyFormat.InList, 0, 0));
        c.Check("  not with a NULL in it", Copy(CopyFormat.InList, 2, 2).StartsWith("no: "), Copy(CopyFormat.InList, 2, 2));
        c.Same("copy as Markdown", "| id | name |\n|---:|---|\n| 1 | Apple |\n| 2 | Ba\\|na'na |\n", Copy(CopyFormat.Markdown, 0, 1));
        c.Same("copy as CSV", "id,name\n1,Apple\n2,Ba|na'na\n", Copy(CopyFormat.Csv, 0, 1));
        // what's copied has to run, and give the same rows
        c.Sql("CREATE TABLE r2 LIKE r");
        c.Sql(Copy(CopyFormat.Insert, r2: 2).Replace("`r`", "`r2`"));
        c.Check("  the INSERT gives the same rows", c.Value("SELECT COUNT(*) FROM r NATURAL JOIN r2") == "2" && c.Value("CHECKSUM TABLE r2").Length > 0 && c.Value("SELECT COUNT(*) FROM (SELECT * FROM r UNION SELECT * FROM r2) x") == "3");
        r = Open(c, "SELECT name FROM r");
        c.Check("UPDATE needs the key", Copy(CopyFormat.Update, 0, 0).StartsWith("no: "), Copy(CopyFormat.Update, 0, 0));

        r = Open(c, "SELECT * FROM r");
        var form = new ResultFormViewModel(r, 1);
        c.Check("the form shows the row", form.Fields[1].Text == "Ba|na'na" && form.Fields[2].Placeholder == "NULL", form.Fields[1].Text);
        form.Fields[1].Text = "Banana";
        c.Same("  and edits it", $"UPDATE {t} SET `name` = 'Banana' WHERE `id` = 2 LIMIT 1", Changes(r));
        form.MoveTo(2);
        c.Check("  and moves", form.Fields[1].Text == "Cherry", form.Fields[1].Text);
        form.Dispose();
    }

    private static void Editor(CheckContext c)
    {
        var e = c.Shell.NewQuery(c.Connection, "", c.Schema);
        PumpUntil(() => !e.IsConnecting);
        Await(e.RunTextAsync("SELECT * FROM r; SELECT 2 AS two"));
        c.Check("two results", e.Results.Count == 2, e.Results.Count);
        var kept = e.Results[0];
        kept.IsPinned = true;
        Await(e.RunTextAsync("SELECT 3 AS three"));
        c.Check("a pinned result stays when something else runs", e.Results.Contains(kept) && e.Results.Count == 2, e.Results.Count);
        kept.TrySetValue(0, 1, "Changed");
        c.Dialogs.Answer = _ => false;
        Await(e.CloseResultCommand.ExecuteAsync(kept));
        c.Check("closing a result with edits asks", e.Results.Contains(kept));
        c.Dialogs.Answer = _ => true;
        Await(e.CloseResultCommand.ExecuteAsync(kept));
        c.Check("  and closes on yes", !e.Results.Contains(kept));
        e.CollectStats = true;
        Await(e.RunTextAsync("SELECT COUNT(*) FROM r a, r b"));
        c.Check("statement statistics are read", e.Results[^1].Result.Stats is { Count: > 0 } && e.Results[^1].Result.Error is null, e.Results[^1].Result.Error);
        e.CollectStats = false;
        e.Document.Text = "SELECT 1;\n";
        e.InsertAtCaret("abc", 1);
        c.Check("text goes in the editor", e.Document.Text.Contains("abc"), e.Document.Text);
        c.Shell.Factory.CloseDockable(e);
        Pump(100);
    }

    private static TableEditorViewModel Table(CheckContext c, string name)
    {
        var t = new TableEditorViewModel(c.Connection, c.Shell, c.Schema, name);
        PumpUntil(() => !t.IsNew || t.Error.Length > 0);
        Pump(100);
        return t;
    }

    private static void Partitions(CheckContext c)
    {
        c.Sql("CREATE TABLE pt(id int, y int, name varchar(10), PRIMARY KEY(id, y)) PARTITION BY RANGE (y) (PARTITION p0 VALUES LESS THAN (2025), PARTITION p1 VALUES LESS THAN (2026))");
        c.Sql("INSERT INTO pt VALUES(1, 2024, 'a'), (2, 2025, 'b')");
        string Parts() => string.Join(",", c.Rows($"SELECT PARTITION_NAME FROM information_schema.PARTITIONS WHERE TABLE_SCHEMA = '{c.Schema}' AND TABLE_NAME = 'pt' ORDER BY PARTITION_ORDINAL_POSITION").Select(r => r[0]));
        void Apply(TableEditorViewModel e) => Await(e.ApplyCommand.ExecuteAsync(null));

        var t = Table(c, "pt");
        c.Check("a partitioned table opens unchanged", t.GenerateSql() == "" && t.Partitioning.Partitions.Count == 2, t.GenerateSql());
        t.Partitioning.AddCommand.Execute(null);
        t.Partitioning.Selected!.Values = "MAXVALUE";
        Apply(t);
        c.Check("add a partition", t.Error == "" && Parts() == "p0,p1,p2", t.Error + Parts());
        c.Check("  the rows are still there", c.Value("SELECT COUNT(*) FROM pt") == "2");

        t.Partitioning.Selected = t.Partitioning.Partitions[0];
        t.Partitioning.Partitions[0].Values = "2020";   // 2024 then belongs in p1: moved, not lost
        Apply(t);
        c.Check("moving a boundary keeps every row", t.Error == "" && c.Value("SELECT COUNT(*) FROM pt") == "2", t.Error);

        t.Columns.First(x => x.Name == "name").Type = "varchar(30)";
        t.Partitioning.Selected = t.Partitioning.Partitions[^1];
        t.Partitioning.RemoveCommand.Execute(null);
        c.Sql("INSERT INTO pt VALUES(3, 2030, 'c')");   // has no place without p2
        Apply(t);
        c.Check("a partitioning the rows don't fit fails", t.Error.Length > 0 && Parts() == "p0,p1,p2", Parts());
        c.Check("  saying that the column change went in", t.Error.Contains("were applied") && c.Value("SELECT COLUMN_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'pt' AND COLUMN_NAME = 'name'") == "varchar(30)", t.Error);
        c.Check("  no row was lost", c.Value("SELECT COUNT(*) FROM pt") == "3");
        c.Check("  and what's left to do is only the partitioning", !t.GenerateSql().Contains("varchar") && t.GenerateSql().Contains("PARTITION"), t.GenerateSql());

        t = Table(c, "pt");
        t.Partitioning.Selected = t.Partitioning.Partitions[^1];
        c.Dialogs.Answer = _ => false;
        Await(t.DropPartitionCommand.ExecuteAsync(null));
        c.Check("dropping a partition asks first", Parts() == "p0,p1,p2" && c.Dialogs.Questions[^1] == "Drop Partition", c.Dialogs.Questions[^1]);
        c.Dialogs.Answer = _ => true;
        Await(t.DropPartitionCommand.ExecuteAsync(null));
        c.Check("  and then does", t.Error == "" && Parts() == "p0,p1" && c.Value("SELECT COUNT(*) FROM pt") == "2", t.Error + Parts());
        t.Partitioning.Enabled = false;
        Apply(t);
        c.Check("take the partitioning off", t.Error == "" && Parts() == "" && c.Value("SELECT COUNT(*) FROM pt") == "2", t.Error + Parts());
        t.Columns.First(x => x.Name == "name").Type = "varchar(40)";
        t.Algorithm = "INSTANT";
        c.Check("the ALTER's algorithm is in it", t.GenerateSql().Contains("ALGORITHM=INSTANT"), t.GenerateSql());
        Apply(t);
        c.Check("  and it runs", t.Error == "", t.Error);
    }

    private static void SchemaTools(CheckContext c)
    {
        c.Sql("CREATE TABLE only_here(id int primary key)");
        Await(c.Connection.Schemas.RefreshSchemaListAsync());
        var copy = new SchemaCopyViewModel(c.Connection, c.Shell, c.Schema) { TargetName = c.Other };
        Await(copy.StartCommand.ExecuteAsync(null));
        c.Check("copy a schema", copy.Error == "" && c.Value($"SELECT COUNT(*) FROM {c.Other}.r") == "3", copy.Error);
        Await(copy.StartCommand.ExecuteAsync(null));
        c.Check("  not over one with tables", copy.Error.Contains("already has"), copy.Error);
        c.Dialogs.Answer = _ => false;
        copy.Replace = true;
        c.Sql($"INSERT INTO {c.Other}.r(name) VALUES('extra')");
        Await(copy.StartCommand.ExecuteAsync(null));
        c.Check("  replacing asks", c.Value($"SELECT COUNT(*) FROM {c.Other}.r") == "4");
        c.Dialogs.Answer = _ => true;
        Await(copy.StartCommand.ExecuteAsync(null));
        c.Check("  and replaces", copy.Error == "" && c.Value($"SELECT COUNT(*) FROM {c.Other}.r") == "3", copy.Error);
        copy.TargetName = c.Schema;
        Await(copy.StartCommand.ExecuteAsync(null));
        c.Check("  never onto itself", copy.Error.Contains("another name"), copy.Error);

        c.Sql($"DROP TABLE {c.Other}.only_here");
        c.Sql($"ALTER TABLE {c.Other}.r DROP COLUMN d, ADD COLUMN extra int");
        c.Sql($"CREATE TABLE {c.Other}.only_there(id int primary key)");
        var cmp = new SchemaCompareViewModel(c.Connection, c.Shell, c.Schema);
        Await(c.Connection.Schemas.RefreshSchemaListAsync());
        cmp.Target.Schema = c.Other;
        Await(cmp.CompareCommand.ExecuteAsync(null));
        var rows = cmp.Differences.ToDictionary(d => d.Name);
        c.Check("compare finds the three differences", cmp.Error == "" && rows.Keys.Order().SequenceEqual(["only_here", "only_there", "r"]), cmp.Error + string.Join(",", rows.Keys));
        c.Check("  what would lose data isn't ticked", !rows["only_there"].Picked && !rows["r"].Picked && rows["r"].LosesData && rows["only_here"].Picked);
        foreach (var d in cmp.Differences) d.Picked = true;
        Await(cmp.OpenScriptCommand.ExecuteAsync(null));
        var script = c.Shell.ActiveDocument as SqlEditorViewModel;
        c.Check("  the script opens in a tab, not run", script is not null && c.Value($"SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{c.Other}' AND TABLE_NAME = 'only_here'") == "0");
        PumpUntil(() => !script!.IsConnecting);
        Await(script!.RunTextAsync(script.Document.Text));
        Await(cmp.CompareCommand.ExecuteAsync(null));
        c.Check("  and running it leaves no differences", cmp.Differences.Count == 0, string.Join(",", cmp.Differences.Select(d => d.Name)) + "\n" + script.Document.Text + "\n" + script.Status);
        cmp.SwapCommand.Execute(null);
        c.Check("  swap", cmp.Source.Schema == c.Other && cmp.Target.Schema == c.Schema);

        var s = new DataSearchViewModel(c.Connection, c.Shell) { Text = "err" };
        s.PickOnly(c.Schema);
        Await(s.SearchCommand.ExecuteAsync(null));
        c.Check("search table data", s.Error == "" && s.Hits.Any(h => h.Table == "r" && h.Value == "Cherry") && s.Hits.All(h => h.Schema == c.Schema), s.Error + s.Hits.Count);
        s.Selected = s.Hits.First(h => h.Table == "r");
        s.OpenRowCommand.Execute(null);
        var found = (SqlEditorViewModel)c.Shell.ActiveDocument!;
        PumpUntil(() => found is { IsBusy: false, Results.Count: > 0 });
        c.Check("  and open the row", found.Results[0].Result.Rows is [[3, "Cherry", ..]], found.Results[0].Result.Error);
    }

    private static void Help(CheckContext c)
    {
        c.Check("the words at the caret", SqlHelpViewModel.TopicsAt("CREATE TABLE x", 9) is ["TABLE X", "CREATE TABLE", "TABLE"], string.Join("|", SqlHelpViewModel.TopicsAt("CREATE TABLE x", 9)));
        c.Check("  none in empty text", SqlHelpViewModel.TopicsAt("", 0).Count == 0);
        c.Check("  a string isn't looked up", SqlHelpViewModel.TopicsAt("SELECT 'where x'", 10).Count == 0);
        var h = new SqlHelpViewModel(c.Shell);
        Await(h.ShowForAsync("SELECT DATE_ADD(x)", 9, activate: false));
        c.Check("the server's help", h.Heading == "DATE_ADD" && h.Text.Contains("INTERVAL"), h.Heading);
    }

    private static void ServerPages(CheckContext c)
    {
        var logs = new ServerLogsViewModel(c.Connection, c.Shell);
        PumpUntil(() => logs.IsIdle);
        c.Check("logs: a server in a container says why its files can't be shown", logs.Error.Length > 0, logs.Error);
        var (output, on) = (c.Value("SELECT @@global.log_output"), c.Value("SELECT @@global.general_log"));
        try
        {
            c.Sql("SET GLOBAL log_output = 'TABLE'");
            c.Sql("SET GLOBAL general_log = 0");
            logs.TabIndex = 2;
            PumpUntil(() => logs.IsIdle && logs.Switch.Length > 0);
            Await(logs.ToggleLogCommand.ExecuteAsync(null));
            c.Sql("SELECT 'nsw_check_marker'");
            Await(logs.RefreshCommand.ExecuteAsync(null));
            c.Check("  turn the general log on, and read it from its table", logs.Error == "" && logs.Rows is { RowCount: > 0 } && c.Value("SELECT @@global.general_log") is "1" or "True", logs.Error);
            logs.Filter = "nsw_check_marker";
            c.Check("  filter it", logs.Rows!.RowCount is > 0 and < 20, logs.Rows.RowCount);
        }
        finally
        {
            c.Sql($"SET GLOBAL general_log = {(on is "1" or "True" ? 1 : 0)}");
            c.Sql($"SET GLOBAL log_output = '{output}'");
        }
        logs.Closed();

        var options = new OptionsFileViewModel(c.Connection, c.Shell);
        PumpUntil(() => options.IsIdle);
        c.Check("options file: says why not, and has nothing to save", options.Error.Length > 0 && !options.HasChanges, options.Error);
        c.Same("  the changes shown before saving", "- b=1\n+ b=2\n+ d", OptionsFileViewModel.Changes("a\nb=1\nc", "a\nb=2\nc\nd"));

        // start / stop with commands of its own: stand-ins that only write a file
        var ran = Path.Combine(c.Folder, "ran");
        (c.Profile.StartCommand, c.Profile.StopCommand, c.Profile.StatusCommand) = ($"echo start >> {ran}", $"echo stop >> {ran}", "echo all well");
        var service = new ServiceControlViewModel(c.Connection, c.Shell);
        PumpUntil(() => service.IsIdle);
        c.Check("startup / shutdown: the state, with the connection's own commands", service is { IsUp: true, CanControl: true, Error: "" } && service.Details == "all well", service.Error + service.Details);
        c.Dialogs.Answer = _ => false;
        Await(service.StopServerCommand.ExecuteAsync(null));
        c.Check("  stopping asks first", !File.Exists(ran) && c.Dialogs.Questions[^1] == "Stop Server");
        c.Dialogs.Answer = _ => true;
        Await(service.RestartCommand.ExecuteAsync(null));
        c.Check("  a restart runs both", File.ReadAllText(ran) == "stop\nstart\n", File.ReadAllText(ran) + service.Error);
        (c.Profile.StartCommand, c.Profile.StopCommand) = ("", "");
        service.Closed();
        Pump(50);
    }

    private static void Locks(CheckContext c)
    {
        var page = new ClientConnectionsViewModel(c.Connection, c.Shell) { ShowLocks = true };
        c.Sql("START TRANSACTION");
        c.Sql("UPDATE r SET n = 11 WHERE id = 1");
        var other = c.Endpoint.NewSession();
        Await(Task.Run(() => other.OpenAsync()));
        Await(Task.Run(() => other.ExecuteAsync($"USE {c.Schema}")));
        var waiting = Task.Run(() => other.ExecuteAsync("UPDATE r SET n = 12 WHERE id = 1"));
        for (var i = 0; i < 20 && page.Locks is not { RowCount: > 0 }; i++)
        {
            Pump(150);
            Await(page.RefreshCommand.ExecuteAsync(null));
        }
        var mine = c.Value("SELECT CONNECTION_ID()");
        c.Check("a transaction waiting for another shows, with who's in the way", page.Locks is { RowCount: 1 } l && l.Result.Rows[0].Any(v => v?.ToString() == mine), page.LockNote);
        page.LockTab = 1;
        page.SelectedId = long.Parse(mine);
        PumpUntil(() => page.Locks is { ColumnCount: 8 });
        c.Check("  the blocker's transaction", page.Locks!.RowCount == 1, page.LockNote);
        page.LockTab = 2;
        PumpUntil(() => page.CanInstallLockInfo || page.Locks is { ColumnCount: 4 });
        c.Check("  metadata locks: offers the plugin when it isn't loaded", page.CanInstallLockInfo && page.LockNote.Contains("metadata_lock_info"), page.LockNote);
        if (page.CanInstallLockInfo)
        {
            Await(page.InstallLockInfoCommand.ExecuteAsync(null));
            c.Check("  and shows them once it is", page.Locks is { RowCount: > 0 }, page.LockNote + string.Join(";", c.Dialogs.Errors));
            page.LockTab = 0;
            Pump(100);
            c.Sql("ROLLBACK");
            Await(waiting);
            c.Sql("UNINSTALL SONAME 'metadata_lock_info'");
        }
        else c.Sql("ROLLBACK");
        Await(waiting);
        Await(other.DisposeAsync().AsTask());
        page.Closed();
    }

    private static void Performance(CheckContext c)
    {
        var page = new PerformanceReportsViewModel(c.Connection, c.Shell);
        PumpUntil(() => page.Reports.Count > 0 || page.Error.Length > 0);
        c.Check("performance reports", page.Reports.Count > 20 && page.Note.Contains("performance_schema is off") == (c.Value("SELECT @@performance_schema") is "0" or "False"), page.Error + page.Reports.Count);
        var failed = new List<string>();
        foreach (var raw in new[] { false, true })
        {
            page.RawNumbers = raw;
            foreach (var r in page.Reports.Where(r => !r.IsGroup))
            {
                page.Rows = null;
                page.Selected = null;
                page.Selected = r;
                PumpUntil(() => !page.IsBusy);
                if (page.Error.Length > 0 || page.Rows is null) failed.Add($"{r.View} (raw {raw}): {page.Error}");
            }
        }
        c.Check("  every one runs", failed.Count == 0, string.Join("\n", failed));

        var setup = new PerformanceSetupViewModel(c.Connection, c.Shell);
        PumpUntil(() => setup.Note.Length > 0 && (setup.Consumers.Count > 0 || !setup.IsOn || setup.Error.Length > 0));
        Pump(100);
        if (setup.IsOn)
        {
            string Is(string name) => c.Value($"SELECT ENABLED FROM performance_schema.setup_consumers WHERE NAME = '{name}'");
            const string name = "events_waits_history";
            var was = Is(name);
            var row = setup.Consumers.First(x => x.Name == name);
            row.Enabled = !row.Enabled;
            setup.Filter = "wait/io/file/sql/binlog";
            setup.DisableShownCommand.Execute(null);
            Await(setup.ApplyCommand.ExecuteAsync(null));
            c.Check("performance schema setup: apply", setup.Error == "" && Is(name) != was && setup.Instruments.Count > 0 && setup.Instruments.All(i => i is { Enabled: false, Timed: false, IsChanged: false }), setup.Error);
            Await(setup.ClearStatisticsCommand.ExecuteAsync(null));
            c.Check("  clear the statistics", setup.Error == "", setup.Error);
            Await(setup.ResetSetupCommand.ExecuteAsync(null));
            c.Check("  back to the defaults", setup.Error == "" && setup.Instruments.All(i => i.Enabled), setup.Error);
            return;
        }
        c.Check("performance schema setup says it's off", !setup.IsOn && setup.Error == "", setup.Error);
        setup.Consumers.Add(new InstrumentRow("it's", true, null) { Enabled = false });
        c.Same("  a change as SQL", "UPDATE performance_schema.setup_consumers SET ENABLED = 'NO' WHERE NAME IN ('it''s')", string.Join(";", setup.Statements()).Replace("\\'", "''"));
    }

    private static void AlterSchema(CheckContext c)
    {
        var nav = new NavigatorViewModel(c.Shell) { SelectedConnection = c.Connection };
        c.Sql($"DROP DATABASE IF EXISTS {c.Other}");
        SchemaWindow? shown = null;
        bool Fill(Avalonia.Controls.Window w, string name, string charset, string collation)
        {
            shown = (SchemaWindow)w;
            var type = typeof(SchemaWindow);
            T Field<T>(string f) => (T)type.GetField(f, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
            if (name.Length > 0) Field<Avalonia.Controls.TextBox>("_name").Text = name;
            Field<Avalonia.Controls.ComboBox>("_charset").SelectedItem = charset;
            Field<Avalonia.Controls.ComboBox>("_collation").SelectedItem = collation;
            return true;
        }
        string Now() => string.Join(",", c.Rows($"SELECT DEFAULT_CHARACTER_SET_NAME, DEFAULT_COLLATION_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '{c.Other}'").SelectMany(r => r));
        c.Dialogs.Fill = w => Fill(w, c.Other, "utf8mb4", "utf8mb4_bin");
        Await(nav.CreateSchemaCommand.ExecuteAsync(null));
        c.Same("create a schema with a collation", "utf8mb4,utf8mb4_bin", Now());
        c.Dialogs.Fill = w => Fill(w, "", "latin1", "latin1_general_ci");
        Await(nav.AlterSchemaCommand.ExecuteAsync(new NavNode(NavKind.Schema, c.Other, c.Other)));
        c.Same("alter it", "latin1,latin1_general_ci", Now());
        c.Dialogs.Fill = null;
        RunRoutines(c, nav);
    }

    private static void RunRoutines(CheckContext c, NavigatorViewModel nav)
    {
        c.Sql("CREATE PROCEDURE run_me(IN a INT, IN b VARCHAR(50), INOUT n INT, OUT o VARCHAR(80)) BEGIN SELECT a, b; SET n = n + 1; SET o = CONCAT(b, a); END");
        c.Sql("CREATE FUNCTION run_me(x INT, y DATE) RETURNS VARCHAR(50) DETERMINISTIC RETURN CONCAT(x, '/', COALESCE(y, 'none'))");
        c.Sql("CREATE PROCEDURE run_plain() SELECT 'ran'");
        var values = Array.Empty<string?>();
        var accepted = true;
        c.Dialogs.Fill = w =>
        {
            var inputs = (List<(Avalonia.Controls.TextBox Value, Avalonia.Controls.CheckBox Null)?>)typeof(RoutineRunWindow)
                .GetField("_inputs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
            // shown for real, so typing unticks NULL as it does for the user
            w.Show();
            Pump(50);
            for (var i = 0; i < values.Length; i++)
                if (values[i] is { } v) inputs[i]!.Value.Value.Text = v;
            Pump(50);
            accepted = ((RoutineRunWindow)w).TryAccept();
            w.Close();
            return accepted;
        };
        // every result of the run, a row per result
        string Run(NavKind kind, string name, params string?[] typed)
        {
            values = typed;
            Await(nav.RunRoutineCommand.ExecuteAsync(new NavNode(kind, name, c.Schema, name)));
            var e = (SqlEditorViewModel)c.Shell.ActiveDocument!;
            return string.Join("|", e.Results.Select(r => string.Join(",", r.Result.Rows[0].Select(v => v ?? "NULL"))));
        }

        var other = c.Shell.NewQuery(c.Connection, "-- mine");
        PumpUntil(() => !other.IsConnecting);
        c.Same("run a procedure: its result, then what it gave back", "5,it's|8,it's5", Run(NavKind.Procedure, "run_me", "5", "it's", "7"));
        var tab = (SqlEditorViewModel)c.Shell.ActiveDocument!;
        c.Check("  in a tab of its own", tab != other && tab.Title == "run_me" && other.Document.Text == "-- mine", tab.Title + ": " + other.Document.Text);
        c.Same("  a function with the same name, NULL left ticked", "3/none", Run(NavKind.Function, "run_me", "3"));
        c.Same("  an expression", "3/2026-01-31", Run(NavKind.Function, "run_me", @"\func 1 + 2", @"\func LAST_DAY('2026-01-05')"));
        c.Same("  one without parameters", "ran", Run(NavKind.Procedure, "run_plain"));
        var before = c.Shell.ActiveDocument;
        Run(NavKind.Function, "run_me", @"\func 1); DROP TABLE x");
        c.Check("  a broken expression isn't accepted, and nothing opens", !accepted && c.Shell.ActiveDocument == before);
        c.Dialogs.Fill = null;
    }
}
