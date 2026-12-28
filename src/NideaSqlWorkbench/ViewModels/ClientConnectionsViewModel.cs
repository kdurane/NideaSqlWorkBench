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
    public long? SelectedId { get; set; }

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
        if (_again) { _again = false; await Refresh(); }
    }

    [RelayCommand]
    private Task KillConnection() => Kill("KILL CONNECTION");

    [RelayCommand]
    private Task KillQuery() => Kill("KILL QUERY");

    private async Task Kill(string verb)
    {
        if (SelectedId is not { } id) return;
        if (!await Shell.Dialogs.ConfirmAsync(verb, $"{verb} {id}?", "Kill")) return;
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
