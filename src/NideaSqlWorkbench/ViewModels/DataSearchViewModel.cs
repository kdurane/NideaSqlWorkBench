using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

public sealed partial class SearchSchema(string name) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    public partial bool Picked { get; set; }
}

/// <summary>Search Table Data: finds a value in the rows of many tables. Only reads.</summary>
public sealed partial class DataSearchViewModel : AdminPageViewModel
{
    private CancellationTokenSource? _cts;

    public DataSearchViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Search Table Data")
    {
        var current = (shell.ActiveDocument as SqlEditorViewModel)?.CurrentSchema ?? connection.Profile.LastSchema;
        foreach (var s in connection.Schemas.SchemaNames.Where(s => !SchemaCache.SystemSchemas.Contains(s)))
            Schemas.Add(new SearchSchema(s) { Picked = s == current });
    }

    public ObservableCollection<SearchSchema> Schemas { get; } = [];
    public ObservableCollection<SearchHit> Hits { get; } = [];
    public static string[] Modes { get; } = ["Contains", "Is exactly", "LIKE pattern", "Regular expression"];

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    public partial int ModeIndex { get; set; }

    [ObservableProperty]
    public partial string TableFilter { get; set; } = "";

    [ObservableProperty]
    public partial bool AllTypes { get; set; }

    [ObservableProperty]
    public partial int RowsPerTable { get; set; } = 100;

    [ObservableProperty]
    public partial SearchHit? Selected { get; set; }

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    protected override string? RunningWork => IsRunning ? "The search" : null;
    protected override void StopWork() => _cts?.Cancel();
    public override void Closed() => _cts?.Cancel();

    /// <summary>Ticks just this schema (opened from the navigator).</summary>
    public void PickOnly(string schema)
    {
        foreach (var s in Schemas) s.Picked = s.Name == schema;
    }

    [RelayCommand]
    private void Stop() => _cts?.Cancel();

    [RelayCommand]
    private async Task Search()
    {
        if (IsRunning) return;
        Error = "";
        var schemas = Schemas.Where(s => s.Picked).Select(s => s.Name).ToList();
        if (Text.Length == 0 || schemas.Count == 0)
        {
            Error = Text.Length == 0 ? "Type what to look for." : "Tick a schema to search.";
            return;
        }
        IsRunning = true;
        Hits.Clear();
        Progress = 0;
        _cts = new CancellationTokenSource();
        try
        {
            var ct = _cts.Token;
            var tables = new List<TableInfo>();
            foreach (var s in schemas)
            {
                Status = $"Reading the tables of {s}…";
                tables.AddRange((await Conn.Schemas.GetSchemaAsync(s)).Tables.Where(t => t.Kind == TableKind.Table && t.Name.Contains(TableFilter.Trim(), StringComparison.OrdinalIgnoreCase)));
                ct.ThrowIfCancellationRequested();
            }
            var options = new DataSearchOptions(Text, (SearchMode)ModeIndex, tables) { AllTypes = AllTypes, RowsPerTable = Math.Max(1, RowsPerTable) };
            var search = new DataSearch(Conn.Endpoint);
            void OnUi(Action a) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!ct.IsCancellationRequested) a(); });
            var problems = await Task.Run(() => search.RunAsync(options, hit => OnUi(() => Hits.Add(hit)), p => OnUi(() =>
            {
                Status = $"{p.Name}  ({p.Table} of {p.Tables} tables)";
                Progress = 100.0 * p.Table / Math.Max(1, p.Tables);
            }), ct), ct);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);   // the last hits first
            Status = $"{Hits.Count} match(es) in {Hits.Select(h => (h.Schema, h.Table)).Distinct().Count()} of {tables.Count} table(s). At most {options.RowsPerTable} rows per table and {options.MaxRows:N0} in all are listed.";
            if (problems.Count > 0) Error = $"{problems.Count} table(s) couldn't be searched: {string.Join("; ", problems.Take(5))}";
        }
        catch (OperationCanceledException) { Status = $"Stopped. {Hits.Count} match(es) so far."; }
        catch (Exception e)
        {
            Error = e.Message;
            Status = "";
        }
        finally { IsRunning = false; }
    }

    /// <summary>Opens the row in an SQL tab.</summary>
    [RelayCommand]
    private void OpenRow()
    {
        if (Selected is not { } hit) return;
        var editor = Shell.NewQuery(Conn, hit.Sql, hit.Schema, hit.Table);
        editor.IsScratch = true;
        editor.ExecuteAllCommand.Execute(null);
    }

    [RelayCommand]
    private async Task CopyValue()
    {
        if (Selected is { } hit) await App.CopyToClipboardAsync(hit.Value);
    }
}
