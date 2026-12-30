using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>A live figure with its recent history (for the small charts).</summary>
public sealed partial class StatSeries(string title, string unit) : ObservableObject
{
    public string Title { get; } = title;
    public string Unit { get; } = unit;
    public ObservableCollection<double> Values { get; } = [];
    [ObservableProperty]
    public partial string Current { get; set; } = "";

    public void Add(double v, string text)
    {
        Values.Add(v);
        if (Values.Count > 120) Values.RemoveAt(0);
        Current = text;
    }
}

/// <summary>
/// Server Status / Dashboard: the server's identity and features, and live charts of connections, traffic, queries
/// and InnoDB activity, sampled from SHOW GLOBAL STATUS once a second while the tab is open.
/// </summary>
public sealed partial class ServerStatusViewModel : AdminPageViewModel
{
    private readonly DispatcherTimer _timer;
    private Dictionary<string, double>? _last;
    private DateTime _lastTime;
    private bool _busy;

    public ServerStatusViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Server Status")
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await SampleAsync();
        _ = LoadInfoAsync();
        _timer.Start();
    }

    public ObservableCollection<InfoLine> Info { get; } = [];
    public ObservableCollection<InfoLine> Features { get; } = [];
    public ObservableCollection<InfoLine> Directories { get; } = [];

    public StatSeries Connections { get; } = new("Connections", "");
    public StatSeries TrafficIn { get; } = new("Traffic In", "/s");
    public StatSeries TrafficOut { get; } = new("Traffic Out", "/s");
    public StatSeries Queries { get; } = new("Queries", "/s");
    public StatSeries Selects { get; } = new("SELECT", "/s");
    public StatSeries Writes { get; } = new("INSERT/UPDATE/DELETE", "/s");
    public StatSeries BufferUsage { get; } = new("InnoDB Buffer Usage", "%");
    public StatSeries InnoReads { get; } = new("InnoDB Disk Reads", "/s");
    public StatSeries InnoWrites { get; } = new("InnoDB Disk Writes", "/s");
    public StatSeries KeyEfficiency { get; } = new("Key Efficiency", "%");

    public IReadOnlyList<StatSeries> Charts => [Connections, TrafficIn, TrafficOut, Queries, Selects, Writes, BufferUsage, InnoReads, InnoWrites, KeyEfficiency];

    [ObservableProperty]
    public partial string Uptime { get; set; } = "";

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    [ObservableProperty]
    public partial bool IsRunning { get; set; } = true;

    private async Task LoadInfoAsync()
    {
        try
        {
            var vars = (await Conn.Meta.QueryAsync("SHOW GLOBAL VARIABLES"))
                .ToDictionary(r => (string)r[0]!, r => r[1]?.ToString() ?? "", StringComparer.OrdinalIgnoreCase);
            string V(string k) => vars.TryGetValue(k, out var v) ? v : "";
            Info.Add(new("Host", Conn.Profile.Host + " (" + V("hostname") + ")"));
            Info.Add(new("Port", V("port")));
            Info.Add(new("This connection", Conn.EncryptionText));
            Info.Add(new("Version", V("version")));
            Info.Add(new("Compiled for", $"{V("version_compile_os")} ({V("version_compile_machine")})"));
            Info.Add(new("Configuration file", V("config_file").Length > 0 ? V("config_file") : "(not reported)"));
            Info.Add(new("Default storage engine", V("default_storage_engine")));
            Info.Add(new("Character set", $"{V("character_set_server")} / {V("collation_server")}"));
            Info.Add(new("Max connections", V("max_connections")));
            Info.Add(new("Time zone", V("system_time_zone") + (V("time_zone") is { Length: > 0 } tz ? $" (session {tz})" : "")));

            static string OnOff(string v) => v.Equals("ON", StringComparison.OrdinalIgnoreCase) || v == "1" ? "On" : v.Length == 0 ? "n/a" : "Off";
            Features.Add(new("Performance Schema", OnOff(V("performance_schema"))));
            Features.Add(new("Thread pool", V("thread_handling")));
            Features.Add(new("SSL", V("have_ssl")));
            Features.Add(new("Binary log", OnOff(V("log_bin"))));
            Features.Add(new("Binary log format", V("binlog_format")));
            Features.Add(new("GTID strict mode", OnOff(V("gtid_strict_mode"))));
            Features.Add(new("Slow query log", OnOff(V("slow_query_log"))));
            Features.Add(new("General log", OnOff(V("general_log"))));
            Features.Add(new("Query cache", V("query_cache_type")));
            Features.Add(new("InnoDB buffer pool", ValueFormatter.FormatSize(long.TryParse(V("innodb_buffer_pool_size"), out var bp) ? bp : 0)));
            Features.Add(new("Read only", OnOff(V("read_only"))));

            Directories.Add(new("Base directory", V("basedir")));
            Directories.Add(new("Data directory", V("datadir")));
            Directories.Add(new("Plugins directory", V("plugin_dir")));
            Directories.Add(new("Temp directory", V("tmpdir")));
            Directories.Add(new("Error log", V("log_error")));
            Directories.Add(new("Slow query log file", V("slow_query_log_file")));
            Directories.Add(new("General log file", V("general_log_file")));
        }
        catch (Exception e) { Error = e.Message; }
    }

    private async Task SampleAsync()
    {
        if (_busy || !IsRunning) return;
        _busy = true;
        try
        {
            var now = DateTime.UtcNow;
            var st = (await Conn.Meta.QueryAsync("SHOW GLOBAL STATUS"))
                .ToDictionary(r => (string)r[0]!, r => double.TryParse(r[1]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0,
                    StringComparer.OrdinalIgnoreCase);
            double S(string k) => st.TryGetValue(k, out var v) ? v : 0;
            var up = TimeSpan.FromSeconds(S("Uptime"));
            Uptime = $"{(int)up.TotalDays}d {up.Hours}h {up.Minutes}m {up.Seconds}s";

            Connections.Add(S("Threads_connected"), $"{S("Threads_connected"):0} connected · {S("Threads_running"):0} running");
            var bufTotal = S("Innodb_buffer_pool_pages_total");
            var bufFree = S("Innodb_buffer_pool_pages_free");
            var usage = bufTotal > 0 ? 100 * (bufTotal - bufFree) / bufTotal : 0;
            BufferUsage.Add(usage, $"{usage:0.0}%");
            var keyReq = S("Key_read_requests");
            var keyEff = keyReq > 0 ? 100 * (1 - S("Key_reads") / keyReq) : 100;
            KeyEfficiency.Add(keyEff, $"{keyEff:0.0}%");

            if (_last is not null)
            {
                var secs = Math.Max(0.001, (now - _lastTime).TotalSeconds);
                double Rate(string k) => Math.Max(0, (S(k) - (_last.TryGetValue(k, out var v) ? v : 0)) / secs);
                var rin = Rate("Bytes_received");
                var rout = Rate("Bytes_sent");
                TrafficIn.Add(rin, ValueFormatter.FormatSize((long)rin) + "/s");
                TrafficOut.Add(rout, ValueFormatter.FormatSize((long)rout) + "/s");
                var q = Rate("Questions");
                Queries.Add(q, $"{q:0.#}/s");
                var sel = Rate("Com_select");
                Selects.Add(sel, $"{sel:0.#}/s");
                var w = Rate("Com_insert") + Rate("Com_update") + Rate("Com_delete") + Rate("Com_replace");
                Writes.Add(w, $"{w:0.#}/s");
                var ir = Rate("Innodb_data_reads");
                InnoReads.Add(ir, $"{ir:0.#}/s");
                var iw = Rate("Innodb_data_writes");
                InnoWrites.Add(iw, $"{iw:0.#}/s");
            }
            _last = st;
            _lastTime = now;
            Error = "";
        }
        catch (Exception e) { Error = e.Message; }
        finally { _busy = false; }
    }

    public override void Closed() => _timer.Stop();
}
