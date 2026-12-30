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
    [ObservableProperty]
    public partial bool IsChecked { get; set; } = true;

    /// <summary>Dump this table's rows (off: structure only, e.g. for big log tables).</summary>
    [ObservableProperty]
    public partial bool IncludeData { get; set; } = true;
}

public sealed partial class ExportSchema : ObservableObject
{
    public required string Name { get; init; }
    [ObservableProperty]
    public partial bool IsChecked { get; set; }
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
        OutputPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify), "dumps",
            $"Dump{DateTime.Now:yyyyMMdd}.sql");
    }

    public ObservableCollection<ExportSchema> Schemas { get; } = [];

    [ObservableProperty]
    public partial ExportSchema? SelectedSchema { get; set; }

    [ObservableProperty]
    public partial bool IncludeStructure { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeData { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeViews { get; set; } = true;

    [ObservableProperty]
    public partial bool StripDefiners { get; set; }

    [ObservableProperty]
    public partial bool AddLocks { get; set; } = true;

    [ObservableProperty]
    public partial bool SeparateFiles { get; set; }

    [ObservableProperty]
    public partial string OutputPath { get; set; }

    [ObservableProperty]
    public partial bool IncludeRoutines { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeEvents { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeTriggers { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeCreateSchema { get; set; } = true;

    [ObservableProperty]
    public partial bool AddDrop { get; set; } = true;

    [ObservableProperty]
    public partial bool SingleTransaction { get; set; } = true;

    [ObservableProperty]
    public partial bool Compress { get; set; }

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial string Log { get; set; } = "";

    partial void OnSelectedSchemaChanged(ExportSchema? value)
    {
        if (value is { Loaded: false }) _ = LoadObjectsAsync(value);
    }

    partial void OnSeparateFilesChanged(bool value) => OutputPath = FixExtension(OutputPath);

    partial void OnCompressChanged(bool value) => OutputPath = FixExtension(OutputPath);

    /// <summary>A file gets .sql (.sql.gz when compressed); a folder no extension.</summary>
    private string FixExtension(string path)
    {
        var bare = path;
        foreach (var ext in new[] { ".gz", ".sql" })
            if (bare.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) bare = bare[..^ext.Length];
        return SeparateFiles ? bare : bare + (Compress ? ".sql.gz" : ".sql");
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
        OutputPath = FixExtension(Path.Combine(Path.GetDirectoryName(OutputPath) ?? "", $"{schema}_{DateTime.Now:yyyyMMdd}"));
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
        if (path is null) return;
        OutputPath = path;
        if (!SeparateFiles) Compress = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private async Task Start()
    {
        var objects = new Dictionary<string, List<string>>();
        var skipData = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in Schemas)
        {
            if (s.Loaded)
            {
                var picked = s.Objects.Where(o => o.IsChecked).ToList();
                // a schema with no tables still has its CREATE, routines and events
                if (picked.Count == 0 && !(s.IsChecked && s.Objects.Count == 0)) continue;
                objects[s.Name] = picked.Count == s.Objects.Count ? [] : [.. picked.Select(o => o.Name)];
                foreach (var o in picked.Where(o => !o.IsView && !o.IncludeData)) skipData.Add(DumpOptions.Key(s.Name, o.Name));
            }
            else if (s.IsChecked) objects[s.Name] = [];
        }
        if (objects.Count == 0)
        {
            await Shell.Dialogs.ShowInfoAsync("Data Export", "Tick at least one schema or table to export.");
            return;
        }
        if (!IncludeStructure && !IncludeData)
        {
            await Shell.Dialogs.ShowInfoAsync("Data Export", "Tick table structure, table data, or both.");
            return;
        }
        if (!SeparateFiles && OutputPath.Trim().EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) Compress = true;   // typed a .gz name
        OutputPath = FixExtension(OutputPath.Trim());
        if (!SeparateFiles && File.Exists(OutputPath) &&
            !await Shell.Dialogs.ConfirmAsync("Data Export", $"{OutputPath} already exists. Replace it?", "Replace"))
            return;
        if (SeparateFiles && Directory.Exists(OutputPath) && Directory.EnumerateFileSystemEntries(OutputPath).Any() &&
            !await Shell.Dialogs.ConfirmAsync("Data Export", $"{OutputPath} isn't empty. Files of the same name will be replaced.", "Export"))
            return;

        var options = new DumpOptions
        {
            Objects = objects,
            IncludeStructure = IncludeStructure,
            IncludeData = IncludeData,
            SkipDataFor = skipData,
            IncludeViews = IncludeViews,
            StripDefiners = StripDefiners,
            AddLocks = AddLocks,
            IncludeRoutines = IncludeRoutines,
            IncludeEvents = IncludeEvents,
            IncludeTriggers = IncludeTriggers,
            IncludeCreateSchema = IncludeCreateSchema,
            AddDropStatements = AddDrop,
            SingleTransaction = SingleTransaction,
            Compress = Compress,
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
            var writer = new DumpWriter(Conn.Endpoint);
            var missing = await Task.Run(() => writer.WriteAsync(options, progress, _cts.Token));
            Progress = 100;
            Status = $"Export finished in {ValueFormatter.FormatDuration(sw.Elapsed)}";
            if (missing.Count > 0)
            {
                Status += ", but parts are or may be MISSING: see below";
                Log = "Not in this export:\n" + string.Join("\n", missing) + "\n";
            }
            entry.Status = missing.Count > 0 ? OutputStatus.Warning : OutputStatus.Ok;
            entry.Message = Status;
        }
        catch (OperationCanceledException)
        {
            Status = "Cancelled: nothing was exported";
            entry.Status = OutputStatus.Warning;
            entry.Message = Status;
        }
        catch (Exception e)
        {
            Status = "Failed: " + e.Message;
            Log += e.Message + "\nNothing was exported; files from an earlier export are as they were.\n";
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

    protected override string? RunningWork => IsRunning ? "The export" : null;
    protected override void StopWork() => _cts?.Cancel();
    public override void Closed() => _cts?.Cancel();
}
