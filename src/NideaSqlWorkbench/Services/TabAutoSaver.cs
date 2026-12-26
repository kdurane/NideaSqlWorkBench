using Avalonia.Threading;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Services;

/// <summary>
/// Saves each connection's open SQL editor tabs (text, file, schema, caret) a few seconds after they change, and when
/// the connection closes or the app exits, so the next connect reopens them (Settings > Restore tabs).
/// </summary>
public sealed class TabAutoSaver
{
    private readonly Shell _shell;
    private readonly AppSettings _settings;
    private readonly TabWorkspaceStore _store = new();
    private readonly HashSet<ServerConnection> _dirty = [];
    private readonly HashSet<ServerConnection> _frozen = [];   // closing: its tabs are going, keep what was saved
    private readonly DispatcherTimer _timer;

    public TabAutoSaver(Shell shell, AppSettings settings)
    {
        _shell = shell;
        _settings = settings;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(1, settings.AutoSaveSeconds)) };
        _timer.Tick += (_, _) => SaveDirty();
        _timer.Start();
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.AutoSaveSeconds)) _timer.Interval = TimeSpan.FromSeconds(Math.Max(1, settings.AutoSaveSeconds));
        };
        shell.Factory.DocumentClosed += d =>
        {
            if (d.Connection is { } c) MarkDirty(c);
        };
    }

    public SavedWorkspace? Load(ServerConnection conn) => _settings.RestoreTabs ? _store.Load(conn.Profile.Id) : null;

    /// <summary>Called by editors when their text, file or schema changes.</summary>
    public void MarkDirty(ServerConnection conn)
    {
        lock (_dirty) _dirty.Add(conn);
    }

    private void SaveDirty()
    {
        List<ServerConnection> list;
        lock (_dirty) { list = [.. _dirty]; _dirty.Clear(); }
        foreach (var c in list) Save(c);
    }

    public void Save(ServerConnection conn)
    {
        if (!_settings.RestoreTabs || _frozen.Contains(conn)) return;
        var tabs = _shell.Factory.AllDocuments().Where(d => d.Connection == conn && d is ISavedTab).ToList();
        var ws = new SavedWorkspace
        {
            Tabs = tabs.Select(t => ((ISavedTab)t).ToSavedTab()).ToList(),
            ActiveIndex = Math.Max(0, tabs.IndexOf(_shell.ActiveDocument!)),
            ExpandedNodes = SqlEditorViewModel.Navigator?.OpenPaths(conn) ?? [],
        };
        try
        {
            _store.Save(conn.Profile.Id, ws);
            _failing.Remove(conn);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            // said once (not every few seconds), and again only after a save has worked
            if (_failing.Add(conn)) _shell.Output.Add(conn.Name, "Auto-save tabs", "Couldn't save the open tabs: " + e.Message, OutputStatus.Warning);
        }
    }

    private readonly HashSet<ServerConnection> _failing = [];

    /// <summary>
    /// True when this connection's tabs were just saved for reopening (disconnect, exit) with tab restore on: closing
    /// them loses nothing, so they don't ask.
    /// </summary>
    public bool WillRestore(ServerConnection conn) => _settings.RestoreTabs && _frozen.Contains(conn);

    /// <summary>Saves now and stops saving this connection (its tabs are about to close with it).</summary>
    public void SaveAndFreeze(ServerConnection conn)
    {
        Save(conn);
        _frozen.Add(conn);
        lock (_dirty) _dirty.Remove(conn);
    }

    public void Unfreeze(ServerConnection conn) => _frozen.Remove(conn);

    public void SaveAllAndFreeze()
    {
        foreach (var c in _shell.Connections.Open.ToList()) SaveAndFreeze(c);
    }
}
