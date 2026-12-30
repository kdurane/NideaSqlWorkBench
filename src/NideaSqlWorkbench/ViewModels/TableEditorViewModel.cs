using System.Collections.ObjectModel;
using AvaloniaEdit.Document;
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

    /// <summary>USING BTREE / HASH (empty: the engine's default).</summary>
    [ObservableProperty]
    public partial string StorageType { get; set; } = "";

    /// <summary>MariaDB 10.6+ IGNORED (the Visible box unticked).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Visible))]
    public partial bool Ignored { get; set; }

    public bool Visible
    {
        get => !Ignored;
        set => Ignored = !value;
    }

    public bool IsPrimary => Kind == IndexKind.Primary;
    /// <summary>FULLTEXT and SPATIAL indexes take no USING.</summary>
    public bool HasStorageType => Kind is not (IndexKind.Fulltext or IndexKind.Spatial);

    partial void OnKindChanged(IndexKind value)
    {
        OnPropertyChanged(nameof(IsPrimary));
        OnPropertyChanged(nameof(HasStorageType));
    }

    /// <summary>The columns as a list: name, name(10), name DESC.</summary>
    public List<string> ColumnList => [.. Columns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public static IndexRow From(IndexDef i) => new()
    {
        Name = i.Name, Kind = i.Kind, Columns = string.Join(", ", i.Columns), Comment = i.Comment, StorageType = i.StorageType, Ignored = i.Ignored,
    };

    public IndexDef ToDef() => new()
    {
        Name = Kind == IndexKind.Primary ? "PRIMARY" : Name.Trim(),
        Kind = Kind,
        Columns = ColumnList,
        Comment = Comment,
        StorageType = Kind is IndexKind.Fulltext or IndexKind.Spatial ? "" : StorageType ?? "",
        Ignored = Ignored && Kind != IndexKind.Primary,
    };
}

/// <summary>
/// A table column in the Index Columns list of the selected index: ticked if it's in the index, its place there,
/// ASC / DESC and prefix length. Edits go straight back into the index row's column list.
/// </summary>
public sealed partial class IndexColumnEntry(string column, string reference, Action<IndexColumnEntry> changed) : ObservableObject
{
    private bool _loading;

    /// <summary>The column's name as now (shown).</summary>
    public string Column { get; } = column;
    /// <summary>The name the index list uses for it: its name when loaded (a rename is applied at Build).</summary>
    public string Reference { get; } = reference;

    [ObservableProperty]
    public partial bool Included { get; set; }

    /// <summary>Its place in the index, from 1 (null: not in it).</summary>
    [ObservableProperty]
    public partial int? Position { get; set; }

    [ObservableProperty]
    public partial string Order { get; set; } = "ASC";

    /// <summary>Prefix length (empty: the whole column).</summary>
    [ObservableProperty]
    public partial string Length { get; set; } = "";

    /// <summary>The index list entry: name, name(10), name DESC.</summary>
    public string Token => Reference + (Length.Trim().Length > 0 ? $"({Length.Trim()})" : "") + (Order == "DESC" ? " DESC" : "");

    public void Load(bool included, int? position, string order, string length)
    {
        _loading = true;
        Included = included;
        Position = position;
        Order = order;
        Length = length;
        _loading = false;
    }

    partial void OnIncludedChanged(bool value) { if (!_loading) changed(this); }
    partial void OnOrderChanged(string value) { if (!_loading) changed(this); }
    partial void OnLengthChanged(string value) { if (!_loading) changed(this); }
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
/// A trigger in the table editor: its DDL in an editor document, kept until Apply. Name, timing and event are read from
/// the DDL as it's typed (changing AFTER UPDATE to BEFORE DELETE moves it to that section).
/// </summary>
public sealed partial class TriggerRow : ObservableObject
{
    public TriggerRow(string? originalName, string ddl, string timing, string ev)
    {
        OriginalName = originalName;
        ServerDdl = originalName is null ? "" : ddl;
        Timing = timing;
        Event = ev;
        Document = new TextDocument(ddl);
        Document.UndoStack.ClearAll();
        Document.TextChanged += (_, _) => Parse();
        Parse();
    }

    /// <summary>The trigger's name on the server, or null for one added here and not applied yet.</summary>
    public string? OriginalName { get; private set; }
    /// <summary>The DDL as on the server (what "changed" compares with).</summary>
    public string ServerDdl { get; private set; }
    public TextDocument Document { get; }
    public string Timing { get; private set; }
    /// <summary>INSERT, UPDATE or DELETE; several comma-separated for a MariaDB 12.3+ multi-event trigger ("INSERT,UPDATE").</summary>
    public string Event { get; private set; }
    /// <summary>The section it's listed in: its first event.</summary>
    public string SectionEvent => ObjectScript.FirstTriggerEvent(Event);
    /// <summary>"INSERT OR UPDATE".</summary>
    public string EventTitle => ObjectScript.TriggerEventDisplay(Event);
    /// <summary>A multi-event trigger's other events, shown beside its name ("+ UPDATE"); empty for one event.</summary>
    public string AlsoOn => Event.Contains(',') ? "+ " + string.Join(", ", Event.Split(',').Skip(1)) : "";

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial bool IsChanged { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>Raised when the DDL's timing or event changed: the row belongs in another section.</summary>
    public event Action<TriggerRow>? SectionChanged;

    private void Parse()
    {
        var text = Document.Text;
        Name = ObjectScript.ParseName(text, "TRIGGER") ?? OriginalName ?? "";
        IsChanged = OriginalName is null || text != ServerDdl;
        if (ObjectScript.ParseTriggerTiming(text) is { } te && (te.Timing != Timing || te.Event != Event))
        {
            (Timing, Event) = te;
            OnPropertyChanged(nameof(AlsoOn));
            OnPropertyChanged(nameof(EventTitle));
            SectionChanged?.Invoke(this);
        }
    }

    /// <summary>After Apply put it in place: the server's name and DDL from now on.</summary>
    public void Applied(string name, string serverDdl)
    {
        OriginalName = name;
        ServerDdl = serverDdl;
        if (Document.Text != serverDdl) Document.Text = serverDdl;
        Parse();
    }
}

/// <summary>One of the six trigger sections (BEFORE INSERT ... AFTER DELETE) and the triggers in it.</summary>
public sealed class TriggerGroup(string timing, string ev)
{
    public string Timing { get; } = timing;
    public string Event { get; } = ev;
    public string Title => $"{Timing} {Event}";
    public ObservableCollection<TriggerRow> Triggers { get; } = [];
}

/// <summary>
/// The table editor (Create Table / Alter Table): name and options, columns, indexes, foreign keys, triggers. Apply shows
/// the generated CREATE or ALTER script (and the trigger changes) for review, then runs it.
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
        Columns.CollectionChanged += (_, e) =>
        {
            foreach (ColumnRow c in e.NewItems ?? Array.Empty<ColumnRow>()) c.PropertyChanged += OnColumnPropertyChanged;
            foreach (ColumnRow c in e.OldItems ?? Array.Empty<ColumnRow>()) c.PropertyChanged -= OnColumnPropertyChanged;
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                foreach (var c in Columns) { c.PropertyChanged -= OnColumnPropertyChanged; c.PropertyChanged += OnColumnPropertyChanged; }
            if (!_showing) ColumnsChanged();
        };
        Indexes.CollectionChanged += (_, e) =>
        {
            foreach (IndexRow i in e.NewItems ?? Array.Empty<IndexRow>()) i.PropertyChanged += OnIndexPropertyChanged;
            foreach (IndexRow i in e.OldItems ?? Array.Empty<IndexRow>()) i.PropertyChanged -= OnIndexPropertyChanged;
            SyncUnique();
        };
        if (table is null)
        {
            Columns.Add(new ColumnRow { Name = "id", Type = "int(11)", PrimaryKey = true, NotNull = true, AutoIncrement = true });
            _untouched = GenerateSql();
            _ = LoadListsAsync();
        }
        else _ = LoadAsync(table);
    }

    public override ServerConnection Connection => _connection;

    /// <summary>What a new table's script was before anything was typed ("" for an existing one: no changes, no script).</summary>
    private readonly string _untouched = "";

    private bool HasChanges()
    {
        if (_original is null && _untouched.Length == 0) return false;   // an existing table that hasn't loaded
        try { return GenerateSql() != _untouched || TriggerOps().Count > 0; }
        catch (Exception) { return true; }   // half-typed: something was changed
    }

    public override async Task<bool> ConfirmCloseAsync()
    {
        var name = TableName.Trim();
        if (IsBusy) return await _shell.Dialogs.ConfirmAsync("Still running", $"Changes to {name} are being applied. Close anyway? The server finishes the statement it's running; any after it aren't run.", "Close");
        return !HasChanges() || await _shell.Dialogs.ConfirmAsync("Unapplied changes", $"{name} has changes that haven't been applied. Close and lose them?", "Close");
    }

    public string Schema { get; }
    public bool IsNew => _original is null;
    public bool IsFor(string schema, string table) => Schema == schema && _original?.Name == table;

    public ObservableCollection<ColumnRow> Columns { get; } = [];
    public ObservableCollection<IndexRow> Indexes { get; } = [];
    public ObservableCollection<ForeignKeyRow> ForeignKeys { get; } = [];
    /// <summary>The six trigger sections, each with its triggers (as edited: Apply puts them in place).</summary>
    public IReadOnlyList<TriggerGroup> TriggerGroups { get; } =
        [.. ObjectScript.TriggerEvents.SelectMany(e => ObjectScript.TriggerTimings.Select(t => new TriggerGroup(t, e)))];
    /// <summary>Triggers on the server that were removed here: Apply drops them.</summary>
    private readonly List<string> _droppedTriggers = [];
    private IEnumerable<TriggerRow> AllTriggers => TriggerGroups.SelectMany(g => g.Triggers);
    public ObservableCollection<string> Engines { get; } = ["InnoDB", "Aria", "MyISAM", "MEMORY"];
    public ObservableCollection<string> Collations { get; } = [];
    /// <summary>The kinds an index row can be switched to (the primary key is the PK ticks / the PRIMARY row).</summary>
    public static IndexKind[] IndexKinds { get; } = [IndexKind.Index, IndexKind.Unique, IndexKind.Fulltext, IndexKind.Spatial];
    public static string[] IndexStorageTypes { get; } = ["", "BTREE", "HASH"];
    public static string[] SortOrders { get; } = ["ASC", "DESC"];
    public static string[] RowFormats { get; } = ["", "DYNAMIC", "COMPACT", "REDUNDANT", "COMPRESSED", "FIXED", "PAGE"];
    public static string[] KeyBlockSizes { get; } = ["", "1", "2", "4", "8", "16"];
    public static string[] PackKeysValues { get; } = ["", "0", "1", "DEFAULT"];
    /// <summary>The table's columns in the selected index's Index Columns list.</summary>
    public ObservableCollection<IndexColumnEntry> IndexColumns { get; } = [];
    /// <summary>IGNORED indexes (the Visible box): MariaDB 10.6 and later.</summary>
    public bool SupportsIgnoredIndexes => _connection.Info.IgnoredIndexes;
    /// <summary>How the ALTER runs (empty: the server picks the cheapest way it can). Asked for one it can't use, the server refuses.</summary>
    public IReadOnlyList<string> Algorithms => field ??= _connection.IsMariaDb ? ["", "INSTANT", "NOCOPY", "INPLACE", "COPY"] : ["", "INSTANT", "INPLACE", "COPY"];
    public static string[] Locks { get; } = ["", "NONE", "SHARED", "EXCLUSIVE"];

    [ObservableProperty]
    public partial string Algorithm { get; set; } = "";

    [ObservableProperty]
    public partial string LockType { get; set; } = "";

    public PartitionEditorViewModel Partitioning { get; } = new();

    public static string[] FkActions { get; } = ["RESTRICT", "CASCADE", "SET NULL", "NO ACTION", "SET DEFAULT"];
    public static string[] CommonTypes { get; } =
    [
        "int(11)", "int(10) unsigned", "bigint(20)", "tinyint(1)", "smallint(6)", "mediumint(9)", "decimal(10,2)", "double", "float",
        "varchar(45)", "varchar(255)", "char(36)", "text", "mediumtext", "longtext", "json", "date", "datetime", "timestamp",
        "time", "year(4)", "blob", "longblob", "binary(16)", "varbinary(255)", "enum('a','b')", "set('a','b')", "bit(1)",
    ];
    /// <summary>The type list for this server: <see cref="CommonTypes"/> plus the newer types it has (uuid, inet4, vector...).</summary>
    public IReadOnlyList<string> ColumnTypes => field ??= _connection.Info.ColumnTypes(CommonTypes);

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
    public partial string RowFormat { get; set; } = "";

    [ObservableProperty]
    public partial string KeyBlockSize { get; set; } = "";

    [ObservableProperty]
    public partial bool Checksum { get; set; }

    [ObservableProperty]
    public partial string PackKeys { get; set; } = "";

    [ObservableProperty]
    public partial bool DelayKeyWrite { get; set; }

    [ObservableProperty]
    public partial ColumnRow? SelectedColumn { get; set; }

    [ObservableProperty]
    public partial IndexRow? SelectedIndex { get; set; }

    partial void OnSelectedIndexChanged(IndexRow? value) => RefreshIndexColumns();

    [ObservableProperty]
    public partial ForeignKeyRow? SelectedForeignKey { get; set; }

    [ObservableProperty]
    public partial TriggerRow? SelectedTrigger { get; set; }

    partial void OnSelectedTriggerChanged(TriggerRow? oldValue, TriggerRow? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
    }

    [ObservableProperty]
    public partial bool WordWrap { get; set; }

    /// <summary>What Apply is doing now, or what it did ("Applied 3 changes").</summary>
    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBusy { get; set; }

    public bool IsIdle => !IsBusy;

    public Core.Completion.CompletionEngine Completion => _connection.Completion;
    public bool AutoCompletion => _shell.Settings.AutoCompletion;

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
            if (await LoadTableAsync(table) is { } s) await LoadTriggersAsync(s);
        }
        catch (Exception e) { Error = e.Message; }
    }

    /// <summary>Reads the table's definition from the server and shows it (not the triggers). Null if it's gone.</summary>
    private async Task<SchemaInfo?> LoadTableAsync(string table)
    {
        _connection.Schemas.Invalidate(Schema);
        var s = await _connection.Schemas.GetSchemaAsync(Schema);
        if (s.FindTable(table) is not { } t) { Error = $"Table {table} not found."; return null; }
        var def = TableDef.From(t, await _connection.Schemas.GetIndexesAsync(Schema, table), await _connection.Schemas.GetForeignKeysAsync(Schema, table),
            await _connection.Schemas.GetColumnChecksAsync(Schema, table),
            PartitionScheme.ClauseOf(await _connection.Schemas.GetCreateStatementAsync(Schema, table, "TABLE")));
        Show(def);
        return s;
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
        RowFormat = def.RowFormat;
        KeyBlockSize = def.KeyBlockSize;
        Checksum = def.Checksum;
        PackKeys = def.PackKeys;
        DelayKeyWrite = def.DelayKeyWrite;
        Partitioning.Load(def.Partitioning);
        var selectedIndex = SelectedIndex?.Name;
        _showing = true;
        _uniqueTicked.Clear();
        _unticked.Clear();
        Columns.Clear();
        foreach (var c in def.Columns) Columns.Add(ColumnRow.From(c, def.Indexes));
        Indexes.Clear();
        foreach (var i in def.Indexes) Indexes.Add(IndexRow.From(i));
        _showing = false;
        SelectedIndex = Indexes.FirstOrDefault(i => i.Name == selectedIndex) ?? Indexes.FirstOrDefault();
        RefreshIndexColumns();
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

    /// <summary>Reads the table's triggers (their full DDL) from the server; changes not applied are dropped.</summary>
    private async Task LoadTriggersAsync(SchemaInfo s)
    {
        var name = _original?.Name;
        var selected = SelectedTrigger?.Name;
        var rows = new List<TriggerRow>();
        foreach (var tr in s.Triggers.Where(tr => tr.Table.Equals(name, StringComparison.OrdinalIgnoreCase)).OrderBy(tr => tr.Name))
        {
            var ddl = ObjectScript.ForDisplay(await _connection.Schemas.GetCreateStatementAsync(Schema, tr.Name, "TRIGGER"), "TRIGGER", Schema);
            rows.Add(new TriggerRow(tr.Name, ddl, tr.Timing.ToUpperInvariant(), tr.Event.ToUpperInvariant().Replace(" ", "")));
        }
        SelectedTrigger = null;
        foreach (var g in TriggerGroups) g.Triggers.Clear();
        _droppedTriggers.Clear();
        foreach (var row in rows) Place(row);
        SelectedTrigger = AllTriggers.FirstOrDefault(r => r.Name == selected) ?? AllTriggers.FirstOrDefault();
    }

    /// <summary>Puts a trigger in its section, and moves it when its DDL's timing or event changes.</summary>
    private void Place(TriggerRow row)
    {
        GroupOf(row.Timing, row.SectionEvent).Triggers.Add(row);
        row.SectionChanged += r =>
        {
            foreach (var g in TriggerGroups) g.Triggers.Remove(r);
            GroupOf(r.Timing, r.SectionEvent).Triggers.Add(r);
            SelectedTrigger = r;
        };
    }

    // an unexpected timing or event (a newer server's) goes in the first section rather than failing to open the table
    private TriggerGroup GroupOf(string timing, string ev) =>
        TriggerGroups.FirstOrDefault(g => g.Timing == timing && g.Event == ev) ?? TriggerGroups[0];

    /// <summary>The "+" on a section: a new trigger from the template, for that timing and event (put in place by Apply).</summary>
    [RelayCommand]
    private void AddTrigger(TriggerGroup group)
    {
        var table = TableName.Trim().Length > 0 ? TableName.Trim() : "table_name";
        var baseName = $"{table}_{group.Timing}_{group.Event}";
        var name = baseName;
        for (var n = 2; AllTriggers.Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++) name = $"{baseName}_{n}";
        var row = new TriggerRow(null, ObjectScript.TriggerTemplate(name, table, group.Timing, group.Event), group.Timing, group.Event);
        Place(row);
        SelectedTrigger = row;
    }

    /// <summary>The "−" on a trigger: gone from the list; Apply drops it from the server.</summary>
    [RelayCommand]
    private void RemoveTrigger(TriggerRow row)
    {
        var list = AllTriggers.ToList();
        var at = list.IndexOf(row);
        foreach (var g in TriggerGroups) g.Triggers.Remove(row);
        if (row.OriginalName is { } original) _droppedTriggers.Add(original);
        if (SelectedTrigger == row)
        {
            list.Remove(row);
            SelectedTrigger = list.Count == 0 ? null : list[Math.Min(at, list.Count - 1)];
        }
    }

    public void SelectTrigger(TriggerRow row) => SelectedTrigger = row;

    [RelayCommand]
    private void BeautifyTrigger()
    {
        if (SelectedTrigger?.Document is not { } doc) return;
        var text = doc.Text;
        var begin = SqlLexer.Tokenize(text).FirstOrDefault(t => t.Kind == SqlTokenKind.Word && t.Text(text).Equals("BEGIN", StringComparison.OrdinalIgnoreCase));
        if (begin.Length > 0) doc.Text = text[..begin.Start].TrimEnd() + "\n" + RoutineFormatter.Format(text[begin.Start..]);
    }

    /// <summary>A trigger change Apply makes: what it says while running, and the statements.</summary>
    private sealed record TriggerOp(string Label, string Done, TriggerRow? Row, string? Dropped, List<string> Statements);

    /// <summary>The trigger changes: drops first (a new trigger may take a removed one's name), then new and edited ones.</summary>
    private List<TriggerOp> TriggerOps()
    {
        var ops = _droppedTriggers.Select(name => new TriggerOp($"Dropping trigger {name}…", "Dropped", null, name,
            [$"DROP TRIGGER IF EXISTS {SqlQuote.Identifier(name)}"])).ToList();
        foreach (var row in AllTriggers.Where(r => r.IsChanged))
            ops.Add(new TriggerOp(row.OriginalName is null ? $"Creating trigger {row.Name}…" : $"Updating trigger {row.Name}…",
                row.OriginalName is null ? "Created" : "Updated", row, null,
                ObjectScript.ForApply(row.Document.Text, "TRIGGER", row.OriginalName, _connection.IsMariaDb)));
        return ops;
    }

    /// <summary>The definition as edited: PK/UQ ticks in the column grid become indexes.</summary>
    private TableDef Build()
    {
        var cols = Columns.Where(c => c.Name.Trim().Length > 0).ToList();
        // the index grid still names a renamed column by its old name: it means the same column
        var renames = DdlGenerator.Renames(new TableDef { Columns = [.. cols.Select(c => c.ToDef())] });
        SyncPrimary();
        // the primary key is the PRIMARY row (kept in step with the PK ticks): its column order, lengths, storage type
        var indexes = Indexes.Where(i => i.ToDef().Columns.Count > 0 || i.Kind != IndexKind.Primary)
            .Select(i => i.ToDef().WithRenames(renames)).OrderBy(i => i.Kind != IndexKind.Primary).ToList();
        foreach (var c in cols.Where(c => c.Unique && !c.PrimaryKey))
        {
            var name = c.Name.Trim();
            if (!indexes.Any(i => i.Kind == IndexKind.Unique && i.Columns.Count == 1 && i.Columns[0].Equals(name, StringComparison.OrdinalIgnoreCase)))
                indexes.Add(new IndexDef { Name = name + "_UNIQUE", Kind = IndexKind.Unique, Columns = [name] });
        }
        return new TableDef
        {
            Schema = Schema,
            Name = TableName.Trim(),
            Engine = Engine,
            Collation = Collation ?? "",
            Comment = Comment,
            AutoIncrement = long.TryParse(AutoIncrement, out var ai) ? ai : null,
            RowFormat = RowFormat ?? "",
            KeyBlockSize = KeyBlockSize ?? "",
            Checksum = Checksum,
            PackKeys = PackKeys ?? "",
            DelayKeyWrite = DelayKeyWrite,
            Partitioning = Partitioning.Clause,
            Columns = [.. cols.Select(c => c.ToDef())],
            Indexes = indexes,
            ForeignKeys = [.. ForeignKeys.Select(f => f.ToDef(Schema)).Where(f => f.Name.Length > 0 && f.Columns.Count > 0)],
        };
    }

    public string GenerateSql() => _original is null ? DdlGenerator.CreateTable(Build()) : DdlGenerator.AlterTable(_original, Build(), Algorithm ?? "", LockType ?? "");

    /// <summary>Everything Apply runs, as one script to review: the table's statement, then the trigger changes.</summary>
    private string Script(string tableSql, List<TriggerOp> ops)
    {
        var parts = new List<string>();
        if (tableSql.Length > 0) parts.Add(tableSql + ";");
        if (ops.Count > 0) parts.Add(ObjectScript.AsScript(ops.SelectMany(o => o.Statements), Schema));
        return string.Join("\n\n", parts);
    }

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

    private bool _showing;
    private bool _syncing;

    private void OnColumnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_showing && e.PropertyName is nameof(ColumnRow.Name) or nameof(ColumnRow.PrimaryKey)) ColumnsChanged();
        if (e.PropertyName == nameof(ColumnRow.Unique) && sender is ColumnRow c) UniqueTicked(c);
    }

    private void OnIndexPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IndexRow.Kind) or nameof(IndexRow.Columns)) SyncUnique();
    }

    // The UQ ticks and the index list show the same thing (a unique index on just that column): whichever the user
    // changes, the other follows. A column ticked with no such index yet gets one at Build, named after it.
    private readonly HashSet<ColumnRow> _uniqueTicked = [];
    // index rows taken away by unticking UQ: ticking it again puts them back as they were
    private readonly Dictionary<ColumnRow, List<IndexRow>> _unticked = [];
    private bool _syncingUnique;

    private static bool IsUniqueOn(IndexRow i, ColumnRow c) =>
        i.Kind == IndexKind.Unique && i.ColumnList is [var only] && only.Equals(Reference(c), StringComparison.OrdinalIgnoreCase);

    private void UniqueTicked(ColumnRow c)
    {
        if (_showing || _syncingUnique) return;
        _syncingUnique = true;
        try
        {
            if (c.Unique)
            {
                if (Indexes.Any(i => IsUniqueOn(i, c))) return;
                if (_unticked.Remove(c, out var rows)) foreach (var r in rows) Indexes.Add(r);
                else _uniqueTicked.Add(c);
            }
            else
            {
                _uniqueTicked.Remove(c);
                var rows = Indexes.Where(i => IsUniqueOn(i, c)).ToList();
                if (rows.Count > 0) _unticked[c] = rows;
                foreach (var r in rows) Indexes.Remove(r);
            }
        }
        finally { _syncingUnique = false; }
    }

    private void SyncUnique()
    {
        if (_showing || _syncingUnique) return;
        _syncingUnique = true;
        try
        {
            foreach (var c in Columns)
            {
                var has = Indexes.Any(i => IsUniqueOn(i, c));
                if (has) _uniqueTicked.Remove(c);
                c.Unique = has || _uniqueTicked.Contains(c);
            }
        }
        finally { _syncingUnique = false; }
    }

    private void ColumnsChanged()
    {
        SyncPrimary();
        RefreshIndexColumns();
    }

    /// <summary>The name an index row uses for a column: its name when loaded (renames are applied at Build).</summary>
    private static string Reference(ColumnRow c) => c.OriginalName ?? c.Name.Trim();

    /// <summary>
    /// Keeps the PRIMARY index row in step with the PK ticks: unticked columns leave it, newly ticked ones go at the end,
    /// the rest keep their order and prefix lengths (a (b, a) key stays (b, a)). No PK ticked: no PRIMARY row.
    /// </summary>
    private void SyncPrimary()
    {
        if (_syncing || _showing) return;
        _syncing = true;
        try
        {
            var ticked = Columns.Where(c => c.PrimaryKey && c.Name.Trim().Length > 0).Select(Reference).ToList();
            var row = Indexes.FirstOrDefault(i => i.Kind == IndexKind.Primary);
            if (ticked.Count == 0)
            {
                if (row is not null) Indexes.Remove(row);
                return;
            }
            if (row is null)
            {
                row = new IndexRow { Name = "PRIMARY", Kind = IndexKind.Primary };
                Indexes.Insert(0, row);
            }
            var kept = row.ColumnList.Where(t => ticked.Contains(IndexDef.SplitColumn(t).Name, StringComparer.OrdinalIgnoreCase)).ToList();
            kept.AddRange(ticked.Where(n => !kept.Any(t => IndexDef.SplitColumn(t).Name.Equals(n, StringComparison.OrdinalIgnoreCase))));
            var text = string.Join(", ", kept);
            if (row.Columns != text) row.Columns = text;
        }
        finally { _syncing = false; }
    }

    /// <summary>Fills Index Columns for the selected index: every table column, ticked and numbered where it's in the index.</summary>
    private void RefreshIndexColumns()
    {
        if (_syncing || _showing) return;
        IndexColumns.Clear();
        if (SelectedIndex is not { } index) return;
        var list = index.ColumnList.Select(IndexDef.SplitColumn).ToList();
        foreach (var c in Columns.Where(c => c.Name.Trim().Length > 0))
        {
            var entry = new IndexColumnEntry(c.Name.Trim(), Reference(c), IndexColumnChanged);
            var at = list.FindIndex(x => x.Name.Equals(entry.Reference, StringComparison.OrdinalIgnoreCase));
            if (at >= 0)
            {
                var suffix = list[at].Suffix;
                var desc = suffix.EndsWith(" DESC", StringComparison.Ordinal);
                var length = suffix.StartsWith('(') ? suffix[1..suffix.IndexOf(')')] : "";
                entry.Load(true, at + 1, desc ? "DESC" : "ASC", length);
            }
            IndexColumns.Add(entry);
        }
    }

    /// <summary>A tick, order or length changed in Index Columns: write the selected index's column list again.</summary>
    private void IndexColumnChanged(IndexColumnEntry entry)
    {
        if (SelectedIndex is not { } index) return;
        var tokens = index.ColumnList;
        var at = tokens.FindIndex(t => IndexDef.SplitColumn(t).Name.Equals(entry.Reference, StringComparison.OrdinalIgnoreCase));
        if (!entry.Included) { if (at >= 0) tokens.RemoveAt(at); }
        else if (at >= 0) tokens[at] = entry.Token;
        else tokens.Add(entry.Token);
        index.Columns = string.Join(", ", tokens);
        // numbers in place (rebuilding the list would take the focus from a length being typed)
        foreach (var e in IndexColumns)
        {
            var i = tokens.FindIndex(t => IndexDef.SplitColumn(t).Name.Equals(e.Reference, StringComparison.OrdinalIgnoreCase));
            e.Position = i < 0 ? null : i + 1;
        }
        if (index.Kind == IndexKind.Primary && Columns.FirstOrDefault(c => Reference(c) == entry.Reference) is { } col && col.PrimaryKey != entry.Included)
            col.PrimaryKey = entry.Included;   // the PK tick follows (SyncPrimary keeps the order just written)
    }

    [RelayCommand]
    private void AddIndex()
    {
        var row = new IndexRow { Name = $"idx_{TableName}_{Indexes.Count + 1}", Columns = SelectedColumn is { } c ? Reference(c) : "" };
        Indexes.Add(row);
        SelectedIndex = row;
    }

    [RelayCommand]
    private void RemoveIndex()
    {
        if (SelectedIndex is not { } i) return;
        if (i.Kind == IndexKind.Primary)
            foreach (var c in Columns) c.PrimaryKey = false;   // the primary key is the PK ticks: untick them (SyncPrimary removes the row)
        else Indexes.Remove(i);
        SelectedIndex = Indexes.FirstOrDefault();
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
    private void ShowPreview()
    {
        try { Preview = Script(GenerateSql(), TriggerOps()); }
        catch (Exception e) { Error = e.Message; }
    }

    [RelayCommand]
    private async Task Revert()
    {
        if (_original is null) return;
        Show(_original);
        Error = "";
        Status = "";
        try
        {
            _connection.Schemas.Invalidate(Schema);
            await LoadTriggersAsync(await _connection.Schemas.GetSchemaAsync(Schema));
        }
        catch (Exception e) { Error = e.Message; }
    }

    /// <summary>
    /// Runs the table's statements. An ALTER can take several (drop foreign keys, the changes, partitioning, a rename),
    /// and DDL can't be rolled back: if a later one fails, dropped keys are put back, what's shown is brought into step
    /// with the table as it now is, and the error says what did and didn't change.
    /// </summary>
    private async Task RunTableSqlAsync(string sql)
    {
        if (_original is not { } old)
        {
            foreach (var st in SqlScript.Split(sql)) await _connection.Meta.ExecuteAsync(st.Text);
            return;
        }
        var now = Build();
        var steps = DdlGenerator.AlterSteps(old, now, Algorithm ?? "", LockType ?? "");
        if (string.Join(";\n", steps.Select(s => s.Sql)) != sql) throw new InvalidOperationException("The table was edited while the script was up for review. Nothing was run: apply again.");
        var ran = new List<AlterKind>();
        try
        {
            foreach (var step in steps)
            {
                await _connection.Meta.ExecuteAsync(step.Sql);
                ran.Add(step.Kind);
            }
        }
        catch (Exception e) when (ran.Count > 0)
        {
            var failed = steps[ran.Count].Kind;
            var left = failed switch { AlterKind.Rename => $"renaming it to {now.Name}", AlterKind.Partitioning => "the partitioning", _ => "the other changes" };
            if (ran.Contains(AlterKind.Changes) || !steps.Any(s => s.Kind == AlterKind.Changes))
            {
                // the changes are in: show the table as it is now, keeping what's still to do
                var (wanted, clause) = (TableName, Partitioning.Clause);
                await LoadTableAsync(old.Name);
                TableName = wanted;
                if (failed == AlterKind.Partitioning) Partitioning.Edit(clause);
                throw new InvalidOperationException($"{e.Message}\nThe changes before it to {old.Name} were applied; {left} failed.", e);
            }
            // the changes failed after foreign keys, partitioning or both had gone
            var after = ran.Contains(AlterKind.Partitioning) ? old with { Partitioning = "" } : old;
            var gone = ran.Contains(AlterKind.Partitioning) ? $"\nThe partitioning of {old.Name} WAS REMOVED (the rows are all still there). " : "\n";
            _original = after;
            var dropped = ran.Contains(AlterKind.DropForeignKeys) ? DdlGenerator.DroppedForeignKeys(old, now) : [];
            if (dropped.Count == 0) throw new InvalidOperationException($"{e.Message}{gone}Nothing else was changed.", e);
            var names = string.Join(", ", dropped.Select(f => f.Name));
            var restore = DdlGenerator.AddForeignKeys(old, dropped);
            try { await _connection.Meta.ExecuteAsync(restore); }
            catch (Exception again)
            {
                _original = after with { ForeignKeys = [.. old.ForeignKeys.Except(dropped)] };   // so the next Apply doesn't drop them again
                throw new InvalidOperationException($"{e.Message}{gone}FOREIGN KEY {names} WAS DROPPED first and couldn't be put back ({again.Message}). " +
                    $"Nothing else was changed. To put it back:\n{restore};", e);
            }
            throw new InvalidOperationException(gone == "\n"
                ? $"{e.Message}\nNothing was changed: foreign key {names}, dropped first, was put back."
                : $"{e.Message}{gone}Foreign key {names}, dropped first, was put back; nothing else was changed.", e);
        }
    }

    /// <summary>Drops a partition and the rows in it: the only way here that partitioning loses data, so it's done on its own.</summary>
    [RelayCommand]
    private Task DropPartition() => PartitionRowsAsync("DROP", "Drop Partition", "deletes the partition and every row in it");

    [RelayCommand]
    private Task TruncatePartition() => PartitionRowsAsync("TRUNCATE", "Empty Partition", "deletes every row in the partition; the partition stays");

    private async Task PartitionRowsAsync(string verb, string title, string what)
    {
        if (IsBusy || _original is not { } table) return;
        if (Partitioning.Selected is not { } row || !Partitioning.IsOnServer(row))
        {
            await _shell.Dialogs.ShowInfoAsync(title, "Select a partition that's on the server first.");
            return;
        }
        if (HasChanges())
        {
            await _shell.Dialogs.ShowInfoAsync(title, "This table has changes that haven't been applied. Apply or revert them first: this is done straight away, on its own.");
            return;
        }
        var name = row.Name.Trim();
        IsBusy = true;
        try
        {
            var rows = await _connection.Meta.ScalarAsync("SELECT SUM(TABLE_ROWS) FROM information_schema.PARTITIONS WHERE TABLE_SCHEMA = " +
                $"{SqlQuote.String(Schema)} AND TABLE_NAME = {SqlQuote.String(table.Name)} AND PARTITION_NAME = {SqlQuote.String(name)}");
            var sql = $"ALTER TABLE {SqlQuote.Qualified(Schema, table.Name)} {verb} PARTITION {SqlQuote.Identifier(name)}";
            if (!await _shell.Dialogs.ConfirmAsync(title,
                    $"This {what} (about {Convert.ToInt64(rows ?? 0):N0}). It can't be undone.\n\nServer: {_connection.Where}\nTable: {Schema}.{table.Name}\nPartition: {name}", title, sql + ";"))
                return;
            var entry = _shell.Output.Add(_connection.Name, sql, "Running…", OutputStatus.Running);
            try
            {
                await _connection.Meta.ExecuteAsync(sql);
                entry.Status = OutputStatus.Ok;
                entry.Message = "OK";
                _shell.History.Add(_connection.Name, sql);
            }
            catch (Exception e)
            {
                entry.Status = OutputStatus.Error;
                entry.Message = e.Message;
                throw;
            }
            await LoadTableAsync(table.Name);
            Status = verb == "DROP" ? $"Dropped partition {name}." : $"Emptied partition {name}.";
        }
        catch (Exception e) { Error = e.Message; }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Runs the table's CREATE / ALTER, then the trigger changes one by one (each in its own session under the trigger's
    /// own sql_mode), saying what it's doing. A failure stops there: what ran stays applied, the rest stays to fix.
    /// </summary>
    [RelayCommand]
    private async Task Apply()
    {
        Error = "";
        Status = "";
        string tableSql;
        List<TriggerOp> ops;
        try
        {
            tableSql = GenerateSql();
            ops = TriggerOps();
        }
        catch (Exception e) { Error = e.Message; return; }
        if (tableSql.Length == 0 && ops.Count == 0)
        {
            await _shell.Dialogs.ShowInfoAsync("Apply", "No changes to apply.");
            return;
        }
        if (!await _shell.Dialogs.ConfirmAsync("Apply SQL Script to Database", "Review the SQL that will be run:", "Apply", Script(tableSql, ops)))
            return;
        IsBusy = true;
        var done = 0;
        OutputEntry? entry = null;
        try
        {
            if (tableSql.Length > 0)
            {
                Status = _original is null ? $"Creating table {TableName.Trim()}…" : $"Altering table {TableName.Trim()}…";
                entry = _shell.Output.Add(_connection.Name, tableSql, "Running…", OutputStatus.Running);
                await RunTableSqlAsync(tableSql);
                entry.Status = OutputStatus.Ok;
                entry.Message = "Applied";
                _shell.History.Add(_connection.Name, tableSql);
                done++;
                Title = $"{TableName.Trim()} - Table";
                await LoadTableAsync(TableName.Trim());
            }
            foreach (var op in ops)
            {
                Status = op.Label;
                entry = _shell.Output.Add(_connection.Name, string.Join(";\n", op.Statements), "Running…", OutputStatus.Running);
                await using (var session = _connection.NewDetachedSession())
                {
                    await session.OpenAsync();
                    await session.UseSchemaAsync(Schema);
                    await ObjectEditorViewModel.KeepSqlModeAsync(session, "TRIGGER", Schema, op.Row?.OriginalName);
                    foreach (var st in op.Statements) await session.ExecuteAsync(st);
                }
                entry.Status = OutputStatus.Ok;
                entry.Message = op.Done;
                foreach (var st in op.Statements) _shell.History.Add(_connection.Name, st);
                done++;
                if (op.Dropped is { } dropped) _droppedTriggers.Remove(dropped);
                if (op.Row is { } row)
                {
                    var name = ObjectScript.ParseName(row.Document.Text, "TRIGGER") ?? row.Name;
                    var ddl = ObjectScript.ForDisplay(await _connection.Schemas.GetCreateStatementAsync(Schema, name, "TRIGGER"), "TRIGGER", Schema);
                    row.Applied(name, ddl);
                }
            }
            Status = done == 1 ? "Applied 1 change." : $"Applied {done} changes.";
        }
        catch (Exception e)
        {
            if (entry is { Status: OutputStatus.Running })
            {
                entry.Status = OutputStatus.Error;
                entry.Message = e.Message;
            }
            // which step failed, and whether earlier ones went in (they stay applied; the rest is still pending)
            var step = Status.TrimEnd('…');
            Error = (step.Length > 0 ? $"{step} failed: " : "") + e.Message +
                    (done == 0 ? "" : done == 1 ? " (1 earlier change was applied.)" : $" ({done} earlier changes were applied.)");
            Status = "";
        }
        finally
        {
            IsBusy = false;
            if (done > 0) SqlEditorViewModel.Navigator?.RefreshSchema(_connection, Schema);
        }
    }
}
