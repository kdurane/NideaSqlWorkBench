using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>An instrument (what's measured) or a consumer (what's kept) and its switches.</summary>
public sealed partial class InstrumentRow(string name, bool enabled, bool? timed) : ObservableObject
{
    public string Name { get; } = name;
    public bool HasTimed => timed is not null;
    public bool WasEnabled { get; private set; } = enabled;
    public bool WasTimed { get; private set; } = timed == true;

    [ObservableProperty]
    public partial bool Enabled { get; set; } = enabled;

    [ObservableProperty]
    public partial bool Timed { get; set; } = timed == true;

    public bool IsChanged => Enabled != WasEnabled || Timed != WasTimed;
}

/// <summary>
/// Performance Schema Setup: which instruments measure and which consumers keep what they measure. Lasts until the
/// server restarts; whether performance_schema is on at all is decided when it starts.
/// </summary>
public sealed partial class PerformanceSetupViewModel : AdminPageViewModel
{
    public const string Off = "performance_schema is off on this server. To turn it on, set performance_schema = ON in the options file and restart (it uses some memory).";

    private readonly List<InstrumentRow> _all = [];

    public PerformanceSetupViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Performance Schema Setup") => _ = LoadAsync();

    public ObservableCollection<InstrumentRow> Consumers { get; } = [];
    public ObservableCollection<InstrumentRow> Instruments { get; } = [];

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    [ObservableProperty]
    public partial string Note { get; set; } = "";

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    partial void OnFilterChanged(string value) => ShowInstruments();

    private void ShowInstruments()
    {
        Instruments.Clear();
        foreach (var i in _all.Where(i => i.Name.Contains(Filter.Trim(), StringComparison.OrdinalIgnoreCase))) Instruments.Add(i);
    }

    private IEnumerable<InstrumentRow> Changed => Consumers.Concat(_all).Where(r => r.IsChanged);

    [RelayCommand]
    private async Task Refresh()
    {
        if (Changed.Any() && !await Shell.Dialogs.ConfirmAsync("Performance Schema Setup", "Read the settings again and lose the changes that aren't applied?", "Reload")) return;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        Error = "";
        try
        {
            IsOn = Convert.ToInt32(await Conn.Meta.ScalarAsync("SELECT @@performance_schema") ?? 0) == 1;
            Note = IsOn ? "Changes last until the server restarts." : Off;
            var consumers = await Conn.Meta.QueryAsync("SELECT NAME, ENABLED = 'YES' FROM performance_schema.setup_consumers ORDER BY NAME");
            var instruments = await Conn.Meta.QueryAsync("SELECT NAME, ENABLED = 'YES', TIMED = 'YES' FROM performance_schema.setup_instruments ORDER BY NAME");
            Consumers.Clear();
            foreach (var r in consumers) Consumers.Add(new((string)r[0]!, Convert.ToInt32(r[1]) == 1, null));
            _all.Clear();
            _all.AddRange(instruments.Select(r => new InstrumentRow((string)r[0]!, Convert.ToInt32(r[1]) == 1, Convert.ToInt32(r[2] ?? 0) == 1)));
            ShowInstruments();
        }
        catch (Exception e) { Error = e.Message; }
    }

    private void SetShown(bool on)
    {
        foreach (var i in Instruments) (i.Enabled, i.Timed) = (on, on);
    }

    [RelayCommand]
    private void EnableShown() => SetShown(true);

    [RelayCommand]
    private void DisableShown() => SetShown(false);

    /// <summary>The changes as few statements: rows set the same way go together.</summary>
    public List<string> Statements()
    {
        var sql = new List<string>();
        foreach (var g in Consumers.Where(r => r.IsChanged).GroupBy(r => r.Enabled))
            sql.Add($"UPDATE performance_schema.setup_consumers SET ENABLED = '{(g.Key ? "YES" : "NO")}' WHERE NAME IN ({Names(g)})");
        foreach (var g in _all.Where(r => r.IsChanged).GroupBy(r => (r.Enabled, r.Timed)))
            sql.Add($"UPDATE performance_schema.setup_instruments SET ENABLED = '{(g.Key.Enabled ? "YES" : "NO")}', TIMED = '{(g.Key.Timed ? "YES" : "NO")}' WHERE NAME IN ({Names(g)})");
        return sql;
        static string Names(IEnumerable<InstrumentRow> rows) => string.Join(", ", rows.Select(r => SqlQuote.String(r.Name)));
    }

    [RelayCommand]
    private async Task Apply()
    {
        var sql = Statements();
        if (sql.Count == 0) { Note = "Nothing was changed."; return; }
        await RunAsync("Apply Performance Schema Setup", $"Change what's measured on {Conn.Where}? More instruments means more work for the server.", "Apply", sql);
    }

    [RelayCommand]
    private Task ClearStatistics() => RunAsync("Clear Statistics", $"Set every performance_schema counter on {Conn.Where} back to zero? The Performance Reports start again from now.", "Clear", ["CALL sys.ps_truncate_all_tables(FALSE)"]);

    [RelayCommand]
    private Task ResetSetup() => RunAsync("Reset Setup", $"Put the performance_schema settings of {Conn.Where} back to the server's defaults?", "Reset", ["CALL sys.ps_setup_reset_to_default(FALSE)"]);

    private async Task RunAsync(string title, string question, string ok, List<string> sql)
    {
        if (!await Shell.Dialogs.ConfirmAsync(title, question, ok, string.Join(";\n", sql) + ";")) return;
        try
        {
            // these tables' updates aren't for replicas or the binary log, and the CALLs set session variables: a session of its own
            await using var session = Conn.NewDetachedSession();
            await session.OpenAsync();
            foreach (var s in sql) await session.ExecuteAsync(s);
            Shell.Output.Add(Conn.Name, title, "OK", OutputStatus.Ok);
            await LoadAsync();
        }
        catch (Exception e)
        {
            Shell.Output.Add(Conn.Name, title, e.Message, OutputStatus.Error);
            Error = e.Message;
        }
    }

    public override async Task<bool> ConfirmCloseAsync() =>
        !Changed.Any() || await Shell.Dialogs.ConfirmAsync("Unsaved changes", "The performance schema settings have changes that haven't been applied. Close and lose them?", "Close");
}
