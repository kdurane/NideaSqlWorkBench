using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>The Table Inspector: a table's details, columns, indexes, foreign keys, triggers and CREATE statement.</summary>
public sealed partial class TableInspectorViewModel : WorkbenchDocument
{
    private readonly ServerConnection _connection;
    private readonly Shell _shell;

    public TableInspectorViewModel(ServerConnection connection, Shell shell, string schema, string table)
    {
        _connection = connection;
        _shell = shell;
        Schema = schema;
        Table = table;
        Title = $"{table} (inspector)";
        CanClose = true;
        _ = LoadAsync();
    }

    public override ServerConnection Connection => _connection;
    public string Schema { get; }
    public string Table { get; }
    public ObservableCollection<InfoLine> Info { get; } = [];
    public ObservableCollection<ColumnInfo> Columns { get; } = [];
    public ObservableCollection<IndexInfo> Indexes { get; } = [];
    public ObservableCollection<ForeignKeyInfo> ForeignKeys { get; } = [];
    public ObservableCollection<TriggerInfo> Triggers { get; } = [];
    [ObservableProperty]
    public partial string CreateStatement { get; set; } = "";

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    [RelayCommand]
    private async Task LoadAsync()
    {
        Info.Clear(); Columns.Clear(); Indexes.Clear(); ForeignKeys.Clear(); Triggers.Clear();
        try
        {
            _connection.Schemas.Invalidate(Schema);
            var s = await _connection.Schemas.GetSchemaAsync(Schema);
            if (s.FindTable(Table) is not { } t) { Error = "Table not found."; return; }
            Info.Add(new("Schema", Schema));
            Info.Add(new("Name", t.Name));
            Info.Add(new("Type", t.Kind.ToString()));
            if (t.Engine.Length > 0) Info.Add(new("Engine", t.Engine));
            if (t.RowFormat.Length > 0) Info.Add(new("Row format", t.RowFormat));
            if (t.Collation.Length > 0) Info.Add(new("Collation", t.Collation));
            if (t.Rows is { } r) Info.Add(new("Rows (approx.)", r.ToString("N0")));
            if (t.DataLength is { } d) Info.Add(new("Data length", ValueFormatter.FormatSize(d)));
            if (t.IndexLength is { } i) Info.Add(new("Index length", ValueFormatter.FormatSize(i)));
            if (t.AutoIncrement is { } a) Info.Add(new("Next auto increment", a.ToString()));
            if (t.Created is { } c) Info.Add(new("Created", c.ToString("yyyy-MM-dd HH:mm:ss")));
            if (t.Updated is { } u) Info.Add(new("Updated", u.ToString("yyyy-MM-dd HH:mm:ss")));
            if (t.Comment.Length > 0) Info.Add(new("Comment", t.Comment));
            foreach (var col in t.Columns) Columns.Add(col);
            if (t.Kind == TableKind.Table)
            {
                foreach (var ix in await _connection.Schemas.GetIndexesAsync(Schema, Table)) Indexes.Add(ix);
                foreach (var fk in await _connection.Schemas.GetForeignKeysAsync(Schema, Table)) ForeignKeys.Add(fk);
            }
            foreach (var tr in s.Triggers.Where(x => x.Table.Equals(Table, StringComparison.OrdinalIgnoreCase))) Triggers.Add(tr);
            CreateStatement = await _connection.Schemas.GetCreateStatementAsync(Schema, Table, t.Kind == TableKind.View ? "VIEW" : "TABLE");
        }
        catch (Exception e) { Error = e.Message; }
    }

    [RelayCommand]
    private async Task Analyze() => await Maintenance("ANALYZE TABLE");

    [RelayCommand]
    private async Task Optimize() => await Maintenance("OPTIMIZE TABLE");

    [RelayCommand]
    private async Task Check() => await Maintenance("CHECK TABLE");

    private async Task Maintenance(string verb)
    {
        var sql = $"{verb} {SqlQuote.Qualified(Schema, Table)}";
        await _shell.EditorFor(_connection).RunTextAsync(sql);
    }
}
