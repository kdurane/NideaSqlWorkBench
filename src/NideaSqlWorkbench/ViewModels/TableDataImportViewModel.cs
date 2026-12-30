using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Controls;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Core.Transfer;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>One file column in the import: whether it goes in, where, and (new table) as what type.</summary>
public sealed partial class ImportColumnRow : ObservableObject
{
    public required int Source { get; init; }
    public required string SourceName { get; init; }
    public string Sample { get; init; } = "";
    [ObservableProperty]
    public partial bool Include { get; set; } = true;

    /// <summary>The table column (existing table: picked from its columns; new table: the name to create).</summary>
    [ObservableProperty]
    public partial string? Target { get; set; }

    [ObservableProperty]
    public partial string SqlType { get; set; } = "varchar(255)";

    [ObservableProperty]
    public partial bool IsPrimaryKey { get; set; }
}

/// <summary>
/// Table Data Import: rows from a CSV/TSV, JSON or Excel file into an existing table (columns matched by name) or a
/// new one (types guessed from the data). Preview first, then one transaction.
/// </summary>
public sealed partial class TableDataImportViewModel : AdminPageViewModel
{
    private const int PreviewRows = 200;
    private const int GuessRows = 20_000;
    private TabularReader? _reader;
    private CancellationTokenSource? _cts;
    private int _loadVersion;
    private bool _keepSheet;

    public TableDataImportViewModel(ServerConnection connection, Shell shell, string? schema, string? table)
        : base(connection, shell, "Table Data Import")
    {
        foreach (var s in connection.Schemas.SchemaNames.Where(s => !SchemaCache.SystemSchemas.Contains(s))) Schemas.Add(s);
        _initialTable = table;
        CreateNew = table is null;
        // setting Schema loads its tables (OnSchemaChanged)
        Schema = schema ?? connection.Meta.CurrentSchema ?? Schemas.FirstOrDefault() ?? "";
    }

    private readonly string? _initialTable;

    public ObservableCollection<string> Schemas { get; } = [];
    public ObservableCollection<string> Tables { get; } = [];
    /// <summary>The existing table's columns (targets to pick from).</summary>
    public ObservableCollection<string> TargetColumns { get; } = [];
    public ObservableCollection<ImportColumnRow> Columns { get; } = [];
    public ObservableCollection<string> Sheets { get; } = [];
    public static string[] DelimiterOptions { get; } = ["Detect", "Comma ,", "Semicolon ;", "Tab", "Pipe |"];
    private static readonly char[] Delimiters = ['\0', ',', ';', '\t', '|'];
    public static string[] DuplicateOptions { get; } = ["Stop with an error", "Skip rows whose key exists", "Update rows whose key exists"];

    [ObservableProperty]
    public partial string FilePath { get; set; } = "";

    [ObservableProperty]
    public partial string FormatText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsCsv { get; set; }

    [ObservableProperty]
    public partial bool IsExcel { get; set; }

    [ObservableProperty]
    public partial bool IsJson { get; set; }

    [ObservableProperty]
    public partial int DelimiterIndex { get; set; }

    [ObservableProperty]
    public partial bool HasHeader { get; set; } = true;

    [ObservableProperty]
    public partial string? Sheet { get; set; }

    [ObservableProperty]
    public partial string Schema { get; set; }

    [ObservableProperty]
    public partial bool CreateNew { get; set; }

    [ObservableProperty]
    public partial string? TargetTable { get; set; }

    [ObservableProperty]
    public partial string NewTableName { get; set; } = "";

    [ObservableProperty]
    public partial bool DropExisting { get; set; }

    [ObservableProperty]
    public partial bool DeleteExistingRows { get; set; }

    [ObservableProperty]
    public partial bool EmptyAsNull { get; set; } = true;

    [ObservableProperty]
    public partial bool Strict { get; set; } = true;

    [ObservableProperty]
    public partial int DuplicatesIndex { get; set; }

    [ObservableProperty]
    public partial IGridSource? Preview { get; set; }

    [ObservableProperty]
    public partial string CreateSql { get; set; } = "";

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial string Log { get; set; } = "";

    partial void OnFilePathChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(NewTableName) || CreateNew)
            NewTableName = SafeName(Path.GetFileNameWithoutExtension(value));
        Sheet = null;
        _ = LoadFileAsync();
    }

    partial void OnDelimiterIndexChanged(int value) => _ = LoadFileAsync();
    partial void OnEmptyAsNullChanged(bool value) => _ = LoadFileAsync();   // the guessed types depend on it
    partial void OnHasHeaderChanged(bool value) => _ = LoadFileAsync();
    partial void OnSheetChanged(string? value)
    {
        if (value is not null && !_keepSheet) _ = LoadFileAsync();
    }

    partial void OnSchemaChanged(string value) => _ = LoadTablesAsync();
    partial void OnTargetTableChanged(string? value) => _ = LoadTargetColumnsAsync();
    partial void OnCreateNewChanged(bool value)
    {
        MapColumns();
        UpdateCreateSql();
    }

    partial void OnNewTableNameChanged(string value) => UpdateCreateSql();

    private static string SafeName(string name)
    {
        var s = new string([.. name.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_')]).Trim('_');
        return s.Length > 64 ? s[..64] : s;
    }

    private async Task LoadTablesAsync()
    {
        Tables.Clear();
        if (Schema.Length == 0) return;
        var info = await Conn.Schemas.GetSchemaAsync(Schema);
        foreach (var t in info.BaseTables) Tables.Add(t.Name);
        if (_initialTable is not null && Tables.Contains(_initialTable, StringComparer.OrdinalIgnoreCase))
            TargetTable = Tables.First(t => t.Equals(_initialTable, StringComparison.OrdinalIgnoreCase));
        else if (TargetTable is not null && !Tables.Contains(TargetTable)) TargetTable = null;
    }

    private async Task LoadTargetColumnsAsync()
    {
        TargetColumns.Clear();
        if (TargetTable is null || Schema.Length == 0) { MapColumns(); return; }
        var info = await Conn.Schemas.GetSchemaAsync(Schema);
        foreach (var c in info.FindTable(TargetTable)?.Columns ?? [])
            if (string.IsNullOrEmpty(c.GenerationExpression)) TargetColumns.Add(c.Name);
        MapColumns();
    }

    /// <summary>Opens the file and fills the preview, the column list and the guessed types.</summary>
    private async Task LoadFileAsync()
    {
        if (IsRunning || _closed) return;   // the import is reading the current file
        var version = ++_loadVersion;
        var path = FilePath.Trim();
        if (!File.Exists(path))
        {
            ClearFile();
            return;
        }
        IsLoading = true;
        Status = "Reading the file…";
        try
        {
            var options = new TabularOptions { Delimiter = Delimiters[DelimiterIndex], HasHeader = HasHeader, Sheet = Sheet, EmptyAsNull = EmptyAsNull };
            var (reader, preview, guesses) = await Task.Run(() =>
            {
                var r = TabularReader.Open(path, options);
                var rows = new List<string?[]>();
                var g = r.Columns.Select(_ => new ColumnTypeGuess()).ToArray();
                var scanned = 0;
                foreach (var row in r.ReadRows())
                {
                    if (rows.Count < PreviewRows) rows.Add(row);
                    // the reader has applied the NULL rules (what goes in as NULL is null here, as in the import)
                    for (var i = 0; i < g.Length; i++)
                    {
                        var v = row[i];
                        if (v is null) g[i].Add(null);
                        else if (v.Length == 0) g[i].AddEmptyText();
                        else g[i].Add(v);
                    }
                    if (++scanned >= GuessRows) break;
                }
                return (r, rows, g);
            });
            if (version != _loadVersion) { reader.Dispose(); return; }

            _reader?.Dispose();
            _reader = reader;
            var format = TabularReader.Detect(path);
            IsCsv = format == TabularFormat.Csv;
            IsExcel = format == TabularFormat.Excel;
            IsJson = format == TabularFormat.Json;
            FormatText = format switch
            {
                TabularFormat.Csv => $"CSV, separated by {(reader.Delimiter == '\t' ? "tabs" : $"'{reader.Delimiter}'")}",
                TabularFormat.Json => "JSON",
                _ => "Excel workbook",
            };
            if (IsExcel)
            {
                var current = Sheet;
                Sheets.Clear();
                foreach (var s in reader.Sheets) Sheets.Add(s);
                _keepSheet = true;
                Sheet = current ?? Sheets.FirstOrDefault();
                _keepSheet = false;
            }

            Columns.Clear();
            for (var i = 0; i < reader.Columns.Count; i++)
            {
                var sample = preview.Select(r => r[i]).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "";
                var row = new ImportColumnRow
                {
                    Source = i,
                    SourceName = reader.Columns[i],
                    Sample = sample.Length > 60 ? sample[..60] + "…" : sample,
                    SqlType = guesses[i].SqlType,
                };
                row.PropertyChanged += (_, _) => UpdateCreateSql();
                Columns.Add(row);
            }
            Preview = new ImportPreviewSource(reader.Columns, preview);
            MapColumns();
            UpdateCreateSql();
            Status = $"{reader.Columns.Count} column(s); the preview shows the first {preview.Count:N0} row(s).";
        }
        catch (Exception e)
        {
            if (version != _loadVersion) return;
            ClearFile();
            Status = "Can't read the file: " + e.Message;
        }
        finally
        {
            if (version == _loadVersion) IsLoading = false;
        }
    }

    private void ClearFile()
    {
        _reader?.Dispose();
        _reader = null;
        Columns.Clear();
        Preview = null;
        FormatText = "";
        CreateSql = "";
    }

    /// <summary>Existing table: each file column goes to the table column of the same name (ignoring case, spaces and _).</summary>
    private void MapColumns()
    {
        static string Norm(string s) => new([.. s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
        foreach (var c in Columns)
        {
            if (CreateNew)
            {
                c.Target = SafeName(c.SourceName) is { Length: > 0 } n ? n : $"column_{c.Source + 1}";
                c.Include = true;
            }
            else
            {
                c.Target = TargetColumns.FirstOrDefault(t => Norm(t) == Norm(c.SourceName));
                c.Include = c.Target is not null;
            }
        }
    }

    private void UpdateCreateSql() =>
        CreateSql = !CreateNew || Columns.Count == 0 || NewTableName.Trim().Length == 0 ? "" : BuildCreate(SqlQuote.Qualified(Schema, NewTableName.Trim()));

    /// <summary>The new table's CREATE TABLE under a given (quoted, qualified) name.</summary>
    private string BuildCreate(string qualifiedName)
    {
        var cols = Columns.Where(c => c.Include && !string.IsNullOrWhiteSpace(c.Target)).ToList();
        var sb = new StringBuilder($"CREATE TABLE {qualifiedName} (\n");
        var lines = cols.Select(c => $"  {SqlQuote.Identifier(c.Target!.Trim())} {c.SqlType}{(c.IsPrimaryKey ? " NOT NULL" : "")}").ToList();
        var keys = cols.Where(c => c.IsPrimaryKey).Select(c => SqlQuote.Identifier(c.Target!.Trim())).ToList();
        if (keys.Count > 0) lines.Add($"  PRIMARY KEY ({string.Join(", ", keys)})");
        sb.Append(string.Join(",\n", lines)).Append("\n)");
        return sb.ToString();
    }

    [RelayCommand]
    private async Task Browse()
    {
        var path = await Shell.Dialogs.PickOpenFileAsync("Import data from",
            ("Data files", ["*.csv", "*.tsv", "*.txt", "*.json", "*.jsonl", "*.xlsx"]),
            ("CSV / text", ["*.csv", "*.tsv", "*.txt"]), ("JSON", ["*.json", "*.jsonl", "*.ndjson"]), ("Excel", ["*.xlsx", "*.xlsm"]),
            ("All files", ["*"]));
        if (path is not null) FilePath = path;
    }

    [RelayCommand]
    private void IncludeAll()
    {
        foreach (var c in Columns) c.Include = CreateNew || c.Target is not null;
    }

    [RelayCommand]
    private void IncludeNone()
    {
        foreach (var c in Columns) c.Include = false;
    }

    [RelayCommand]
    private async Task Start()
    {
        if (_reader is null)
        {
            await Shell.Dialogs.ShowInfoAsync("Table Data Import", "Choose a file to import first.");
            return;
        }
        var table = CreateNew ? NewTableName.Trim() : TargetTable;
        if (string.IsNullOrEmpty(table) || Schema.Length == 0)
        {
            await Shell.Dialogs.ShowInfoAsync("Table Data Import", CreateNew ? "Give the new table a name." : "Choose the table to import into.");
            return;
        }
        var mapped = Columns.Where(c => c.Include && !string.IsNullOrWhiteSpace(c.Target)).ToList();
        if (mapped.Count == 0)
        {
            await Shell.Dialogs.ShowInfoAsync("Table Data Import", "Tick at least one column to import.");
            return;
        }
        var dup = mapped.GroupBy(c => c.Target!.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null)
        {
            await Shell.Dialogs.ShowInfoAsync("Table Data Import", $"Two file columns go into {dup.Key}: untick one or pick another column.");
            return;
        }
        if (CreateNew && Tables.Contains(table, StringComparer.OrdinalIgnoreCase) && !DropExisting)
        {
            await Shell.Dialogs.ShowInfoAsync("Table Data Import", $"{Schema}.{table} already exists. Import into it as an existing table, or tick \"Replace it\".");
            return;
        }
        if (CreateNew && DropExisting && Tables.Contains(table, StringComparer.OrdinalIgnoreCase) &&
            !await Shell.Dialogs.ConfirmAsync("Table Data Import", $"Drop {Schema}.{table} on {Conn.Where} and create it again from the file?", "Drop and Import"))
            return;
        if (!CreateNew && DeleteExistingRows &&
            !await Shell.Dialogs.ConfirmAsync("Table Data Import", $"Delete every row of {Schema}.{table} on {Conn.Where} before importing? (If the import fails, they stay.)", "Delete and Import"))
            return;

        var options = new TableImportOptions
        {
            Schema = Schema,
            Table = table,
            CreateTable = CreateNew ? BuildCreate : null,
            DropExisting = CreateNew && DropExisting,
            DeleteExistingRows = !CreateNew && DeleteExistingRows,
            Columns = [.. mapped.Select(c => new ImportMapping(c.Source, c.Target!.Trim()))],
            Strict = Strict,
            Duplicates = (DuplicateHandling)DuplicatesIndex,
        };
        _cts = new CancellationTokenSource();
        IsRunning = true;
        Progress = 0;
        Log = "";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var entry = Shell.Output.Add(Conn.Name, $"Import {Path.GetFileName(FilePath)} into {Schema}.{table}", "Running…", OutputStatus.Running);
        var progress = new Progress<TableImportProgress>(p =>
        {
            Progress = 100 * p.Fraction;
            Status = $"{p.Rows:N0} rows";
        });
        var reader = _reader;
        try
        {
            var rows = await Task.Run(() => new TableDataImporter(Conn.Endpoint).ImportAsync(reader, options, progress, _cts.Token));
            Progress = 100;
            Status = $"Imported {rows:N0} row(s) into {Schema}.{table} in {ValueFormatter.FormatDuration(sw.Elapsed)}";
            entry.Status = OutputStatus.Ok;
            entry.Message = Status;
            if (CreateNew)
            {
                // the new table is now an existing one: further imports go into it
                SqlEditorViewModel.Navigator?.RefreshSchema(Conn, Schema);
                Conn.Schemas.Invalidate(Schema);
                CreateNew = false;
                await LoadTablesAsync();
                TargetTable = Tables.FirstOrDefault(t => t.Equals(table, StringComparison.OrdinalIgnoreCase));
            }
        }
        catch (OperationCanceledException)
        {
            Status = "Cancelled: nothing was imported";
            entry.Status = OutputStatus.Warning;
            entry.Message = Status;
        }
        catch (Exception e)
        {
            Status = "Failed: nothing was imported";
            Log = e.Message;
            entry.Status = OutputStatus.Error;
            entry.Message = e.Message;
        }
        finally
        {
            entry.Duration = ValueFormatter.FormatDuration(sw.Elapsed);
            IsRunning = false;
            if (_closed) { _reader?.Dispose(); _reader = null; }
            SqlEditorViewModel.Navigator?.RefreshSchema(Conn, Schema);
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    protected override string? RunningWork => IsRunning ? "The import (stopping it imports nothing)" : null;
    protected override void StopWork() => _cts?.Cancel();

    public override void Closed()
    {
        _closed = true;
        _cts?.Cancel();
        if (IsRunning) return;   // the import's finally disposes it once it has stopped reading
        _reader?.Dispose();
        _reader = null;
    }

    private bool _closed;
}

/// <summary>The first rows of the file, for the preview grid.</summary>
internal sealed class ImportPreviewSource(IReadOnlyList<string> columns, List<string?[]> rows) : IGridSource
{
    public int RowCount => rows.Count;
    public int ColumnCount => columns.Count;
    public string ColumnHeader(int column) => columns[column];
    public string ColumnDetail(int column) => "from the file";
    public bool IsRightAligned(int column) => false;
    public object? GetValue(int row, int column) => rows[row][column];
    public string FormatValue(object? value) => value as string ?? "NULL";
    public GridRowState GetRowState(int row) => GridRowState.Normal;
    public bool IsCellModified(int row, int column) => false;
    public bool CanEdit => false;
    public bool TrySetValue(int row, int column, string? text) => false;
    public void Sort(IReadOnlyList<GridSort> by) { }
#pragma warning disable CS0067   // never changes
    public event Action? Changed;
#pragma warning restore CS0067
}
