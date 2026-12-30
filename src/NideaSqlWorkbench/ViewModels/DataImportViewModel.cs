using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Transfer;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>Data Import/Restore: load a dump file (or a dump folder's files) into the server.</summary>
public sealed partial class DataImportViewModel : AdminPageViewModel
{
    private CancellationTokenSource? _cts;

    public DataImportViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Data Import")
    {
        foreach (var s in connection.Schemas.SchemaNames) Schemas.Add(s);
    }

    public ObservableCollection<string> Schemas { get; } = [];
    public ObservableCollection<string> Files { get; } = [];

    [ObservableProperty]
    public partial bool FromFolder { get; set; }

    [ObservableProperty]
    public partial string Path { get; set; } = "";

    [ObservableProperty]
    public partial string TargetSchema { get; set; } = "";

    [ObservableProperty]
    public partial bool ForceTargetSchema { get; set; }

    [ObservableProperty]
    public partial bool ContinueOnError { get; set; }

    /// <summary>The files' character set, for dumps that don't say (most start with SET NAMES).</summary>
    public static string[] Charsets { get; } =
        ["As the file says (else utf8mb4)", "latin1 (Western European)", "latin2 (Central European)", "cp1250 (Central European)", "cp1251 (Cyrillic)", "koi8r (Cyrillic)",
         "greek", "hebrew", "latin5 (Turkish)", "latin7 (Baltic)", "cp850 (DOS)", "ujis (Japanese EUC)", "euckr (Korean EUC)", "binary (bytes as they are)"];

    [ObservableProperty]
    public partial int CharsetIndex { get; set; }

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial string Log { get; set; } = "";

    partial void OnPathChanged(string value) => ListFiles();
    partial void OnFromFolderChanged(bool value) => ListFiles();

    private void ListFiles()
    {
        Files.Clear();
        if (FromFolder && Directory.Exists(Path))
        {
            // a folder dump: tables first, then routines/views files
            foreach (var f in Directory.GetFiles(Path, "*.sql*").Where(f => f.EndsWith(".sql") || f.EndsWith(".sql.gz"))
                         .OrderBy(f => System.IO.Path.GetFileName(f).Replace(".gz", "").EndsWith("_routines.sql", StringComparison.OrdinalIgnoreCase)).ThenBy(f => f))
                Files.Add(f);
        }
        else if (!FromFolder && File.Exists(Path)) Files.Add(Path);
    }

    [RelayCommand]
    private async Task Browse()
    {
        var path = FromFolder
            ? await Shell.Dialogs.PickFolderAsync("Dump folder")
            : await Shell.Dialogs.PickOpenFileAsync("Dump file", ("SQL dumps", ["*.sql", "*.sql.gz", "*.gz"]), ("All files", ["*"]));
        if (path is not null) Path = path;
    }

    [RelayCommand]
    private async Task NewSchema()
    {
        var name = await Shell.Dialogs.PromptAsync("New schema", "Name of the schema to import into:");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (!Schemas.Contains(name)) Schemas.Add(name.Trim());
        TargetSchema = name.Trim();
    }

    [RelayCommand]
    private async Task Start()
    {
        if (Files.Count == 0)
        {
            await Shell.Dialogs.ShowInfoAsync("Data Import", "Choose a dump file or folder first.");
            return;
        }
        var into = TargetSchema.Length > 0 ? ForceTargetSchema ? $"schema {TargetSchema}" : $"schema {TargetSchema}, and any others the dump names" : "the schemas the dump names";
        if (!await Shell.Dialogs.ConfirmAsync("Data Import",
                $"Load {(Files.Count == 1 ? System.IO.Path.GetFileName(Files[0]) : $"{Files.Count} files")} into {into}, on {Conn.Where}?\n\nTables that the dump also has are usually dropped and created again.", "Start Import"))
            return;
        _cts = new CancellationTokenSource();
        IsRunning = true;
        Progress = 0;
        Log = "";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var entry = Shell.Output.Add(Conn.Name, $"Import {Path}", "Running…", OutputStatus.Running);
        var progress = new Progress<RestoreProgress>(p =>
        {
            Progress = p.TotalBytes > 0 ? 100.0 * p.BytesRead / p.TotalBytes : 0;
            Status = $"{System.IO.Path.GetFileName(p.File)} · {ValueFormatter.FormatSize(p.BytesRead)} of {ValueFormatter.FormatSize(p.TotalBytes)} · {p.Statements:N0} statements" +
                     (p.Errors > 0 ? $" · {p.Errors} error(s)" : "");
        });
        try
        {
            var restorer = new DumpRestorer(Conn.Endpoint);
            var options = new RestoreOptions
            {
                Files = [.. Files],
                TargetSchema = TargetSchema.Length > 0 ? TargetSchema : null,
                ForceTargetSchema = ForceTargetSchema && TargetSchema.Length > 0,
                ContinueOnError = ContinueOnError,
                FileCharset = CharsetIndex == 0 ? null : Charsets[CharsetIndex].Split(' ')[0],
            };
            var result = await Task.Run(() => restorer.RestoreAsync(options, progress,
                line => Avalonia.Threading.Dispatcher.UIThread.Post(() => Log += line + "\n"), _cts.Token));
            Progress = 100;
            Status = $"Import finished in {ValueFormatter.FormatDuration(sw.Elapsed)}: {result.Statements:N0} statements" + (result.Errors > 0 ? $", {result.Errors} error(s)" : "");
            entry.Status = result.Errors > 0 ? OutputStatus.Warning : OutputStatus.Ok;
            entry.Message = Status;
        }
        catch (OperationCanceledException)
        {
            Status = "Cancelled";
            entry.Status = OutputStatus.Warning;
            entry.Message = "Cancelled";
        }
        catch (Exception e)
        {
            Status = "Failed: " + e.Message;
            Log += e.Message + "\n";
            entry.Status = OutputStatus.Error;
            entry.Message = e.Message;
        }
        finally
        {
            entry.Duration = ValueFormatter.FormatDuration(sw.Elapsed);
            IsRunning = false;
            Conn.Schemas.InvalidateAll();
            await Conn.Schemas.RefreshSchemaListAsync();
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    protected override string? RunningWork => IsRunning ? "The restore (what it has loaded so far stays, the rest is missing)" : null;
    protected override void StopWork() => _cts?.Cancel();
    public override void Closed() => _cts?.Cancel();
}
