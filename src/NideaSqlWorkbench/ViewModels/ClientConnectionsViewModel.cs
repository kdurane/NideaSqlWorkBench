using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>Client Connections: the server's process list, refreshed on a timer, with Kill Connection / Kill Query.</summary>
public sealed partial class ClientConnectionsViewModel : AdminPageViewModel
{
    private readonly DispatcherTimer _timer;
    private bool _busy, _again;   // _again: a filter changed mid-refresh, so run once more

    public ClientConnectionsViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Client Connections")
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(RefreshSeconds) };
        _timer.Tick += async (_, _) => await Refresh();
        _ = Refresh();
        _timer.Start();
    }

    public static IReadOnlyList<RefreshOption> RefreshOptions { get; } =
    [
        new(0, "Off"),
        new(15, "15 seconds"),
        new(30, "30 seconds"),
        new(60, "1 minute"),
        new(2 * 60, "2 minutes"),
        new(5 * 60, "5 minutes"),
        new(10 * 60, "10 minutes"),
        new(15 * 60, "15 minutes"),
        new(30 * 60, "30 minutes"),
    ];

    public RefreshOption SelectedRefresh
    {
        get => RefreshOptions.FirstOrDefault(o => o.Seconds == RefreshSeconds) ?? RefreshOptions[1];
        set => RefreshSeconds = value?.Seconds ?? RefreshSeconds;
    }

    [ObservableProperty]
    public partial ResultSetViewModel? Grid { get; set; }

    [ObservableProperty]
    public partial bool HideSleeping { get; set; }

    [ObservableProperty]
    public partial bool HideSystem { get; set; } = true;

    [ObservableProperty]
    public partial int RefreshSeconds { get; set; } = 15;

    [ObservableProperty]
    public partial string Summary { get; set; } = "";

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    /// <summary>The selected row's connection id (the view sets it from the grid).</summary>
    public long? SelectedId
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (ShowLocks) _ = LoadLocksAsync();
        }
    }

    // ---- what the selected connection has locked, and who's waiting for whom

    /// <summary>The Locks pane is open.</summary>
    [ObservableProperty]
    public partial bool ShowLocks { get; set; }

    /// <summary>0 lock waits (all connections), 1 the connection's transaction and row locks, 2 its metadata locks.</summary>
    [ObservableProperty]
    public partial int LockTab { get; set; }

    [ObservableProperty]
    public partial ResultSetViewModel? Locks { get; set; }

    [ObservableProperty]
    public partial string LockNote { get; set; } = "";

    /// <summary>Metadata locks need a plugin that comes with MariaDB but isn't loaded: offer to.</summary>
    [ObservableProperty]
    public partial bool CanInstallLockInfo { get; set; }

    partial void OnShowLocksChanged(bool value) { if (value) _ = LoadLocksAsync(); }
    partial void OnLockTabChanged(int value) => _ = LoadLocksAsync();

    private int _lockAsked;

    private async Task LoadLocksAsync()
    {
        var asked = ++_lockAsked;
        var id = SelectedId;
        CanInstallLockInfo = false;
        if (LockTab > 0 && id is null)
        {
            Locks = null;
            LockNote = "Select a connection above.";
            return;
        }
        var maria = Conn.IsMariaDb;
        var sql = (LockTab, maria) switch
        {
            // who waits and who's in the way, with what each is running
            (0, true) => "SELECT r.trx_mysql_thread_id AS `Waiting Id`, TIMESTAMPDIFF(SECOND, r.trx_wait_started, NOW()) AS `For (s)`, l.lock_table AS `Table`, l.lock_index AS `Index`, l.lock_data AS `Row`, r.trx_query AS `Waiting Query`, " +
                         "b.trx_mysql_thread_id AS `Blocked By Id`, TIMESTAMPDIFF(SECOND, b.trx_started, NOW()) AS `Its Transaction (s)`, b.trx_query AS `Its Query Now` " +
                         "FROM information_schema.INNODB_LOCK_WAITS w JOIN information_schema.INNODB_TRX r ON r.trx_id = w.requesting_trx_id JOIN information_schema.INNODB_TRX b ON b.trx_id = w.blocking_trx_id " +
                         "LEFT JOIN information_schema.INNODB_LOCKS l ON l.lock_id = w.requested_lock_id ORDER BY 2 DESC",
            (0, false) => "SELECT waiting_pid AS `Waiting Id`, wait_age_secs AS `For (s)`, locked_table AS `Table`, locked_index AS `Index`, waiting_query AS `Waiting Query`, blocking_pid AS `Blocked By Id`, blocking_query AS `Its Query Now` FROM sys.innodb_lock_waits ORDER BY 2 DESC",
            (1, _) => "SELECT trx_state AS `State`, trx_started AS `Started`, trx_isolation_level AS `Isolation`, trx_tables_locked AS `Tables Locked`, trx_rows_locked AS `Rows Locked`, trx_rows_modified AS `Rows Changed`, trx_wait_started AS `Waiting Since`, trx_query AS `Query` " +
                      $"FROM information_schema.INNODB_TRX WHERE trx_mysql_thread_id = {id}",
            (_, true) => $"SELECT TABLE_SCHEMA AS `Schema`, TABLE_NAME AS `Name`, LOCK_TYPE AS `Kind`, LOCK_MODE AS `Mode` FROM information_schema.METADATA_LOCK_INFO WHERE THREAD_ID = {id}",
            _ => "SELECT l.OBJECT_SCHEMA AS `Schema`, l.OBJECT_NAME AS `Name`, l.OBJECT_TYPE AS `Kind`, l.LOCK_TYPE AS `Mode`, l.LOCK_STATUS AS `Status` FROM performance_schema.metadata_locks l " +
                 $"JOIN performance_schema.threads t ON t.THREAD_ID = l.OWNER_THREAD_ID WHERE t.PROCESSLIST_ID = {id}",
        };
        try
        {
            var result = await Conn.Meta.QueryTableAsync(sql);
            if (asked != _lockAsked) return;
            if (result.Error is not null)
            {
                Locks = null;
                CanInstallLockInfo = LockTab == 2 && maria && result.ErrorCode == 1109;
                LockNote = CanInstallLockInfo ? "Showing metadata locks (which tables a connection's statement or transaction holds) needs the server's metadata_lock_info plugin, which isn't loaded." : result.Error;
                return;
            }
            Locks = new ResultSetViewModel(result, 1, null, _ => Task.CompletedTask);
            LockNote = result.Rows.Count > 0 ? "" : LockTab switch
            {
                0 => "No transaction is waiting for another.",
                1 => $"Connection {id} has no transaction open.",
                _ => $"Connection {id} holds no metadata locks.",
            };
        }
        catch (Exception e)
        {
            if (asked != _lockAsked) return;
            Locks = null;
            LockNote = e.Message;
        }
    }

    [RelayCommand]
    private async Task InstallLockInfo()
    {
        const string sql = "INSTALL SONAME 'metadata_lock_info'";
        if (!await Shell.Dialogs.ConfirmAsync("Load Plugin", $"Load the metadata_lock_info plugin on {Conn.Where}? It comes with MariaDB, adds one information_schema table, and stays loaded after a restart (UNINSTALL SONAME 'metadata_lock_info' takes it out).", "Load", sql + ";")) return;
        try
        {
            await Conn.Meta.ExecuteAsync(sql);
            Shell.Output.Add(Conn.Name, sql, "OK", OutputStatus.Ok);
        }
        catch (Exception e)
        {
            await Shell.Dialogs.ShowErrorAsync("Load Plugin", e.Message);
            return;
        }
        await LoadLocksAsync();
    }

    partial void OnRefreshSecondsChanged(int value)
    {
        OnPropertyChanged(nameof(SelectedRefresh));
        _timer.Stop();
        if (value > 0)
        {
            _timer.Interval = TimeSpan.FromSeconds(value);
            _timer.Start();
        }
    }

    partial void OnHideSleepingChanged(bool value) => _ = Refresh();
    partial void OnHideSystemChanged(bool value) => _ = Refresh();

    [RelayCommand]
    private async Task Refresh()
    {
        if (_busy) { _again = true; return; }
        _busy = true;
        try
        {
            // never this panel's own query: it's always there, always running, and only because we're looking
            var where = new List<string> { "ID <> CONNECTION_ID()" };
            if (HideSleeping) where.Add("COMMAND <> 'Sleep'");
            if (HideSystem) where.Add("USER NOT IN ('system user', 'event_scheduler') AND COMMAND <> 'Daemon'");
            var tail = " FROM information_schema.PROCESSLIST WHERE " + string.Join(" AND ", where) + " ORDER BY ID";
            const string columns = "SELECT ID AS Id, USER AS User, HOST AS Host, DB AS DB, COMMAND AS Command, TIME AS Time, STATE AS State, INFO AS Info";
            var result = await Conn.Meta.QueryTableAsync(columns +
                ", ROUND(TIME_MS) AS `Time (ms)`, MEMORY_USED AS `Memory`, EXAMINED_ROWS AS `Rows Examined`" + tail);
            if (result.Error is not null)
                result = await Conn.Meta.QueryTableAsync(columns + tail);   // MySQL has no TIME_MS / MEMORY_USED / EXAMINED_ROWS
            if (result.Error is not null) { Error = result.Error; return; }
            Grid = new ResultSetViewModel(result, 1, null, _ => Task.CompletedTask);
            var threads = await Conn.Meta.QueryAsync("SHOW GLOBAL STATUS WHERE Variable_name IN ('Threads_connected','Threads_running','Threads_cached','Max_used_connections','Aborted_connects')");
            Summary = string.Join("   ", threads.Select(r => $"{((string)r[0]!).Replace('_', ' ')}: {r[1]}"));
            Error = "";
        }
        catch (Exception e) { Error = e.Message; }
        finally { _busy = false; }
        if (ShowLocks) await LoadLocksAsync();
        if (_again) { _again = false; await Refresh(); }
    }

    [RelayCommand]
    private Task KillConnection() => Kill("KILL CONNECTION");

    [RelayCommand]
    private Task KillQuery() => Kill("KILL QUERY");

    private async Task Kill(string verb)
    {
        if (SelectedId is not { } id) return;
        if (!await Shell.Dialogs.ConfirmAsync(verb, $"{verb} {id} on {Conn.Where}?" + (verb == "KILL CONNECTION" ? " What it hasn't committed is rolled back." : ""), "Kill")) return;
        try
        {
            await Conn.Meta.ExecuteAsync($"{verb} {id}");
            Shell.Output.Add(Conn.Name, $"{verb} {id}", "OK", OutputStatus.Ok);
            await Refresh();
        }
        catch (Exception e)
        {
            await Shell.Dialogs.ShowErrorAsync(verb, e.Message);
        }
    }

    public override void Closed() => _timer.Stop();
}

public sealed record RefreshOption(int Seconds, string Label)
{
    public override string ToString() => Label;
}
