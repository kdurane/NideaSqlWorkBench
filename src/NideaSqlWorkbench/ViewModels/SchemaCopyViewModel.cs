using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Transfer;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>Copy Schema: to another name on this server, or to another open connection.</summary>
public sealed partial class SchemaCopyViewModel : AdminPageViewModel
{
    private CancellationTokenSource? _cts;

    public SchemaCopyViewModel(ServerConnection connection, Shell shell, string? schema = null) : base(connection, shell, "Copy Schema")
    {
        Source = new SchemaPicker(shell, connection, schema);
        Target = new SchemaPicker(shell, connection, null);
        TargetName = schema is null ? "" : schema + "_copy";
    }

    public SchemaPicker Source { get; }
    /// <summary>Only its connection: the name is typed, and may be new.</summary>
    public SchemaPicker Target { get; }

    [ObservableProperty]
    public partial string TargetName { get; set; }

    [ObservableProperty]
    public partial bool IncludeData { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeRoutines { get; set; } = true;

    [ObservableProperty]
    public partial bool StripDefiners { get; set; } = true;

    [ObservableProperty]
    public partial bool Replace { get; set; }

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    protected override string? RunningWork => IsRunning ? "The copy" : null;
    protected override void StopWork() => _cts?.Cancel();

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private async Task Start()
    {
        if (IsRunning) return;
        Error = "";
        Status = "";
        var name = TargetName.Trim();
        if (Source is not { Connection: { } from, Schema: { Length: > 0 } schema } || Target.Connection is not { } to || name.Length == 0)
        {
            Error = "Pick the schema to copy, where to, and a name.";
            return;
        }
        // names that differ only in capitals may be one schema: ask the server which it is
        if (from == to && name.Equals(schema, to.LowerCaseNames == 0 ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
        {
            Error = "The copy needs another name (or another server).";
            return;
        }
        if (Core.Schema.SchemaCache.SystemSchemas.Contains(name))
        {
            Error = $"{name} is the server's own schema.";
            return;
        }
        IsRunning = true;
        Progress = 0;
        _cts = new CancellationTokenSource();
        OutputEntry? entry = null;
        try
        {
            var ct = _cts.Token;
            var there = await to.Meta.QueryAsync("SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = @s", ct, ("@s", name));
            if (there.Count > 0 && !Replace)
            {
                Error = $"{name} on {to.Name} already has {there.Count} table(s) or view(s). Use another name, or tick the box to replace the ones with the same names.";
                return;
            }
            if ((there.Count > 0 || to.Profile.IsProduction) && !await Shell.Dialogs.ConfirmAsync("Copy Schema",
                    $"Copy {schema} from {from.Name} to {name} on {to.Where}?" + (there.Count > 0
                        ? $"\n\n{name} already has {there.Count} table(s) or view(s). The ones with the same names as in {schema} are DROPPED with their rows and replaced; this can't be undone." : ""),
                    there.Count > 0 ? "Replace" : "Copy", string.Join("\n", there.Select(r => r[0]))))
                return;
            entry = Shell.Output.Add(to.Name, $"Copy {schema} ({from.Name}) to {name}", "Running…", OutputStatus.Running);
            var options = new SchemaCopyOptions(schema, name)
            {
                IncludeData = IncludeData, IncludeRoutines = IncludeRoutines, StripDefiners = StripDefiners, Replace = Replace,
            };
            var (source, target) = (from.Endpoint, to.Endpoint);
            var missing = await Task.Run(() => SchemaCopier.CopyAsync(source, target, options, (what, percent) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!IsRunning) return;
                Status = what;
                Progress = percent;
            }), ct), ct);
            Progress = 100;
            Status = $"Copied {schema} to {name} on {to.Name}.";
            entry.Status = missing.Count > 0 ? OutputStatus.Warning : OutputStatus.Ok;
            entry.Message = "Copied";
            if (missing.Count > 0) Error = entry.Message = $"Not in the copy, because the account can't read it: {string.Join(", ", missing)}";
        }
        catch (Exception e)
        {
            Error = e is OperationCanceledException ? $"Stopped. {name} on {to.Name} may have part of the copy." : e.Message;
            Status = "";
            if (entry is not null) { entry.Status = OutputStatus.Error; entry.Message = Error; }
        }
        finally { IsRunning = false; }
        if (entry is null) return;
        await to.Schemas.RefreshSchemaListAsync();
        SqlEditorViewModel.Navigator?.RefreshSchema(to, name);
    }
}
