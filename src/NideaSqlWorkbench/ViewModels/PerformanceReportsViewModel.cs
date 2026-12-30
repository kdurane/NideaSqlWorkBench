using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <param name="View">The view in the sys schema.</param>
/// <param name="Needs">It counts with performance_schema, so it's empty while that's off.</param>
/// <param name="Slow">Reading it is work for the server: asked about first.</param>
public sealed record PerformanceReport(string Group, string Title, string View, string About, bool Needs = true, bool Slow = false)
{
    public bool IsGroup => View.Length == 0;
}

/// <summary>Performance Reports: the server's own sys schema views, by subject.</summary>
public sealed partial class PerformanceReportsViewModel : AdminPageViewModel
{
    private static readonly PerformanceReport[] All =
    [
        new("Statements", "Statement Analysis", "statement_analysis", "Statements by the time they take in all: how often, how long, rows read against rows returned."),
        new("Statements", "Slowest 5 Percent", "statements_with_runtimes_in_95th_percentile", "Statements whose average time is in the slowest 5 percent."),
        new("Statements", "Full Table Scans", "statements_with_full_table_scans", "Statements that read a whole table for want of an index."),
        new("Statements", "Sorting", "statements_with_sorting", "Statements that sort, and whether the sorts fit in memory."),
        new("Statements", "Temporary Tables", "statements_with_temp_tables", "Statements that make temporary tables, in memory or on disk."),
        new("Statements", "Errors and Warnings", "statements_with_errors_or_warnings", "Statements that failed or gave warnings."),
        new("Schemas", "Unused Indexes", "schema_unused_indexes", "Indexes nothing has read since the server started. Let it run through a normal month before dropping any."),
        new("Schemas", "Redundant Indexes", "schema_redundant_indexes", "Indexes another index already covers.", Needs: false),
        new("Schemas", "Table Statistics", "schema_table_statistics", "Rows read and changed and time spent, per table."),
        new("Schemas", "Index Statistics", "schema_index_statistics", "Rows read and changed through each index."),
        new("Schemas", "Tables Read in Full", "schema_tables_with_full_table_scans", "Tables read without an index."),
        new("Schemas", "AUTO_INCREMENT Columns", "schema_auto_increment_columns", "How far each AUTO_INCREMENT column has got towards the most its type holds.", Needs: false),
        new("Schemas", "Object Overview", "schema_object_overview", "How many objects of each kind each schema has.", Needs: false),
        new("Schemas", "Tables Waiting for a Lock", "schema_table_lock_waits", "Statements waiting for another to let go of a table's definition (ALTER behind a long SELECT)."),
        new("InnoDB", "Lock Waits", "innodb_lock_waits", "Transactions waiting for a row another one has locked.", Needs: false),
        new("InnoDB", "Buffer Pool by Schema", "innodb_buffer_stats_by_schema", "What the buffer pool holds, by schema.", Needs: false, Slow: true),
        new("InnoDB", "Buffer Pool by Table", "innodb_buffer_stats_by_table", "What the buffer pool holds, by table.", Needs: false, Slow: true),
        new("Files", "Busiest Files by Time", "io_global_by_file_by_latency", "Time spent reading and writing each file."),
        new("Files", "Busiest Files by Bytes", "io_global_by_file_by_bytes", "Bytes read and written, per file."),
        new("Files", "By Kind of Work", "io_global_by_wait_by_latency", "Time spent on files, by what for (data, logs, binary log)."),
        new("Files", "By Thread", "io_by_thread_by_latency", "Time spent on files, per connection."),
        new("Memory", "Total", "memory_global_total", "Memory the server has allocated."),
        new("Memory", "By Use", "memory_global_by_current_bytes", "Memory in use now, by what for."),
        new("Memory", "By User", "memory_by_user_by_current_bytes", "Memory in use now, per account."),
        new("Memory", "By Thread", "memory_by_thread_by_current_bytes", "Memory in use now, per connection."),
        new("Users and Hosts", "Users", "user_summary", "Statements, time, connections and memory per account."),
        new("Users and Hosts", "Statements by User", "user_summary_by_statement_type", "Kinds of statement each account runs."),
        new("Users and Hosts", "File Work by User", "user_summary_by_file_io", "Time spent on files, per account."),
        new("Users and Hosts", "Hosts", "host_summary", "Statements, time, connections and memory per client address."),
        new("Users and Hosts", "Sessions", "session", "What each connection is doing now, in more detail than Client Connections."),
        new("Waits", "By Time", "waits_global_by_latency", "What the server's threads wait for."),
        new("Waits", "Classes by Time", "wait_classes_global_by_latency", "Waits by kind."),
        new("Waits", "By User", "waits_by_user_by_latency", "What each account's connections wait for."),
        new("Server", "Metrics", "metrics", "Every counter the server has: status variables, InnoDB metrics, memory.", Needs: false),
        new("Server", "Encrypted Sessions", "session_ssl_status", "Which connections use TLS, and the version."),
    ];

    private bool _on;

    public PerformanceReportsViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Performance Reports") => _ = LoadAsync();

    /// <summary>The reports this server has, with a heading before each group.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PerformanceReport> Reports { get; set; } = [];

    [ObservableProperty]
    public partial PerformanceReport? Selected { get; set; }

    [ObservableProperty]
    public partial ResultSetViewModel? Rows { get; set; }

    /// <summary>Times in picoseconds and sizes in bytes, to sort by; else as "1.2 s", "3 MiB".</summary>
    [ObservableProperty]
    public partial bool RawNumbers { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string Note { get; set; } = "";

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    partial void OnSelectedChanged(PerformanceReport? value)
    {
        if (value is { IsGroup: false }) _ = ShowAsync();
    }

    partial void OnRawNumbersChanged(bool value) => _ = ShowAsync();

    private async Task LoadAsync()
    {
        try
        {
            _on = Convert.ToInt32(await Conn.Meta.ScalarAsync("SELECT @@performance_schema") ?? 0) == 1;
            var there = (await Conn.Meta.QueryAsync("SELECT TABLE_NAME FROM information_schema.VIEWS WHERE TABLE_SCHEMA = 'sys'")).Select(r => (string)r[0]!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (there.Count == 0)
            {
                Error = "This server has no sys schema (MariaDB has it from 10.6), or this account can't see it.";
                return;
            }
            Reports = [.. All.Where(r => there.Contains(r.View)).GroupBy(r => r.Group).SelectMany(g => g.Prepend(new PerformanceReport(g.Key, g.Key, "", "")))];
            Note = _on ? "" : PerformanceSetupViewModel.Off + " Reports that count with it are empty until then.";
        }
        catch (Exception e) { Error = e.Message; }
    }

    [RelayCommand]
    private Task Refresh() => Reports.Count == 0 ? LoadAsync() : ShowAsync();

    private int _asked;

    private async Task ShowAsync()
    {
        if (Selected is not { IsGroup: false } report) return;
        var asked = ++_asked;
        if (report.Slow && Conn.Profile.IsProduction && !await Shell.Dialogs.ConfirmAsync("Performance Reports", $"{report.Title} reads every page of the buffer pool, which slows a busy server while it runs. Run it on {Conn.Where}?", "Run")) return;
        IsBusy = true;
        Error = "";
        try
        {
            // a connection of its own: some of these take a while, and the navigator shouldn't wait
            await using var session = Conn.NewDetachedSession();
            await session.OpenAsync();
            var result = await session.QueryTableAsync($"SELECT * FROM sys.{SqlQuote.Identifier((RawNumbers ? "x$" : "") + report.View)} LIMIT 5000");
            // not every view has a raw twin
            if (result.Error is not null && RawNumbers) result = await session.QueryTableAsync($"SELECT * FROM sys.{SqlQuote.Identifier(report.View)} LIMIT 5000");
            if (asked != _asked) return;
            if (result.Error is not null) { Error = result.Error; Rows = null; return; }
            Rows = new ResultSetViewModel(result, 1, null, _ => Task.CompletedTask);
            Note = report.About + (report.Needs && !_on ? " " + PerformanceSetupViewModel.Off : "");
        }
        catch (Exception e) { if (asked == _asked) Error = e.Message; }
        finally { if (asked == _asked) IsBusy = false; }
    }
}
