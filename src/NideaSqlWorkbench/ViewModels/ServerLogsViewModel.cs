using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

public enum ServerLog { Error, Slow, General }

/// <summary>
/// Server Logs: the end of the error, slow query and general logs, from the tables they're kept in (log_output=TABLE),
/// else from the files on the server's computer (or its journal, when the error log goes there).
/// </summary>
public sealed partial class ServerLogsViewModel : ServerMachinePage
{
    private const int TailBytes = 512 * 1024;
    private Dictionary<string, string> _variables = [];
    private string _all = "";

    public ServerLogsViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Server Logs") => _ = Refresh();

    /// <summary>0 error, 1 slow queries, 2 general.</summary>
    [ObservableProperty]
    public partial int TabIndex { get; set; }

    private ServerLog Log => (ServerLog)TabIndex;

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowText))]
    public partial ResultSetViewModel? Rows { get; set; }

    public bool ShowText => Rows is null;

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    /// <summary>Where the log is and whether the server writes it.</summary>
    [ObservableProperty]
    public partial string Where { get; set; } = "";

    /// <summary>"Turn On" / "Turn Off", or empty for the error log, which is always on.</summary>
    [ObservableProperty]
    public partial string Switch { get; set; } = "";

    partial void OnTabIndexChanged(int value) => _ = Refresh();

    partial void OnFilterChanged(string value)
    {
        ShowLines();
        if (Rows is { } r) r.FilterText = value;
    }

    private void ShowLines() => Text = Filter.Trim() is { Length: > 0 } f
        ? string.Join('\n', _all.Split('\n').Where(l => l.Contains(f, StringComparison.OrdinalIgnoreCase))) : _all;

    private string Variable(string name) => _variables.GetValueOrDefault(name, "");
    private static bool IsOn(string value) => value is "ON" or "1";
    private string SwitchVariable => Log == ServerLog.Slow ? "slow_query_log" : "general_log";

    [RelayCommand]
    private async Task Refresh()
    {
        if (IsBusy) { _again = true; return; }
        do
        {
            _again = false;
            await WorkAsync("Reading the log…", LoadAsync);
        } while (_again);
    }

    private bool _again;

    private async Task LoadAsync()
    {
        _all = Text = Where = Switch = "";
        Rows = null;
        var rows = await Conn.Meta.QueryAsync("SHOW GLOBAL VARIABLES WHERE Variable_name IN ('log_error','slow_query_log','slow_query_log_file','general_log','general_log_file','log_output','datadir','long_query_time')");
        _variables = rows.ToDictionary(r => ((string)r[0]!).ToLowerInvariant(), r => r[1]?.ToString() ?? "");
        var log = Log;
        if (log != ServerLog.Error)
        {
            var on = IsOn(Variable(SwitchVariable));
            Switch = on ? "Turn Off…" : "Turn On…";
            Where = (on ? "On" : "Off: the server isn't writing it") + (log == ServerLog.Slow ? $" · queries over {Variable("long_query_time").TrimEnd('0').TrimEnd('.')} s" : "");
            if (Variable("log_output").Contains("NONE", StringComparison.OrdinalIgnoreCase)) { Where = "log_output is NONE: the server writes neither this log nor the other."; return; }
            if (Variable("log_output").Contains("TABLE", StringComparison.OrdinalIgnoreCase))
            {
                var table = log == ServerLog.Slow ? "slow_log" : "general_log";
                Where += $" · table mysql.{table}, newest first";
                var text = log == ServerLog.Slow ? "sql_text" : "argument";
                var result = await Conn.Meta.QueryTableAsync(log == ServerLog.Slow
                    ? $"SELECT start_time, user_host, query_time, lock_time, rows_sent, rows_examined, db, CONVERT({text} USING utf8mb4) AS query FROM mysql.slow_log ORDER BY start_time DESC LIMIT 1000"
                    : $"SELECT event_time, user_host, thread_id, command_type, CONVERT({text} USING utf8mb4) AS argument FROM mysql.general_log ORDER BY event_time DESC LIMIT 1000");
                if (result.Error is not null) throw new InvalidOperationException(result.Error);
                Rows = new ResultSetViewModel(result, 1, null, _ => Task.CompletedTask) { FilterText = Filter };
                return;
            }
        }
        var file = Variable(log switch { ServerLog.Error => "log_error", ServerLog.Slow => "slow_query_log_file", _ => "general_log_file" });
        var machine = await MachineAsync();
        if (file.Length == 0 || file.Equals("stderr", StringComparison.OrdinalIgnoreCase))
        {
            // log_error not set: the server's messages go to its output, which systemd keeps
            var unit = await machine.ServiceAsync(ClosedToken) ?? throw new InvalidOperationException("log_error isn't set, and the server doesn't run as a systemd service: its messages go wherever it was started from.");
            _all = await machine.JournalAsync(unit, 3000, ClosedToken);
            Where = $"journal of the service {unit} on {machine.Name}, last 3000 lines";
        }
        else
        {
            if (!file.StartsWith('/')) file = Variable("datadir").TrimEnd('/') + "/" + (file.StartsWith("./", StringComparison.Ordinal) ? file[2..] : file);
            _all = await machine.TailAsync(file, TailBytes, ClosedToken);
            Where += $"{(Where.Length > 0 ? " · " : "")}{file} on {machine.Name}, the last {ValueFormatter.FormatSize(TailBytes)} at most";
        }
        ShowLines();
    }

    /// <summary>Turns the slow query or general log on or off, until the server restarts.</summary>
    [RelayCommand]
    private async Task ToggleLog()
    {
        if (Log == ServerLog.Error || IsBusy) return;
        var on = !IsOn(Variable(SwitchVariable));
        var sql = $"SET GLOBAL {SwitchVariable} = {(on ? "ON" : "OFF")}";
        var warn = !on ? "" : Log == ServerLog.General
            ? "\n\nThe general log has EVERY statement of every client, with the values in them. It grows fast and slows a busy server: turn it off again when you're done."
            : "";
        if (!await Shell.Dialogs.ConfirmAsync(on ? "Turn Log On" : "Turn Log Off", $"{(on ? "Start" : "Stop")} writing the {(Log == ServerLog.Slow ? "slow query" : "general")} log on {Conn.Where}? It lasts until the server restarts.{warn}", on ? "Turn On" : "Turn Off", sql + ";"))
            return;
        try
        {
            await Conn.Meta.ExecuteAsync(sql);
            Shell.Output.Add(Conn.Name, sql, "OK", OutputStatus.Ok);
        }
        catch (Exception e)
        {
            Error = e.Message;
            return;
        }
        await Refresh();
    }
}
