using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>A column row in the table editor (the grid's check boxes: PK, NN, UQ, UN, AI...).</summary>
public sealed partial class ColumnRow : ObservableObject
{
    public string? OriginalName { get; init; }
    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Type { get; set; } = "int(11)";

    [ObservableProperty]
    public partial bool PrimaryKey { get; set; }

    [ObservableProperty]
    public partial bool NotNull { get; set; }

    [ObservableProperty]
    public partial bool Unique { get; set; }

    [ObservableProperty]
    public partial bool Unsigned { get; set; }

    [ObservableProperty]
    public partial bool AutoIncrement { get; set; }

    [ObservableProperty]
    public partial string Default { get; set; } = "";

    [ObservableProperty]
    public partial string OnUpdate { get; set; } = "";

    [ObservableProperty]
    public partial string Comment { get; set; } = "";

    [ObservableProperty]
    public partial string Generated { get; set; } = "";

    [ObservableProperty]
    public partial bool Stored { get; set; }

    // kept from the server's definition, not shown in the grid (a MODIFY must repeat them)
    public string Charset { get; init; } = "";
    public string Collation { get; init; } = "";
    public bool Invisible { get; init; }
    public string Check { get; init; } = "";

    public ColumnDef ToDef() => new()
    {
        Name = Name.Trim(),
        OriginalName = OriginalName,
        Type = WithUnsigned(Type, Unsigned),
        Nullable = !NotNull && !PrimaryKey,
        Default = Default.Trim().Length == 0 ? null : Default.Trim(),
        AutoIncrement = AutoIncrement,
        OnUpdate = OnUpdate.Trim(),
        Comment = Comment,
        GeneratedExpression = Generated.Trim(),
        GeneratedStored = Stored,
        Charset = Charset,
        Collation = Collation,
        Invisible = Invisible,
        Check = Check,
    };

    /// <summary>The type with "unsigned" where the server writes it: after the length, before zerofill.</summary>
    public static string WithUnsigned(string type, bool unsigned)
    {
        var words = type.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count == 0) return "";
        if (words[0].StartsWith("enum", StringComparison.OrdinalIgnoreCase) || words[0].StartsWith("set", StringComparison.OrdinalIgnoreCase))
            return type.Trim();   // values may contain spaces; never unsigned
        words.RemoveAll(w => w.Equals("unsigned", StringComparison.OrdinalIgnoreCase));
        if (unsigned) words.Insert(1, "unsigned");
        return string.Join(' ', words);
    }

    public static ColumnRow From(ColumnDef c, IEnumerable<IndexDef> indexes) => new()
    {
        OriginalName = c.OriginalName,
        Name = c.Name,
        Type = WithUnsigned(c.Type, false),
        Unsigned = WithUnsigned(c.Type, false) != c.Type.Trim(),
        NotNull = !c.Nullable,
        PrimaryKey = indexes.Any(i => i.Kind == IndexKind.Primary && i.Columns.Contains(c.Name, StringComparer.OrdinalIgnoreCase)),
        Unique = indexes.Any(i => i.Kind == IndexKind.Unique && i.Columns.Count == 1 && i.Columns[0].Equals(c.Name, StringComparison.OrdinalIgnoreCase)),
        AutoIncrement = c.AutoIncrement,
        Default = c.Default ?? "",
        OnUpdate = c.OnUpdate,
        Comment = c.Comment,
        Generated = c.GeneratedExpression,
        Stored = c.GeneratedStored,
        Charset = c.Charset,
        Collation = c.Collation,
        Invisible = c.Invisible,
        Check = c.Check,
    };
}

public sealed partial class IndexRow : ObservableObject
{
    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial IndexKind Kind { get; set; } = IndexKind.Index;

    [ObservableProperty]
    public partial string Columns { get; set; } = "";

    [ObservableProperty]
    public partial string Comment { get; set; } = "";

    public IndexDef ToDef() => new()
    {
        Name = Kind == IndexKind.Primary ? "PRIMARY" : Name.Trim(),
        Kind = Kind,
        Columns = Columns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        Comment = Comment,
    };
}

public sealed partial class ForeignKeyRow : ObservableObject
{
    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Columns { get; set; } = "";

    [ObservableProperty]
    public partial string RefTable { get; set; } = "";

    [ObservableProperty]
    public partial string RefColumns { get; set; } = "";

    [ObservableProperty]
    public partial string OnUpdate { get; set; } = "RESTRICT";

    [ObservableProperty]
    public partial string OnDelete { get; set; } = "RESTRICT";
    public string RefSchema { get; set; } = "";

    public ForeignKeyDef ToDef(string schema)
    {
        var table = RefTable.Trim();
        var refSchema = RefSchema.Length > 0 ? RefSchema : schema;
        var dot = table.IndexOf('.');
        if (dot > 0) { refSchema = table[..dot]; table = table[(dot + 1)..]; }
        return new ForeignKeyDef
        {
            Name = Name.Trim(),
            Columns = Split(Columns),
            RefSchema = refSchema,
            RefTable = table,
            RefColumns = Split(RefColumns),
            OnUpdate = OnUpdate,
            OnDelete = OnDelete,
        };
    }

    private static string[] Split(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// The table editor (Create Table / Alter Table): name and options, columns, indexes, foreign keys. Apply shows the
/// generated CREATE or ALTER script for review, then runs it.
/// </summary>
public sealed partial class TableEditorViewModel : WorkbenchDocument
{
    private readonly ServerConnection _connection;
    private readonly Shell _shell;
    private TableDef? _original;

    public TableEditorViewModel(ServerConnection connection, Shell shell, string schema, string? table)
    {
        _connection = connection;
        _shell = shell;
        Schema = schema;
        TableName = table ?? "new_table";
        Title = table is null ? "new_table - Table" : $"{table} - Table";
        CanClose = true;
        if (table is null)
        {
            Columns.Add(new ColumnRow { Name = "id", Type = "int(11)", PrimaryKey = true, NotNull = true, AutoIncrement = true });
            _ = LoadListsAsync();
        }
        else _ = LoadAsync(table);
    }

    public override ServerConnection Connection => _connection;
    public string Schema { get; }
    public bool IsNew => _original is null;
    public bool IsFor(string schema, string table) => Schema == schema && _original?.Name == table;

    public ObservableCollection<ColumnRow> Columns { get; } = [];
    public ObservableCollection<IndexRow> Indexes { get; } = [];
    public ObservableCollection<ForeignKeyRow> ForeignKeys { get; } = [];
    /// <summary>The table's triggers (as on the server: each is edited in its own tab, not by Apply here).</summary>
    public ObservableCollection<TriggerInfo> Triggers { get; } = [];
    public ObservableCollection<string> Engines { get; } = ["InnoDB", "Aria", "MyISAM", "MEMORY"];
    public ObservableCollection<string> Collations { get; } = [];
    public static IndexKind[] IndexKinds { get; } = Enum.GetValues<IndexKind>();
    public static Avalonia.Data.Converters.IValueConverter TriggerNote { get; } = new Avalonia.Data.Converters.FuncValueConverter<bool, string>(isNew =>
        isNew ? "Apply the new table first, then add its triggers." : "Each trigger opens in its own tab; Apply there puts it in place.");
    public static Avalonia.Data.Converters.IValueConverter OneLine { get; } = new Avalonia.Data.Converters.FuncValueConverter<string?, string>(s =>
        string.Join(' ', (s ?? "").Split((char[])['\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
    public static string[] FkActions { get; } = ["RESTRICT", "CASCADE", "SET NULL", "NO ACTION", "SET DEFAULT"];
    public static string[] CommonTypes { get; } =
    [
        "int(11)", "int(10) unsigned", "bigint(20)", "tinyint(1)", "smallint(6)", "mediumint(9)", "decimal(10,2)", "double", "float",
        "varchar(45)", "varchar(255)", "char(36)", "text", "mediumtext", "longtext", "json", "date", "datetime", "timestamp",
        "time", "year(4)", "blob", "longblob", "binary(16)", "varbinary(255)", "enum('a','b')", "set('a','b')", "bit(1)", "uuid", "inet6",
    ];

    [ObservableProperty]
    public partial string TableName { get; set; }

    [ObservableProperty]
    public partial string Engine { get; set; } = "InnoDB";

    [ObservableProperty]
    public partial string Collation { get; set; } = "";

    [ObservableProperty]
    public partial string Comment { get; set; } = "";

    [ObservableProperty]
    public partial string AutoIncrement { get; set; } = "";

    [ObservableProperty]
    public partial ColumnRow? SelectedColumn { get; set; }

    [ObservableProperty]
    public partial IndexRow? SelectedIndex { get; set; }

    [ObservableProperty]
    public partial ForeignKeyRow? SelectedForeignKey { get; set; }

    [ObservableProperty]
    public partial TriggerInfo? SelectedTrigger { get; set; }

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    [ObservableProperty]
    public partial string Preview { get; set; } = "";

    private async Task LoadListsAsync()
    {
        try
        {
            var engines = await _connection.Schemas.GetEnginesAsync();
            Engines.Clear();
            foreach (var e in engines) Engines.Add(e);
            Collations.Clear();
            Collations.Add("");
            foreach (var c in await _connection.Schemas.GetCollationsAsync()) Collations.Add(c.Collation);
        }
        catch (Exception e) { Error = e.Message; }
    }

    private async Task LoadAsync(string table)
    {
        try
        {
            await LoadListsAsync();
            _connection.Schemas.Invalidate(Schema);
            var s = await _connection.Schemas.GetSchemaAsync(Schema);
            if (s.FindTable(table) is not { } t) { Error = $"Table {table} not found."; return; }
            var def = TableDef.From(t, await _connection.Schemas.GetIndexesAsync(Schema, table), await _connection.Schemas.GetForeignKeysAsync(Schema, table),
                await _connection.Schemas.GetColumnChecksAsync(Schema, table));
            Show(def);
            ShowTriggers(s);
        }
        catch (Exception e) { Error = e.Message; }
    }

    private void Show(TableDef def)
    {
        _original = def;
        if (def.Collation.Length > 0 && !Collations.Contains(def.Collation)) Collations.Add(def.Collation);
        if (def.Engine.Length > 0 && !Engines.Contains(def.Engine)) Engines.Add(def.Engine);
        TableName = def.Name;
        Engine = def.Engine;
        Collation = def.Collation;
        Comment = def.Comment;
        AutoIncrement = "";
        Columns.Clear();
        foreach (var c in def.Columns) Columns.Add(ColumnRow.From(c, def.Indexes));
        Indexes.Clear();
        foreach (var i in def.Indexes)
            Indexes.Add(new IndexRow { Name = i.Name, Kind = i.Kind, Columns = string.Join(", ", i.Columns), Comment = i.Comment });
        ForeignKeys.Clear();
        foreach (var f in def.ForeignKeys)
            ForeignKeys.Add(new ForeignKeyRow
            {
                Name = f.Name,
                Columns = string.Join(", ", f.Columns),
                RefSchema = f.RefSchema,
                RefTable = f.RefTable,
                RefColumns = string.Join(", ", f.RefColumns),
                OnUpdate = f.OnUpdate,
                OnDelete = f.OnDelete,
            });
        OnPropertyChanged(nameof(IsNew));
    }

    private void ShowTriggers(SchemaInfo s)
    {
        var name = _original?.Name;
        Triggers.Clear();
        foreach (var tr in s.Triggers.Where(tr => tr.Table.Equals(name, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(tr => tr.Event).ThenBy(tr => tr.Timing == "BEFORE" ? 0 : 1).ThenBy(tr => tr.Name))
            Triggers.Add(tr);
    }

    /// <summary>Reads the triggers again (after one was changed in its own tab).</summary>
    [RelayCommand]
    private async Task RefreshTriggers()
    {
        if (_original is null) return;
        try
        {
            _connection.Schemas.Invalidate(Schema);
            ShowTriggers(await _connection.Schemas.GetSchemaAsync(Schema));
        }
        catch (Exception e) { Error = e.Message; }
    }

    [RelayCommand]
    private void AddTrigger()
    {
        if (_original is null) return;
        var name = $"{_original.Name}_before_insert";
        for (var n = 2; Triggers.Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++) name = $"{_original.Name}_before_insert_{n}";
        _shell.OpenDocument(new ObjectEditorViewModel(_connection, _shell, Schema, "TRIGGER", null,
            ObjectScript.Template("TRIGGER", name, _original.Name), savedEdited: true));
    }

    [RelayCommand]
    private void EditTrigger(TriggerInfo? trigger)
    {
        if ((trigger ?? SelectedTrigger) is not { } t) return;
        _shell.OpenOrActivate<ObjectEditorViewModel>(e => e.Connection == _connection && e.IsFor(Schema, "TRIGGER", t.Name),
            () => new ObjectEditorViewModel(_connection, _shell, Schema, "TRIGGER", t.Name, null, savedEdited: false));
    }

    [RelayCommand]
    private async Task DropTrigger()
    {
        if (SelectedTrigger is not { } t) return;
        var sql = $"DROP TRIGGER {SqlQuote.Qualified(Schema, t.Name)}";
        if (!await _shell.Dialogs.ConfirmAsync("Drop trigger", $"Drop the trigger {t.Name}? This can't be undone.", "Drop", sql)) return;
        var entry = _shell.Output.Add(_connection.Name, sql, "Running…", OutputStatus.Running);
        try
        {
            await _connection.Meta.ExecuteAsync(sql);
            entry.Status = OutputStatus.Ok;
            entry.Message = "Dropped";
            _shell.History.Add(_connection.Name, sql);
            SqlEditorViewModel.Navigator?.RefreshSchema(_connection, Schema);
            await RefreshTriggers();
        }
        catch (Exception e)
        {
            entry.Status = OutputStatus.Error;
            entry.Message = e.Message;
            Error = e.Message;
        }
    }

    /// <summary>The definition as edited: PK/UQ ticks in the column grid become indexes.</summary>
    private TableDef Build()
    {
        var cols = Columns.Where(c => c.Name.Trim().Length > 0).ToList();
        // the index grid still names a renamed column by its old name: it means the same column
        var renames = DdlGenerator.Renames(new TableDef { Columns = [.. cols.Select(c => c.ToDef())] });
        var indexes = Indexes.Select(i => i.ToDef().WithRenames(renames)).Where(i => i.Kind != IndexKind.Primary).ToList();
        var pk = cols.Where(c => c.PrimaryKey).Select(c => c.Name.Trim()).ToList();
        if (pk.Count > 0) indexes.Insert(0, new IndexDef { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = pk });
        foreach (var c in cols.Where(c => c.Unique && !c.PrimaryKey))
        {
            var name = c.Name.Trim();
            if (!indexes.Any(i => i.Kind == IndexKind.Unique && i.Columns.Count == 1 && i.Columns[0].Equals(name, StringComparison.OrdinalIgnoreCase)))
                indexes.Add(new IndexDef { Name = name + "_UNIQUE", Kind = IndexKind.Unique, Columns = [name] });
        }
        // an index row for a single-column unique the user un-ticked goes
        indexes.RemoveAll(i => i.Kind == IndexKind.Unique && i.Columns.Count == 1 &&
                               cols.FirstOrDefault(c => c.Name.Trim().Equals(i.Columns[0], StringComparison.OrdinalIgnoreCase)) is { Unique: false });
        return new TableDef
        {
            Schema = Schema,
            Name = TableName.Trim(),
            Engine = Engine,
            Collation = Collation ?? "",
            Comment = Comment,
            AutoIncrement = long.TryParse(AutoIncrement, out var ai) ? ai : null,
            Columns = [.. cols.Select(c => c.ToDef())],
            Indexes = indexes,
            ForeignKeys = [.. ForeignKeys.Select(f => f.ToDef(Schema)).Where(f => f.Name.Length > 0 && f.Columns.Count > 0)],
        };
    }

    public string GenerateSql() => _original is null ? DdlGenerator.CreateTable(Build()) : DdlGenerator.AlterTable(_original, Build());

    [RelayCommand]
    private void AddColumn()
    {
        var n = 1;
        while (Columns.Any(c => c.Name == $"column{n}")) n++;
        var row = new ColumnRow { Name = $"column{n}", Type = "varchar(45)" };
        var at = SelectedColumn is null ? Columns.Count : Columns.IndexOf(SelectedColumn) + 1;
        Columns.Insert(at, row);
        SelectedColumn = row;
    }

    [RelayCommand]
    private void RemoveColumn()
    {
        if (SelectedColumn is { } c) Columns.Remove(c);
    }

    [RelayCommand]
    private void MoveColumnUp() => Move(-1);

    [RelayCommand]
    private void MoveColumnDown() => Move(1);

    private void Move(int d)
    {
        if (SelectedColumn is not { } c) return;
        var i = Columns.IndexOf(c);
        var j = i + d;
        if (j < 0 || j >= Columns.Count) return;
        Columns.Move(i, j);
        SelectedColumn = c;
    }

    [RelayCommand]
    private void AddIndex()
    {
        var row = new IndexRow { Name = $"idx_{TableName}_{Indexes.Count + 1}", Columns = SelectedColumn?.Name ?? "" };
        Indexes.Add(row);
        SelectedIndex = row;
    }

    [RelayCommand]
    private void RemoveIndex()
    {
        if (SelectedIndex is { } i) Indexes.Remove(i);
    }

    [RelayCommand]
    private void AddForeignKey()
    {
        var row = new ForeignKeyRow { Name = $"fk_{TableName}_{ForeignKeys.Count + 1}", Columns = SelectedColumn?.Name ?? "" };
        ForeignKeys.Add(row);
        SelectedForeignKey = row;
    }

    [RelayCommand]
    private void RemoveForeignKey()
    {
        if (SelectedForeignKey is { } f) ForeignKeys.Remove(f);
    }

    [RelayCommand]
    private void ShowPreview() => Preview = GenerateSql();

    [RelayCommand]
    private void Revert()
    {
        if (_original is not null) Show(_original);
    }

    [RelayCommand]
    private async Task Apply()
    {
        Error = "";
        string sql;
        try { sql = GenerateSql(); }
        catch (Exception e) { Error = e.Message; return; }
        if (sql.Length == 0)
        {
            await _shell.Dialogs.ShowInfoAsync("Apply", "No changes to apply.");
            return;
        }
        if (!await _shell.Dialogs.ConfirmAsync("Apply SQL Script to Database", "Review the SQL that will be run:", "Apply", sql + ";"))
            return;
        var entry = _shell.Output.Add(_connection.Name, sql, "Running…", OutputStatus.Running);
        try
        {
            foreach (var st in SqlScript.Split(sql)) await _connection.Meta.ExecuteAsync(st.Text);
            entry.Status = OutputStatus.Ok;
            entry.Message = "Applied";
            _shell.History.Add(_connection.Name, sql);
            SqlEditorViewModel.Navigator?.RefreshSchema(_connection, Schema);
            Title = $"{TableName} - Table";
            await LoadAsync(TableName.Trim());
        }
        catch (Exception e)
        {
            entry.Status = OutputStatus.Error;
            entry.Message = e.Message;
            Error = e.Message;
        }
    }
}
