using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Logging;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Services;
using NideaSqlWorkbench.ViewModels;
using NideaSqlWorkbench.Views;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>
/// The real app, without a screen: starts it, connects, opens every page in both themes, and fails on a binding that
/// doesn't work or an exception. NSW_CHECK_SHOTS=folder keeps a picture of each.
/// </summary>
internal static class UiChecks
{
    private sealed class Problems : ILogSink
    {
        public List<string> Seen { get; } = [];
        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning && area is LogArea.Binding or LogArea.Control or LogArea.Property or LogArea.Layout;
        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) => Log(level, area, source, messageTemplate, []);
        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] values)
        {
            var i = 0;
            var text = $"{area}: {System.Text.RegularExpressions.Regex.Replace(messageTemplate, @"\{[^}]+\}", _ => i < values.Length ? values[i++]?.ToString() ?? "null" : "")} ({source?.GetType().Name})";
            // nothing at the start of a path is normal (no SQL tab active, nothing selected yet)
            if (!text.Contains("Value is null") && !Seen.Contains(text)) Seen.Add(text);
        }
    }

    /// <summary>Before the context is made: the app this process gets is the real one.</summary>
    public static ClassicDesktopStyleApplicationLifetime StartApp(IDialogService dialogs)
    {
        App.ServiceOverrides = s =>
        {
            s.AddSingleton<ISecretStore, NoSecrets>();
            s.AddSingleton(dialogs);
        };
        var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithLifetime(lifetime);
        return lifetime;
    }

    public static void RunEditor(CheckContext c) => Run(c, 1);
    public static void RunServerPages(CheckContext c) => Run(c, 2);
    public static void RunPages(CheckContext c) => Run(c, 3);
    public static void RunDialogs(CheckContext c) => Run(c, 4);

    /// <summary>Connects from the start window, closes the main one as the user does, and starts again.</summary>
    public static void RunClose(CheckContext c)
    {
        var dialogs = c.Dialogs;
        dialogs.Password = c.Endpoint.Password;
        var log = Path.Combine(AppPaths.DataFolder, "errors.log");
        var app = (App)Application.Current!;
        if (app.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) throw new InvalidOperationException("No desktop lifetime.");

        (MainWindow Window, Shell Shell) Connect()
        {
            desktop.MainWindow!.Show();
            Pump(200);
            var home = (HomeViewModel)desktop.MainWindow.DataContext!;
            var shell = App.Services.GetRequiredService<Shell>();
            if (home.Groups.Count == 0)
            {
                shell.Connections.Store.AddOrUpdate(c.Profile);
                Pump(50);
            }
            Await(home.ConnectCommand.ExecuteAsync(home.Groups[0].Tiles[0]));
            PumpUntil(() => desktop.MainWindow is MainWindow);
            Pump(500);
            return ((MainWindow)desktop.MainWindow, shell);
        }

        // a file as an earlier version left it, readable by everyone
        var old = Path.Combine(AppPaths.DataFolder, "old.json");
        File.WriteAllText(old, "{}");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(old, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        var (window, shell) = Connect();
        c.Check("connects from the start window", shell.Connections.Open.Count == 1 && shell.ActiveDocument is SqlEditorViewModel, string.Join(";", dialogs.Errors));
        c.Check("  the encryption is told", shell.Output.Entries.Any(e => e.Message.Contains("TLS") || e.Message.Contains("not encrypted")), string.Join(";", shell.Output.Entries.Select(e => e.Message)));
        var editor = (SqlEditorViewModel)shell.ActiveDocument!;
        PumpUntil(() => !editor.IsConnecting);
        editor.Document.Text = "SELECT 'kept over a restart';";
        c.Sql("CREATE TABLE t(id int primary key, n int)");
        c.Sql("INSERT INTO t VALUES(1, 1)");
        Await(editor.RunTextAsync($"SELECT * FROM {c.Schema}.t"));
        PumpUntil(() => editor.Results.Count > 0 && editor.Results[0].CanEdit);
        editor.Results[0].TrySetValue(0, 1, "2");

        dialogs.Answer = _ => false;
        dialogs.Choice = null;
        window.Close();
        Pump(500);
        c.Check("closing with unapplied edits asks, and No keeps the window", window.IsVisible && dialogs.Questions.Count > 0, string.Join(";", dialogs.Questions));
        dialogs.Answer = _ => true;
        dialogs.Choice = 0;
        window.Close();
        PumpUntil(() => !window.IsVisible);
        c.Check("  Yes closes it", !window.IsVisible);
        c.Check("  the edit wasn't sent", c.Value($"SELECT n FROM {c.Schema}.t") == "1");
        c.Check("  the layout is saved", File.Exists(Path.Combine(AppPaths.DataFolder, "layout.json")));

        app.OnFrameworkInitializationCompleted();
        if (!OperatingSystem.IsWindows()) c.Check("what an earlier version left readable is private now", File.GetUnixFileMode(old) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), File.GetUnixFileMode(old));
        (window, shell) = Connect();
        c.Check("after a restart the tab is back", shell.Factory.AllDocuments().OfType<SqlEditorViewModel>().Any(e => e.Document.Text == "SELECT 'kept over a restart';"));
        window.Close();
        PumpUntil(() => !window.IsVisible);
        c.Check("nothing went wrong on the way", !File.Exists(log) && dialogs.Errors.Count == 0, (File.Exists(log) ? File.ReadAllText(log) : "") + string.Join(";", dialogs.Errors));
    }

    private static void Run(CheckContext c, int part)
    {
        var problems = new Problems();
        Logger.Sink = problems;
        var shots = Environment.GetEnvironmentVariable("NSW_CHECK_SHOTS");
        var log = Path.Combine(AppPaths.DataFolder, "errors.log");

        c.Sql("CREATE TABLE people(id int auto_increment primary key, name varchar(60) not null, born date, notes text, photo blob, place point, KEY by_name(name)) COMMENT 'For the pictures'");
        c.Sql("INSERT INTO people(name, born, notes, photo, place) VALUES('Ada', '1815-12-10', '{\"first\": true}', 0x89504E47, ST_GeomFromText('POINT(1 2)')), ('Grace', '1906-12-09', NULL, NULL, ST_GeomFromText('POINT(4 3)')), ('Edsger', '1930-05-11', 'line one\\nline two', NULL, NULL)");
        c.Sql("CREATE TABLE sales(id int, sold date, PRIMARY KEY(id, sold)) PARTITION BY RANGE (YEAR(sold)) (PARTITION p2024 VALUES LESS THAN (2025), PARTITION p2025 VALUES LESS THAN (2026), PARTITION rest VALUES LESS THAN MAXVALUE)");
        c.Sql("CREATE VIEW v_people AS SELECT id, name FROM people");
        c.Sql($"CREATE DATABASE {c.Other}");
        c.Sql($"CREATE TABLE {c.Other}.people(id int primary key, name varchar(20), gone int)");

        var shell = App.Services.GetRequiredService<Shell>();
        var conn = c.Connection;
        shell.Connections.Open.Add(conn);
        var main = new MainWindow { DataContext = App.Services.GetRequiredService<MainWindowViewModel>(), Width = 1400, Height = 860 };
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = main;
        main.Show();
        Pump(200);

        void Look(string name, TopLevel? window = null, int wait = 250)
        {
            Pump(wait);
            var n = problems.Seen.Count;
            foreach (var theme in new[] { "Dark", "Light" })
            {
                App.ApplyTheme(theme);
                Pump(60);
                var frame = (window ?? main).CaptureRenderedFrame();
                if (shots is not null && frame is not null) frame.Save(Path.Combine(shots, $"{name}-{theme.ToLowerInvariant()}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            App.ApplyTheme("Dark");
            c.Check($"{name}: no binding problems", problems.Seen.Count == 0, string.Join("\n         ", problems.Seen.Take(12)));
            problems.Seen.Clear();
            var errors = File.Exists(log) ? File.ReadAllText(log) : "";
            c.Check($"{name}: no exceptions", errors.Length == 0, errors);
            if (errors.Length > 0) File.Delete(log);
        }

        Await(conn.Schemas.RefreshSchemaListAsync());
        if (part == 1) Editor(c, shell, conn, Look);
        else if (part == 4) Dialogs(c, shell, conn, main, Look);
        else Pages(c, shell, conn, Look, part == 2
            ? ["service", "logs", "options", "reports", "perfsetup", "connections", "status", "variables"]
            : ["search", "compare", "copy", "users", "export", "import", "tableimport"]);
    }

    private delegate void Looker(string name, TopLevel? window = null, int wait = 250);

    private static void Editor(CheckContext c, Shell shell, ServerConnection conn, Looker Look)
    {
        var editor = shell.NewQuery(conn, "-- the pictures\nSELECT * FROM people;\nSELECT COUNT(*) AS n FROM people WHERE born > '1900-01-01';\nSELEC oops FROM people;\n", c.Schema);
        PumpUntil(() => !editor.IsConnecting);
        editor.CollectStats = true;
        Await(editor.RunTextAsync("SELECT * FROM people; SELECT COUNT(*) AS n FROM people"));
        editor.SelectedResult = editor.Results[0];
        Look("editor", wait: 900);
        editor.Results[0].IsPinned = true;
        foreach (var mode in editor.Results[0].Views)
        {
            editor.Results[0].View = mode;
            Look($"result-{mode.Mode}");
        }
        editor.Results[0].ShowAs(ResultViewMode.Grid);
        Pump(200);
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } main }) throw new InvalidOperationException("No main window.");
        var view = main.GetVisualDescendants().OfType<ResultSetView>().First(v => v.DataContext == editor.Results[0]);
        var grid = view.GetVisualDescendants().OfType<Controls.DataGridView>().First();
        PumpUntil(() => editor.Results[0].CanEdit);
        MenuItem Item(string header) => grid.ContextMenu!.Items.OfType<MenuItem>().First(i => i.Header as string == header);
        void Menu()
        {
            // the grid's second row
            var at = grid.TranslatePoint(new Point(60, 24 + 22 + 10), main)!.Value;
            main.MouseDown(at, Avalonia.Input.MouseButton.Right);
            main.MouseUp(at, Avalonia.Input.MouseButton.Right);
            Pump(200);
        }
        var (delete, keep) = ("Delete Row(s)", "Don't Delete Row(s)");
        Menu();
        c.Check("a row's menu offers Delete only", grid.ContextMenu!.IsOpen && Item(delete).IsVisible && !Item(keep).IsVisible);
        c.Check("  its rows are compact, in the interface's text size", Item("Copy") is { FontSize: 12.5, Bounds.Height: > 18 and < 26 }, $"{Item("Copy").FontSize} {Item("Copy").Bounds.Height}");
        Item(delete).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        grid.ContextMenu.Close();
        Pump();
        c.Check("  Delete marks it", editor.Results[0].RowAt(1).Deleted);
        Menu();
        c.Check("a row marked for deletion offers Don't Delete only", !Item(delete).IsVisible && Item(keep).IsVisible);
        Look("result-menu");
        Item(keep).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        grid.ContextMenu.Close();
        Pump();
        c.Check("  which keeps it", !editor.Results[0].HasChanges);
        LastColumnEdge(c, Look);
        WordsAndHover(c, shell, conn, main, Look);
        shell.ShowTool(ToolIds.Help);
        Await(shell.Help!.ShowForAsync("SELECT 1", 2, activate: true));
        Look("help");
        shell.ShowTool(ToolIds.Snippets);
        Look("snippets");

    }

    /// <summary>Double-click marks the word elsewhere; resting the pointer on a name says what it is.</summary>
    private static void WordsAndHover(CheckContext c, Shell shell, ServerConnection conn, Window main, Looker Look)
    {
        const string sql = "SELECT p.name, p.born\nFROM people p\nWHERE p.NAME LIKE 'A%' AND p.name_x IS NULL\nORDER BY name;\n";
        var tab = shell.NewQuery(conn, sql, c.Schema);
        PumpUntil(() => !tab.IsConnecting);
        Pump(300);
        var editor = main.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().First(e => e.Document == tab.Document);
        var view = editor.TextArea.TextView;
        Point At(int offset)
        {
            var p = view.GetVisualPosition(new AvaloniaEdit.TextViewPosition(tab.Document.GetLocation(offset)), AvaloniaEdit.Rendering.VisualYPosition.LineMiddle) - view.ScrollOffset;
            return view.TranslatePoint(new Point(p.X + 3, p.Y), main)!.Value;
        }
        string Tip() => ToolTip.GetIsOpen(view) && ToolTip.GetTip(view) is Control tip
            ? string.Join("|", tip.GetSelfAndLogicalDescendants().OfType<TextBlock>().Select(t => t.Text)) : "";
        void Rest(int offset)
        {
            main.MouseMove(At(offset));
            Pump(900);
        }

        Rest(sql.IndexOf("born", StringComparison.Ordinal));
        c.Check("resting on a column says what it is", Tip().StartsWith("people.born|date|nullable"), Tip());
        Look("hover-column");
        Rest(sql.IndexOf("people", StringComparison.Ordinal));
        c.Check("  on a table, its columns", Tip().StartsWith($"{c.Schema}.people|table|") && Tip().Contains("|born|date|") && Tip().Contains("For the pictures"), Tip());
        Look("hover-table");
        Rest(sql.IndexOf("LIKE", StringComparison.Ordinal));
        c.Check("  on a keyword, nothing", Tip() == "", Tip());

        tab.Document.Text = "SELECT LEFT(name, 3), DATE_FORMAT(born, '%Y') FROM people;\n";
        Pump(300);
        Rest(7);
        c.Check("  on a function, what it does with an example", Tip().Contains("LEFT") && Tip().Contains("leftmost") && Tip().Contains("→  Maria"), Tip());
        Look("hover-function");
        tab.Document.Text = sql;
        Pump(300);

        // the server's help, whatever this version's looks like
        var explained = new List<string>();
        var not = new List<string>();
        foreach (var f in NideaSqlWorkbench.Core.Sql.SqlKeywords.CommonFunctions)
        {
            var info = Await(conn.Completion.DescribeAsync($"SELECT {f}(1)", 8, c.Schema))?.Items[0];
            if (info is { Type: "function", Comment.Length: > 15 }) explained.Add($"{info.Title} | {info.Comment} | {info.Example}");
            else not.Add(f);
        }
        c.Check("nearly every function is explained", not.Count <= 12, string.Join(" ", not));
        if (Environment.GetEnvironmentVariable("NSW_CHECK_SHOTS") is { } folder) File.WriteAllLines(Path.Combine(folder, "functions.txt"), [.. explained, "", "not: " + string.Join(" ", not)]);

        var word = At(sql.IndexOf("name", StringComparison.Ordinal) + 1);
        for (var i = 0; i < 2; i++)
        {
            main.MouseDown(word, Avalonia.Input.MouseButton.Left);
            main.MouseUp(word, Avalonia.Input.MouseButton.Left);
        }
        Pump(900);
        c.Check("double-click selects the word", editor.SelectedText == "name", editor.SelectedText);
        c.Check("  which is found in any case, whole words only", NideaSqlWorkbench.Editor.SameWordRenderer.Find(sql, "name").Count() == 3);
        c.Check("  and no popup covers them", Tip() == "", Tip());
        Look("same-word");
        Rest(sql.IndexOf("born", StringComparison.Ordinal));
        Rest(sql.IndexOf("name", StringComparison.Ordinal));
        c.Check("  until the pointer has been elsewhere", Tip().StartsWith("people.name|"), Tip());

        // right clicks: anywhere on the selection keeps it, anywhere else puts the caret where clicked
        void RightClick(int offset, Action? menu = null)
        {
            main.MouseDown(At(offset), Avalonia.Input.MouseButton.Right);
            main.MouseUp(At(offset), Avalonia.Input.MouseButton.Right);
            Pump(100);
            menu?.Invoke();
            editor.ContextMenu!.Close();
            Pump();
        }
        var (from, length) = (sql.IndexOf("p.NAME", StringComparison.Ordinal), "p.NAME LIKE".Length);
        var lost = new List<int>();
        for (var i = 0; i < length; i++)
        {
            editor.Select(from, length);
            RightClick(from + i, () =>
            {
                var cut = editor.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "Cut");
                if (!editor.ContextMenu.IsOpen || !cut.IsEnabled || editor.SelectionLength != length) lost.Add(i);
            });
        }
        c.Check("a right click on any character of the selection offers Cut", lost.Count == 0, string.Join(",", lost));
        var away = sql.IndexOf("ORDER", StringComparison.Ordinal);
        RightClick(away);
        c.Check("  elsewhere it drops the selection and puts the caret there", editor.SelectionLength == 0 && editor.CaretOffset == away, $"{editor.CaretOffset}, not {away}");
        var end = sql.IndexOf('\n');
        RightClick(end);
        c.Check("  at the end of a line too", editor.CaretOffset == end, $"{editor.CaretOffset}, not {end}");
    }

    /// <summary>
    /// Scrolled right to the end, with the vertical bar grown over the cells: the last column's edge can still be dragged.
    /// </summary>
    private static void LastColumnEdge(CheckContext c, Looker Look)
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var rows = new ResultSetViewModel(c.Query("SELECT seq, REPEAT('a', 60) a, REPEAT('b', 60) b, REPEAT('c', 60) c FROM seq_1_to_100"), 1, c.Schema, _ => Task.CompletedTask);
        var grid = new Controls.DataGridView { Source = rows };
        var window = new Window { Width = 600, Height = 300, Content = grid };
        window.Show();
        Pump(100);
        var canvas = (Control)typeof(Controls.DataGridView).GetField("_canvas", hidden)!.GetValue(grid)!;
        var bar = grid.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().First(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
        Rect Cell() => (Rect)canvas.GetType().GetMethod("CellRect")!.Invoke(canvas, [0, rows.ColumnCount - 1])!;
        window.MouseWheel(new Point(200, 100), new Vector(-1000, 0));
        Pump();
        window.MouseMove(bar.TranslatePoint(new Point(bar.Bounds.Width / 2, 100), window)!.Value);
        PumpUntil(() => bar.IsExpanded && bar.Bounds.Width > 10);
        var before = Cell().Width;
        var at = canvas.TranslatePoint(new Point(Cell().Right + 3, 8), window)!.Value;   // the far side of the edge
        c.Check("scrolled to the end, the last column's edge is clear of the grown scroll bar", window.InputHitTest(at) == canvas, $"{at} {bar.Bounds}");
        Look("grid-last-edge", window, 0);
        window.MouseMove(at);
        window.MouseDown(at, Avalonia.Input.MouseButton.Left);
        window.MouseMove(at - new Point(30, 0));
        window.MouseUp(at - new Point(30, 0), Avalonia.Input.MouseButton.Left);
        Pump();
        c.Check("  and dragging it resizes the column", Math.Abs(Cell().Width - (before - 30)) < 0.5, $"{before} -> {Cell().Width}");
        window.Close();
        Pump();
    }

    private static void Pages(CheckContext c, Shell shell, ServerConnection conn, Looker Look, string[] pages)
    {
        foreach (var page in pages)
        {
            var doc = AdminPages.Open(shell, conn, page);
            c.Check($"{page} opens", doc is not null);
            Pump(300);
            switch (doc)
            {
                case PerformanceReportsViewModel r:
                    PumpUntil(() => r.Reports.Count > 0 || r.Error.Length > 0);
                    r.Selected = r.Reports.FirstOrDefault(x => x.View == "schema_redundant_indexes") ?? r.Reports.First(x => !x.IsGroup);
                    PumpUntil(() => r is { IsBusy: false, Rows: not null } || r.Error.Length > 0);
                    break;
                case ClientConnectionsViewModel l:
                    l.ShowLocks = true;
                    break;
                case SchemaCompareViewModel s:
                    (s.Source.Schema, s.Target.Schema) = (c.Schema, c.Other);
                    Await(s.CompareCommand.ExecuteAsync(null));
                    break;
                case DataSearchViewModel d:
                    d.PickOnly(c.Schema);
                    d.Text = "Ada";
                    Await(d.SearchCommand.ExecuteAsync(null));
                    break;
            }
            Look(page);
        }

    }

    private static void Dialogs(CheckContext c, Shell shell, ServerConnection conn, MainWindow main, Looker Look)
    {
        var table = new TableEditorViewModel(conn, shell, c.Schema, "sales");
        shell.OpenDocument(table);
        PumpUntil(() => !table.IsNew || table.Error.Length > 0);
        Pump(200);
        // the view is built some time after the document opens: on a slow computer a fixed wait can be too short
        TabControl? tabs = null;
        try { PumpUntil(() => (tabs = main.GetVisualDescendants().OfType<TableEditorView>().FirstOrDefault()?.GetVisualDescendants().OfType<TabControl>().FirstOrDefault()) is not null); }
        catch (TimeoutException)
        {
            var log = Path.Combine(AppPaths.DataFolder, "errors.log");
            throw new InvalidOperationException($"The table editor isn't on screen. Active tab: {shell.ActiveDocument?.Title}; its error: {table.Error}; errors.log: {(File.Exists(log) ? File.ReadAllText(log) : "none")}");
        }
        for (var i = 0; i < tabs!.ItemCount; i++)
        {
            tabs.SelectedIndex = i;
            Look($"table-{i}");
        }

        void Dialog(string name, Window w, Action? then = null)
        {
            w.Show();
            Pump(100);
            then?.Invoke();
            Look(name, w);
            w.Close();
            Pump();
        }
        var manager = shell.Connections;
        Dialog("dialog-schema", new SchemaWindow(null, "utf8mb4", "", Await(conn.Schemas.GetCollationsAsync())));
        Dialog("dialog-run-routine", new RoutineRunWindow("shop", "place_order", false,
            [new("customer_id", "int(11)", "IN"), new("note", "varchar(200)", "IN"), new("a_long_parameter_name_that_runs_on", "decimal(10,2) unsigned", "INOUT"), new("order_id", "bigint(20)", "OUT")]));
        Dialog("dialog-run-routine-plain", new RoutineRunWindow("shop", "refresh_totals", false, []));
        Dialog("dialog-snippet", new SnippetWindow(new Snippet("Find", "SELECT * FROM |"), ["Mine"]));
        var connection = new ConnectionEditorWindow { DataContext = new ConnectionEditorViewModel(c.Profile, manager, false) };
        connection.Show();
        TabControl? pages = null;
        PumpUntil(() => (pages = connection.GetVisualDescendants().OfType<TabControl>().FirstOrDefault()) is not null);
        for (var i = 0; i < pages!.ItemCount; i++)
        {
            pages.SelectedIndex = i;
            Look($"dialog-connection-{i}", connection);
        }
        connection.Close();
        Dialog("dialog-settings", new SettingsWindow { DataContext = new SettingsViewModel(shell.Settings) });
    }

    private sealed class NoSecrets : ISecretStore
    {
        public bool IsAvailable => false;
        public Task<string?> GetAsync(string service, string account) => Task.FromResult<string?>(null);
        public Task<bool> SetAsync(string service, string account, string secret, string label) => Task.FromResult(false);
        public Task RemoveAsync(string service, string account) => Task.CompletedTask;
    }
}
