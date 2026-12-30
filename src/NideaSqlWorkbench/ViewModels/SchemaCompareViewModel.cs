using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>A difference in the list, ticked to go in the script.</summary>
public sealed partial class DifferenceRow(SchemaDifference difference) : ObservableObject
{
    public SchemaDifference Difference { get; } = difference;
    public string Type => Difference.Type.ToLowerInvariant();
    public string Name => Difference.Name;
    public string What => Difference.Kind switch
    {
        DifferenceKind.OnlyInSource => "Only in the source: create it",
        DifferenceKind.OnlyInTarget => "Only in the target: drop it",
        _ => "Different: change it",
    };
    public string Note => (Difference.LosesData ? "LOSES DATA. " : "") + Difference.Note;
    public bool LosesData => Difference.LosesData;
    public bool CanScript => Difference.Sql.Count > 0;

    /// <summary>Ticked to start with, unless running it takes something away from the target.</summary>
    [ObservableProperty]
    public partial bool Picked { get; set; } = difference is { LosesData: false, Kind: not DifferenceKind.OnlyInTarget, Sql.Count: > 0 };
}

/// <summary>
/// Compare Schemas: what differs between two schemas (here or on another open connection), and a script that makes the
/// target like the source. The script opens in an SQL tab: nothing is changed from here.
/// </summary>
public sealed partial class SchemaCompareViewModel : AdminPageViewModel
{
    private CancellationTokenSource? _cts;
    private (ServerConnection Connection, string Schema, string About)? _compared;

    public SchemaCompareViewModel(ServerConnection connection, Shell shell, string? schema = null) : base(connection, shell, "Compare Schemas")
    {
        Source = new SchemaPicker(shell, connection, schema);
        Target = new SchemaPicker(shell, connection, null);
    }

    public SchemaPicker Source { get; }
    public SchemaPicker Target { get; }
    public ObservableCollection<DifferenceRow> Differences { get; } = [];

    [ObservableProperty]
    public partial DifferenceRow? Selected { get; set; }

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    protected override string? RunningWork => IsRunning ? "The comparison" : null;
    protected override void StopWork() => _cts?.Cancel();

    [RelayCommand]
    private void Swap() => (Source.Connection, Source.Schema, Target.Connection, Target.Schema) = (Target.Connection, Target.Schema, Source.Connection, Source.Schema);

    [RelayCommand]
    private void Stop() => _cts?.Cancel();

    [RelayCommand]
    private async Task Compare()
    {
        if (IsRunning) return;
        Error = "";
        if (Source is not { Connection: { } from, Schema: { Length: > 0 } fromSchema } || Target is not { Connection: { } to, Schema: { Length: > 0 } toSchema })
        {
            Error = "Pick a source and a target schema.";
            return;
        }
        if (from == to && fromSchema == toSchema)
        {
            Error = "The source and the target are the same schema.";
            return;
        }
        IsRunning = true;
        Differences.Clear();
        _compared = null;
        _cts = new CancellationTokenSource();
        try
        {
            var ct = _cts.Token;
            void Say(string what) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (IsRunning) Status = what; });
            // connections of their own: the navigator and completion go on using the others
            async Task<SchemaSnapshot> Load(ServerConnection c, string schema)
            {
                await using var session = c.NewDetachedSession();
                await session.OpenAsync(ct);
                return await SchemaSnapshot.LoadAsync(new SchemaCache(session), schema, s => Say($"Reading {c.Name}: {s}"), ct);
            }
            var source = await Task.Run(() => Load(from, fromSchema), ct);
            var target = await Task.Run(() => Load(to, toSchema), ct);
            foreach (var d in await Task.Run(() => SchemaComparer.Compare(source, target, to.IsMariaDb), ct)) Differences.Add(new DifferenceRow(d));
            _compared = (to, toSchema, $"Makes {toSchema} on {to.Name} like {fromSchema} on {from.Name}");
            Status = Differences.Count == 0 ? "No differences." : $"{Differences.Count} difference(s). Anything that would take something away isn't ticked.";
            var unread = source.Unreadable.Concat(target.Unreadable).ToList();
            if (unread.Count > 0) Error = $"Not compared, because an account can't read it: {string.Join(", ", unread.Take(10))}{(unread.Count > 10 ? $" and {unread.Count - 10} more" : "")}";
        }
        catch (OperationCanceledException) { Status = "Stopped."; }
        catch (Exception e)
        {
            Error = e.Message;
            Status = "";
        }
        finally { IsRunning = false; }
    }

    [RelayCommand]
    private async Task OpenScript()
    {
        if (_compared is not var (conn, schema, about)) return;
        var picked = Differences.Where(d => d.Picked && d.CanScript).Select(d => d.Difference).ToList();
        if (picked.Count == 0)
        {
            await Shell.Dialogs.ShowInfoAsync("Compare Schemas", "Tick the differences to put in the script first.");
            return;
        }
        if (!Shell.Connections.Open.Contains(conn))
        {
            await Shell.Dialogs.ShowInfoAsync("Compare Schemas", $"{conn.Name} isn't connected any more.");
            return;
        }
        Shell.NewQuery(conn, SchemaComparer.Script(picked, schema, about), schema, $"Update {schema}");
    }
}
