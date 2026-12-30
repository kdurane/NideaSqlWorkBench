using CommunityToolkit.Mvvm.ComponentModel;
using Dock.Model.Core;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Services;

/// <summary>
/// The app's hub: opens tabs (home, SQL editors, table editors, admin pages), knows the active tab and connection,
/// and connects to servers. View models ask the shell rather than each other.
/// </summary>
public sealed partial class Shell : ObservableObject
{
    private readonly Dictionary<ServerConnection, int> _queryNumbers = [];

    public Shell(DockFactory factory, ConnectionManager connections, OutputViewModel output, HistoryService history,
        AppSettings settings, IDialogService dialogs)
    {
        Factory = factory;
        Connections = connections;
        Output = output;
        History = history;
        Settings = settings;
        Dialogs = dialogs;
        factory.ActiveDocumentChanged += d =>
        {
            if (d is WorkbenchDocument doc) ActiveDocument = doc;
        };
        factory.DocumentClosed += d =>
        {
            if (ActiveDocument == d) ActiveDocument = factory.AllDocuments().LastOrDefault();
        };
        connections.Closed += c =>
        {
            foreach (var doc in factory.AllDocuments().Where(d => d.Connection == c).ToList())
                factory.CloseDockable(doc);
        };
    }

    public DockFactory Factory { get; }
    public ConnectionManager Connections { get; }
    public OutputViewModel Output { get; }
    public HistoryService History { get; }
    public AppSettings Settings { get; }
    public IDialogService Dialogs { get; }

    /// <summary>The Help and Snippets panels, which put themselves here (null in a harness without them).</summary>
    public SqlHelpViewModel? Help { get; set; }
    public SnippetsViewModel? Snippets { get; set; }

    /// <summary>Brings a tool panel to the front of its group.</summary>
    public void ShowTool(string id)
    {
        if (Factory.Tools.TryGetValue(id, out var tool)) Factory.SetActiveDockable(tool);
    }

    /// <summary>Set by App once DI is built.</summary>
    public TabAutoSaver AutoSaver { get; set; } = null!;

    /// <summary>The app is closing: tabs don't ask about things the auto-save keeps.</summary>
    public bool IsShuttingDown { get; set; }

    /// <summary>Set by App once DI is built (the home screen needs the shell too).</summary>
    public Func<HomeViewModel> HomeFactory { get; set; } = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveConnection))]
    public partial WorkbenchDocument? ActiveDocument { get; set; }

    /// <summary>The connection of the active tab (the navigator follows it).</summary>
    public ServerConnection? ActiveConnection => ActiveDocument?.Connection ?? _lastConnection;

    private ServerConnection? _lastConnection;

    partial void OnActiveDocumentChanged(WorkbenchDocument? value)
    {
        if (value?.Connection is { } c) _lastConnection = c;
        CheckActiveFile();
    }

    /// <summary>
    /// The active tab's script file may have been changed by another program: check (and offer to reload) once things
    /// have settled. Called when a tab or an app window comes to the front. Never while a mouse button is down: the
    /// click that brought the window forward would end on the dialog, and the editor, never told the button came up,
    /// would go on selecting text as the mouse moves.
    /// </summary>
    public void CheckActiveFile()
    {
        if (ActiveDocument is not SqlEditorViewModel { FilePath: not null }) return;
        // the press of an activating click arrives just after the activation: give it a moment to show up
        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            if (PointerDown) _fileCheckPending = true;
            else RunFileCheck();
        }, TimeSpan.FromMilliseconds(150));
    }

    private bool _fileCheckPending;

    /// <summary>A mouse button is held down in one of the app's windows (kept by App).</summary>
    public bool PointerDown { get; private set; }

    public void SetPointerDown(bool down)
    {
        PointerDown = down;
        if (down || !_fileCheckPending) return;
        _fileCheckPending = false;
        // after the release has reached the editor
        Avalonia.Threading.Dispatcher.UIThread.Post(RunFileCheck, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void RunFileCheck()
    {
        if (ActiveDocument is SqlEditorViewModel { FilePath: not null } editor && !IsShuttingDown) _ = editor.CheckFileChangedAsync();
    }

    public void OpenDocument(WorkbenchDocument doc)
    {
        // open next to the active tab when it's in a floating window or another document dock
        var dock = ActiveDocument?.Owner as IDock ?? Factory.Documents;
        if (dock is not Dock.Model.Controls.IDocumentDock) dock = Factory.Documents;
        Factory.AddDockable(dock, doc);
        Factory.SetActiveDockable(doc);
        Factory.SetFocusedDockable(dock, doc);
        ActiveDocument = doc;
    }

    public void Activate(WorkbenchDocument doc)
    {
        Factory.SetActiveDockable(doc);
        if (doc.Owner is IDock owner) Factory.SetFocusedDockable(owner, doc);
        ActiveDocument = doc;
    }

    /// <summary>The connections window, over the main window (to open another connection).</summary>
    public async Task ShowHomeAsync()
    {
        var home = HomeFactory();
        var window = new Views.StartWindow { DataContext = home, Width = 980, Height = 640 };
        home.Connected += _ => window.Close(true);
        await Dialogs.ShowDialogAsync<bool>(window);
        home.Detach();
    }

    public SqlEditorViewModel NewQuery(ServerConnection conn, string? text = null, string? schema = null, string? title = null)
    {
        var n = _queryNumbers[conn] = _queryNumbers.GetValueOrDefault(conn) + 1;
        var editor = new SqlEditorViewModel(conn, this, title ?? $"Query {n}", schema ?? conn.Profile.LastSchema, text);
        OpenDocument(editor);
        return editor;
    }

    /// <summary>Connects (asking for the password if needed) and opens a query tab, as double-clicking a tile does.</summary>
    public async Task<ServerConnection?> ConnectAsync(ConnectionProfile profile, bool openQuery = true)
    {
        var entry = Output.Add(profile.Name, $"Connect to {profile.Summary}", "Connecting…", OutputStatus.Running);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var already = Connections.Open.FirstOrDefault(c => c.Profile.Id == profile.Id);
            var conn = already ?? await Connections.ConnectAsync(profile);
            if (conn is null)
            {
                entry.Status = OutputStatus.Info;
                entry.Message = "Cancelled";
                return null;
            }
            entry.Status = OutputStatus.Ok;
            entry.Message = $"Connected: {conn.Info.DisplayName}";
            entry.Duration = ValueFormatter.FormatDuration(sw.Elapsed);
            if (already is null)
            {
                entry.Message += conn.EncryptionText is { Length: > 0 } enc ? $" ({enc})" : "";
                if (conn.IsExposed)
                    Output.Add(profile.Name, "Encryption", "This connection isn't encrypted: passwords in statements and all data cross the network as plain text. " +
                        "Turn on TLS at the server, or use an SSH tunnel; \"Use SSL: Required\" refuses to connect without it.", OutputStatus.Warning);
                if (conn.LowerCaseTableNames is { } note) Output.Add(profile.Name, "Names", note, OutputStatus.Info);
            }
            if (openQuery)
            {
                var existing = Factory.AllDocuments().OfType<SqlEditorViewModel>().FirstOrDefault(d => d.Connection == conn);
                if (existing is not null && already is not null) Activate(existing);
                else if (!RestoreTabs(conn)) NewQuery(conn);
            }
            return conn;
        }
        catch (Exception e)
        {
            entry.Status = OutputStatus.Error;
            entry.Message = e.Message;
            entry.Duration = ValueFormatter.FormatDuration(sw.Elapsed);
            await Dialogs.ShowErrorAsync("Cannot Connect", $"Could not connect to {profile.Name} ({profile.Summary}).\n\n{e.Message}");
            return null;
        }
    }

    /// <summary>Reopens the tabs saved for this connection; false if there were none.</summary>
    private bool RestoreTabs(ServerConnection conn)
    {
        AutoSaver.Unfreeze(conn);
        var ws = AutoSaver.Load(conn);
        if (ws is not null) SqlEditorViewModel.Navigator?.RestoreOpenPaths(conn, ws.ExpandedNodes);
        if (ws is not { Tabs.Count: > 0 }) return false;
        var opened = new List<WorkbenchDocument>();
        foreach (var tab in ws.Tabs)
        {
            WorkbenchDocument doc;
            if (tab.ObjectType is { } type)
                doc = new ObjectEditorViewModel(conn, this, tab.Schema ?? "", type, tab.ObjectName, tab.Text, savedEdited: true);
            else
            {
                // a file tab that wasn't edited shows the file as it is now (it may have changed since); one that was
                // edited keeps its edits, and one whose file has gone keeps the saved text, as edited
                var text = tab.Text;
                var restored = tab;
                if (tab.FilePath is { } file && !tab.IsDirty)
                {
                    try
                    {
                        var known = new Core.Text.FileEncoding(tab.Encoding ?? "utf-8", tab.Bom);
                        // a saved tab from before encodings were kept: a file that isn't UTF-8 is read as Western European
                        var now = ScriptFiles.Read(file, known);
                        text = now.Text;
                        restored = tab with { Encoding = now.Encoding.Name, Bom = now.Encoding.Bom };
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { restored = tab with { IsDirty = true }; }
                }
                var editor = new SqlEditorViewModel(conn, this, tab.Title, tab.Schema ?? conn.Profile.LastSchema, text);
                editor.RestoreFrom(restored);
                doc = editor;
                if (tab.Title.StartsWith("Query ", StringComparison.Ordinal) && int.TryParse(tab.Title[6..], out var n))
                    _queryNumbers[conn] = Math.Max(_queryNumbers.GetValueOrDefault(conn), n);
            }
            OpenDocument(doc);
            opened.Add(doc);
        }
        Activate(opened[Math.Clamp(ws.ActiveIndex, 0, opened.Count - 1)]);
        Output.Add(conn.Name, "Restore tabs", $"{opened.Count} tab(s) reopened", OutputStatus.Info);
        return true;
    }

    public async Task DisconnectAsync(ServerConnection conn)
    {
        AutoSaver.SaveAndFreeze(conn);
        var docs = Factory.AllDocuments().Where(d => d.Connection == conn).ToList();
        foreach (var d in docs)
            if (!await d.ConfirmCloseAsync())
            {
                AutoSaver.Unfreeze(conn);
                return;
            }
        if (!await ConfirmStopExportsAsync(conn))
        {
            AutoSaver.Unfreeze(conn);
            return;
        }
        await Connections.CloseAsync(conn);
        Output.Add(conn.Name, "Disconnect", "Closed", OutputStatus.Info);
    }

    private readonly List<(ServerConnection Connection, string What, CancellationTokenSource Stop, Task Done)> _exports = [];

    /// <summary>Runs an export that has no tab of its own, so closing the connection or the app asks about it first.</summary>
    public async Task<T> RunExportAsync<T>(ServerConnection conn, string what, Func<CancellationToken, Task<T>> work)
    {
        using var stop = new CancellationTokenSource();
        var task = work(stop.Token);
        var item = (conn, what, stop, (Task)task);
        _exports.Add(item);
        try { return await task; }
        finally { _exports.Remove(item); }
    }

    /// <summary>Exports still running (on this connection, or any): asks, and stops them. False: the user wants to wait.</summary>
    public async Task<bool> ConfirmStopExportsAsync(ServerConnection? conn)
    {
        var running = _exports.Where(e => conn is null || e.Connection == conn).ToList();
        if (running.Count == 0) return true;
        if (!await Dialogs.ConfirmAsync("Export running", string.Join("\n", running.Select(e => e.What)) + "\n\nStill running. Stop and leave the files unfinished?", "Stop"))
            return false;
        foreach (var e in running.Where(e => !e.Done.IsCompleted)) e.Stop.Cancel();
        await Task.WhenAny(Task.WhenAll(running.Select(e => e.Done)), Task.Delay(3000));   // never holds up the exit for long
        return true;
    }

    /// <summary>The SQL editor to send text to: the active one for this connection, or a new one.</summary>
    public SqlEditorViewModel EditorFor(ServerConnection conn)
    {
        if (ActiveDocument is SqlEditorViewModel e && e.Connection == conn) return e;
        return Factory.AllDocuments().OfType<SqlEditorViewModel>().LastOrDefault(d => d.Connection == conn) ?? NewQuery(conn);
    }

    public T OpenOrActivate<T>(Func<T, bool> match, Func<T> create) where T : WorkbenchDocument
    {
        var existing = Factory.AllDocuments().OfType<T>().FirstOrDefault(match);
        if (existing is not null)
        {
            Activate(existing);
            return existing;
        }
        var doc = create();
        OpenDocument(doc);
        return doc;
    }
}
