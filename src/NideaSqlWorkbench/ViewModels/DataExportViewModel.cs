using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Core.Transfer;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

public sealed partial class ExportObject : ObservableObject
{
    public required string Name { get; init; }
    public bool IsView { get; init; }
    public string Kind => IsView ? "view" : "table";
    [ObservableProperty] private bool _isChecked = true;
}

public sealed partial class ExportSchema : ObservableObject
{
    public required string Name { get; init; }
    [ObservableProperty] private bool _isChecked;
    public ObservableCollection<ExportObject> Objects { get; } = [];
    public bool Loaded { get; set; }

    partial void OnIsCheckedChanged(bool value)
    {
        foreach (var o in Objects) o.IsChecked = value;
    }
}

/// <summary>Data Export: choose schemas and tables, what to include, and write a dump (one file or a folder of files).</summary>
public sealed partial class DataExportViewModel : AdminPageViewModel
{
    private CancellationTokenSource? _cts;

    public DataExportViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Data Export")
    {
        foreach (var s in connection.Schemas.SchemaNames.Where(s => !SchemaCache.SystemSchemas.Contains(s)))
            Schemas.Add(new ExportSchema { Name = s });
        OutputPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "dumps",
            $"Dump{DateTime.Now:yyyyMMdd}.sql");
    }

    public ObservableCollection<ExportSchema> Schemas { get; } = [];
    public static string[] ContentOptions { get; } = ["Dump Structure and Data", "Dump Structure Only", "Dump Data Only"];

    [ObservableProperty] private ExportSchema? _selectedSchema;
    [ObservableProperty] private int _contentIndex;
    [ObservableProperty] private bool _separateFiles;
    [ObservableProperty] private string _outputPath;
    [ObservableProperty] private bool _includeRoutines = true;
    [ObservableProperty] private bool _includeEvents = true;
    [ObservableProperty] private bool _includeTriggers = true;
    [ObservableProperty] private bool _includeCreateSchema = true;
    [ObservableProperty] private bool _addDrop = true;
    [ObservableProperty] private bool _singleTransaction = true;
    [ObservableProperty] private bool _compress;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _log = "";

    partial void OnSelectedSchemaChanged(ExportSchema? value)
    {
        if (value is { Loaded: false }) _ = LoadObjectsAsync(value);
    }

    partial void OnSeparateFilesChanged(bool value)
    {
        OutputPath = value ? Path.ChangeExtension(OutputPath, null) : OutputPath.EndsWith(".sql") ? OutputPath : OutputPath + ".sql";
    }

    private async Task LoadObjectsAsync(ExportSchema s)
    {
        s.Loaded = true;
        var info = await Conn.Schemas.GetSchemaAsync(s.Name);
        foreach (var t in info.Tables.Where(t => t.Kind != TableKind.SystemView))
            s.Objects.Add(new ExportObject { Name = t.Name, IsView = t.Kind == TableKind.View, IsChecked = s.IsChecked });
    }

    /// <summary>Ticks just this schema (from the navigator's "Dump schema").</summary>
    public void SelectOnly(string schema)
    {
        foreach (var s in Schemas) s.IsChecked = s.Name.Equals(schema, StringComparison.OrdinalIgnoreCase);
        SelectedSchema = Schemas.FirstOrDefault(s => s.IsChecked);
        OutputPath = Path.Combine(Path.GetDirectoryName(OutputPath) ?? "", $"{schema}_{DateTime.Now:yyyyMMdd}" + (SeparateFiles ? "" : ".sql"));
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var s in Schemas) s.IsChecked = true;
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var s in Schemas) s.IsChecked = false;
    }

    [RelayCommand]
    private async Task Browse()
    {
        var path = SeparateFiles
            ? await Shell.Dialogs.PickFolderAsync("Export to folder")
            : await Shell.Dialogs.PickSaveFileAsync("Export to file", Path.GetFileName(OutputPath), ("SQL", ["*.sql"]), ("Compressed SQL", ["*.sql.gz"]));
        if (path is not null) OutputPath = path;
    }

    [RelayCommand]
    private async Task Start()
    {
        var objects = new Dictionary<string, List<string>>();
        foreach (var s in Schemas)
        {
            if (s.Loaded)
            {
                var picked = s.Objects.Where(o => o.IsChecked).Select(o => o.Name).ToList();
                if (picked.Count == 0) continue;
                objects[s.Name] = picked.Count == s.Objects.Count ? [] : picked;
            }
            else if (s.IsChecked) objects[s.Name] = [];
        }
        if (objects.Count == 0)
        {
            await Shell.Dialogs.ShowInfoAsync("Data Export", "Tick at least one schema or table to export.");
            return;
        }
        if (!SeparateFiles && File.Exists(OutputPath) &&
            !await Shell.Dialogs.ConfirmAsync("Data Export", $"{OutputPath} already exists. Replace it?", "Replace"))
            return;

        var options = new DumpOptions
        {
            Objects = objects,
            Content = (DumpContent)ContentIndex,
            IncludeRoutines = IncludeRoutines,
            IncludeEvents = IncludeEvents,
            IncludeTriggers = IncludeTriggers,
            IncludeCreateSchema = IncludeCreateSchema,
            AddDropStatements = AddDrop,
            SingleTransaction = SingleTransaction,
            Compress = Compress || OutputPath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase),
            OutputPath = OutputPath,
            SeparateFiles = SeparateFiles,
        };
        _cts = new CancellationTokenSource();
        IsRunning = true;
        Progress = 0;
        Log = "";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var entry = Shell.Output.Add(Conn.Name, $"Export to {OutputPath}", "Running…", OutputStatus.Running);
        var progress = new Progress<DumpProgress>(p =>
        {
            Progress = p.TotalRowsEstimate > 0 ? Math.Min(100, 100.0 * p.Rows / p.TotalRowsEstimate) : 100.0 * p.ObjectIndex / Math.Max(1, p.ObjectCount);
            Status = $"{p.Schema}.{p.Object} ({p.ObjectIndex}/{p.ObjectCount}) · {p.Rows:N0} rows · {ValueFormatter.FormatSize(p.Bytes)}";
        });
        try
        {
            var writer = new DumpWriter(Conn.Profile, Conn.Password);
            await Task.Run(() => writer.WriteAsync(options, progress, _cts.Token));
            Progress = 100;
            Status = $"Export finished in {ValueFormatter.FormatDuration(sw.Elapsed)}";
            entry.Status = OutputStatus.Ok;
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
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();
}
