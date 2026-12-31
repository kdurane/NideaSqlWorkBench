using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>
/// The Navigator panel: for the connection of the active tab, its schemas (tables, views, routines... loading as
/// they're opened) on one tab and the administration pages on the other, with a filter box. Right-click actions
/// open editors, send SQL to the editor, and so on.
/// </summary>
public sealed partial class NavigatorViewModel : ObservableObject
{
    private readonly Shell _shell;
    private readonly Dictionary<ServerConnection, ObservableCollection<NavNode>> _trees = [];
    private readonly Dictionary<ServerConnection, ObservableCollection<NavNode>> _adminTrees = [];

    public NavigatorViewModel(Shell shell)
    {
        _shell = shell;
        shell.PropertyChanged += OnShellChanged;
        shell.Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.HideSystemSchemas))
                foreach (var c in _trees.Keys.ToList()) RebuildSchemas(c);
        };
        shell.Connections.Opened += c => Dispatcher.UIThread.Post(() =>
        {
            c.Schemas.SchemaListChanged += () => Dispatcher.UIThread.Post(() => RebuildSchemas(c));
            SelectedConnection = c;
        });
        shell.Connections.Closed += c =>
        {
            _trees.Remove(c);
            _adminTrees.Remove(c);
            if (SelectedConnection == c) SelectedConnection = shell.Connections.Open.FirstOrDefault();
        };
    }

    public ObservableCollection<ServerConnection> Connections => _shell.Connections.Open;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnection))]
    public partial ServerConnection? SelectedConnection { get; set; }

    [ObservableProperty]
    public partial ObservableCollection<NavNode> Roots { get; set; } = [];

    [ObservableProperty]
    public partial ObservableCollection<NavNode> AdminRoots { get; set; } = [];

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    [ObservableProperty]
    public partial NavNode? SelectedNode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSchemas), nameof(ShowAdmin))]
    public partial int TabIndex { get; set; }   // 0 schemas, 1 administration

    public bool ShowSchemas => TabIndex == 0;
    public bool ShowAdmin => TabIndex == 1;

    public bool HasConnection => SelectedConnection is not null;

    private readonly Dictionary<ServerConnection, HashSet<string>> _pendingOpen = [];

    /// <summary>The rows open for a connection (saved with its tabs).</summary>
    public List<string> OpenPaths(ServerConnection conn) =>
        _trees.TryGetValue(conn, out var tree) ? [.. NavNode.OpenPaths(tree).Order()] : [];

    /// <summary>Opens these rows once the connection's schemas are listed (restored with its tabs).</summary>
    public void RestoreOpenPaths(ServerConnection conn, IEnumerable<string> paths)
    {
        var set = paths.ToHashSet();
        if (set.Count == 0) return;
        if (_trees.TryGetValue(conn, out var tree) && tree.Count > 0) NavNode.OpenPaths(tree, set);
        else _pendingOpen[conn] = set;
    }

    /// <summary>The node the Information panel describes.</summary>
    public event Action<NavNode?, ServerConnection?>? SelectionChanged;

    partial void OnSelectedNodeChanged(NavNode? value) => SelectionChanged?.Invoke(value, SelectedConnection);

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Shell.ActiveConnection) && _shell.ActiveConnection is { } c && c != SelectedConnection)
            SelectedConnection = c;
        if (e.PropertyName is nameof(Shell.ActiveDocument))
        {
            WatchEditorSchema();
            UpdateDefaultSchema();
        }
    }

    private SqlEditorViewModel? _watched;

    private void WatchEditorSchema()
    {
        _watched?.PropertyChanged -= OnEditorChanged;
        _watched = _shell.ActiveDocument as SqlEditorViewModel;
        _watched?.PropertyChanged += OnEditorChanged;
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SqlEditorViewModel.CurrentSchema)) UpdateDefaultSchema();
    }

    private void UpdateDefaultSchema()
    {
        var schema = (_shell.ActiveDocument as SqlEditorViewModel)?.CurrentSchema;
        foreach (var n in Roots) n.IsDefault = schema is not null && n.Text.Equals(schema, StringComparison.OrdinalIgnoreCase);
    }

    partial void OnSelectedConnectionChanged(ServerConnection? value)
    {
        if (value is null)
        {
            Roots = [];
            AdminRoots = [];
            return;
        }
        if (!_trees.TryGetValue(value, out var tree))
        {
            tree = [];
            _trees[value] = tree;
            _adminTrees[value] = BuildAdmin();
            Roots = tree;
            RebuildSchemas(value);
        }
        Roots = tree;
        AdminRoots = _adminTrees[value];
        UpdateDefaultSchema();
    }

    partial void OnFilterChanged(string value)
    {
        if (SelectedConnection is { } c) RebuildSchemas(c);
    }

    private bool Matches(string name) => Filter.Length == 0 || name.Contains(Filter.Trim(), StringComparison.OrdinalIgnoreCase);

    private string _builtFilter = "";

    /// <summary>
    /// Brings the schema rows in line with the server's list. Unchanged schemas keep their node (and so what's open
    /// under it); a new filter rebuilds them all.
    /// </summary>
    private void RebuildSchemas(ServerConnection conn)
    {
        if (!_trees.TryGetValue(conn, out var tree)) return;
        var filterChanged = _builtFilter != Filter;
        _builtFilter = Filter;
        var existing = filterChanged ? [] : tree.ToDictionary(n => n.Text, StringComparer.OrdinalIgnoreCase);
        var expanded = tree.Where(n => n.IsExpanded).Select(n => n.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wanted = new List<NavNode>();
        foreach (var name in conn.Schemas.SchemaNames)
        {
            if (_shell.Settings.HideSystemSchemas && SchemaCache.SystemSchemas.Contains(name)) continue;
            // a schema shows when its name matches, or (once loaded) any of its objects does
            var loaded = conn.Schemas.TryGet(name);
            var objectMatch = Filter.Length > 0 && loaded is not null && (loaded.Tables.Any(t => Matches(t.Name)) || loaded.Routines.Any(r => Matches(r.Name)));
            if (!Matches(name) && !objectMatch) continue;
            if (existing.TryGetValue(name, out var keep))
            {
                wanted.Add(keep);
                continue;
            }
            var node = SchemaNode(conn, name, filterObjects: !Matches(name));
            wanted.Add(node);
            if (expanded.Contains(name) || (objectMatch && Filter.Length > 0)) node.IsExpanded = true;
        }
        if (_pendingOpen.Remove(conn, out var pending) && wanted.Count > 0)
            Dispatcher.UIThread.Post(() => NavNode.OpenPaths(tree, pending));

        // update in place: remove what's gone, insert what's new, keep the rest where it is
        for (var i = tree.Count - 1; i >= 0; i--)
            if (!wanted.Contains(tree[i])) tree.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < tree.Count && ReferenceEquals(tree[i], wanted[i])) continue;
            var at = tree.IndexOf(wanted[i]);
            if (at >= 0) tree.Move(at, i);
            else tree.Insert(i, wanted[i]);
        }
        UpdateDefaultSchema();
    }

    private NavNode SchemaNode(ServerConnection conn, string schema, bool filterObjects) =>
        new(NavKind.Schema, schema, schema)
        {
            ToolTip = SchemaCache.SystemSchemas.Contains(schema) ? "System schema" : "",
            Loader = async node =>
            {
                var info = await conn.Schemas.GetSchemaAsync(schema);
                bool Keep(string name) => !filterObjects || Matches(name);
                var tables = info.BaseTables.Where(t => Keep(t.Name)).ToList();
                var views = info.Views.Where(t => Keep(t.Name)).ToList();
                var seqs = info.Sequences.Where(t => Keep(t.Name)).ToList();
                var procs = info.Routines.Where(r => !r.IsFunction && Keep(r.Name)).ToList();
                var funcs = info.Routines.Where(r => r.IsFunction && Keep(r.Name)).ToList();
                node.Children.Add(Folder(NavKind.TablesFolder, "Tables", schema, tables.Select(t => TableNode(conn, t))));
                node.Children.Add(Folder(NavKind.ViewsFolder, "Views", schema, views.Select(v => new NavNode(NavKind.View, v.Name, schema, v.Name)
                {
                    Loader = n => LoadColumnsAsync(conn, n, schema, v.Name),
                })));
                if (seqs.Count > 0)   // MariaDB sequences (CREATE SEQUENCE): only shown when the schema has some
                    node.Children.Add(Folder(NavKind.SequencesFolder, "Sequences", schema, seqs.Select(s => new NavNode(NavKind.Sequence, s.Name, schema, s.Name))));
                node.Children.Add(Folder(NavKind.ProceduresFolder, "Stored Procedures", schema, procs.Select(p => new NavNode(NavKind.Procedure, p.Name, schema, p.Name) { ToolTip = p.Comment })));
                node.Children.Add(Folder(NavKind.FunctionsFolder, "Functions", schema, funcs.Select(f => new NavNode(NavKind.Function, f.Name, schema, f.Name) { Detail = f.Returns, ToolTip = f.Comment })));
                if (info.Events.Count > 0)
                    node.Children.Add(Folder(NavKind.EventsFolder, "Events", schema, info.Events.Select(e => new NavNode(NavKind.Event, e, schema, e))));
            },
        };

    private static NavNode Folder(NavKind kind, string text, string schema, IEnumerable<NavNode> children, string? table = null)
    {
        var folder = new NavNode(kind, text, schema, table);
        foreach (var c in children) folder.Children.Add(c);
        if (folder.Children.Count == 0 && kind is not (NavKind.ColumnsFolder or NavKind.IndexesFolder or NavKind.ForeignKeysFolder or NavKind.TriggersFolder))
            folder.Children.Add(new NavNode(NavKind.Message, "(none)"));
        return folder;
    }

    private NavNode TableNode(ServerConnection conn, TableInfo t) =>
        new(NavKind.Table, t.Name, t.Schema, t.Name)
        {
            ToolTip = t.Comment,
            Loader = async node =>
            {
                var schema = await conn.Schemas.GetSchemaAsync(t.Schema);
                var table = schema.FindTable(t.Name) ?? t;
                node.Children.Add(Folder(NavKind.ColumnsFolder, "Columns", t.Schema, table.Columns.Select(ColumnNode), t.Name));
                var indexes = new NavNode(NavKind.IndexesFolder, "Indexes", t.Schema, t.Name)
                {
                    Loader = async n =>
                    {
                        foreach (var i in await conn.Schemas.GetIndexesAsync(t.Schema, t.Name))
                            n.Children.Add(new NavNode(NavKind.Index, i.Name, t.Schema, t.Name)
                            { Detail = (i.Unique ? "unique " : "") + string.Join(", ", i.Columns), IsKey = i.IsPrimary });
                    },
                };
                var fks = new NavNode(NavKind.ForeignKeysFolder, "Foreign Keys", t.Schema, t.Name)
                {
                    Loader = async n =>
                    {
                        foreach (var f in await conn.Schemas.GetForeignKeysAsync(t.Schema, t.Name))
                            n.Children.Add(new NavNode(NavKind.ForeignKey, f.Name, t.Schema, t.Name)
                            { Detail = $"→ {f.RefTable}({string.Join(", ", f.RefColumns)})" });
                    },
                };
                node.Children.Add(indexes);
                node.Children.Add(fks);
                var triggers = schema.Triggers.Where(tr => tr.Table.Equals(t.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                node.Children.Add(Folder(NavKind.TriggersFolder, "Triggers", t.Schema,
                    triggers.Select(tr => new NavNode(NavKind.Trigger, tr.Name, t.Schema, tr.Name) { Detail = $"{tr.Timing} {ObjectScript.TriggerEventDisplay(tr.Event)}" }), t.Name));
            },
        };

    private static NavNode ColumnNode(ColumnInfo c) =>
        new(NavKind.Column, c.Name) { Detail = c.ColumnType, IsKey = c.IsPrimaryKey, ToolTip = c.Comment };

    private static async Task LoadColumnsAsync(ServerConnection conn, NavNode node, string schema, string table)
    {
        var info = await conn.Schemas.GetSchemaAsync(schema);
        foreach (var c in info.FindTable(table)?.Columns ?? []) node.Children.Add(ColumnNode(c));
    }

    private static ObservableCollection<NavNode> BuildAdmin()
    {
        NavNode Page(string id, string text) => new(NavKind.AdminPage, text) { PageId = id };
        NavNode Section(string text, params NavNode[] pages)
        {
            var s = new NavNode(NavKind.AdminSection, text);
            foreach (var p in pages) s.Children.Add(p);
            s.IsExpanded = true;
            return s;
        }
        return
        [
            Section("MANAGEMENT",
                Page("status", "Server Status"),
                Page("connections", "Client Connections"),
                Page("users", "Users and Privileges"),
                Page("variables", "Status and System Variables"),
                Page("export", "Data Export"),
                Page("import", "Data Import/Restore"),
                Page("tableimport", "Table Data Import")),
            Section("INSTANCE",
                Page("service", "Startup / Shutdown"),
                Page("logs", "Server Logs"),
                Page("options", "Options File")),
            Section("SCHEMA TOOLS",
                Page("search", "Search Table Data"),
                Page("compare", "Compare Schemas"),
                Page("copy", "Copy Schema")),
            Section("PERFORMANCE",
                Page("performance", "Dashboard"),
                Page("reports", "Performance Reports"),
                Page("perfsetup", "Performance Schema Setup")),
        ];
    }

    // ---------------------------------------------------------------- actions

    [RelayCommand]
    private async Task Refresh()
    {
        if (SelectedConnection is not { } c) return;
        c.Schemas.InvalidateAll();
        await c.Schemas.RefreshSchemaListAsync();
    }

    /// <summary>Re-reads one schema (after DDL in an editor).</summary>
    public void RefreshSchema(ServerConnection conn, string schema)
    {
        conn.Schemas.Invalidate(schema);
        if (_trees.TryGetValue(conn, out var tree))
            foreach (var n in tree.Where(n => n.Text.Equals(schema, StringComparison.OrdinalIgnoreCase)))
                n.Reload();
    }

    [RelayCommand]
    private void Activate(NavNode? node)
    {
        if (node is null || SelectedConnection is not { } conn) return;
        switch (node.Kind)
        {
            case NavKind.Schema:
                _ = SetDefaultSchema(node);
                break;
            case NavKind.AdminPage:
                OpenAdmin(node.PageId!);
                break;
            case NavKind.Table or NavKind.View or NavKind.Column or NavKind.Procedure or NavKind.Function:
                _shell.EditorFor(conn).InsertAtCaret(SqlQuote.IdentifierIfNeeded(node.Text));
                break;
        }
    }

    public void OpenAdmin(string pageId)
    {
        if (SelectedConnection is not { } conn) return;
        AdminPages.Open(_shell, conn, pageId);
    }

    [RelayCommand]
    private async Task SetDefaultSchema(NavNode? node)
    {
        if (node?.Kind != NavKind.Schema || SelectedConnection is not { } conn) return;
        await _shell.EditorFor(conn).UseSchemaAsync(node.Schema);
    }

    [RelayCommand]
    private void SelectRows(NavNode? node)
    {
        if (node is null || SelectedConnection is not { } conn || node.Kind is not (NavKind.Table or NavKind.View or NavKind.Sequence)) return;
        var sql = $"SELECT * FROM {SqlQuote.Qualified(node.Schema, node.Table!)}";
        var editor = _shell.NewQuery(conn, sql + ";\n", node.Schema, node.Table);
        editor.IsScratch = true;
        editor.ExecuteAllCommand.Execute(null);
    }

    [RelayCommand]
    private async Task SendSelect(NavNode? node)
    {
        if (node?.Table is null || SelectedConnection is not { } conn) return;
        var info = await conn.Schemas.GetSchemaAsync(node.Schema);
        var cols = info.FindTable(node.Table)?.Columns.Select(c => SqlQuote.IdentifierIfNeeded(c.Name)).ToList() ?? ["*"];
        _shell.EditorFor(conn).InsertAtCaret($"SELECT {string.Join(", ", cols)}\nFROM {SqlQuote.Qualified(node.Schema, node.Table)};\n");
    }

    [RelayCommand]
    private async Task SendInsert(NavNode? node)
    {
        if (node?.Table is null || SelectedConnection is not { } conn) return;
        var info = await conn.Schemas.GetSchemaAsync(node.Schema);
        var cols = info.FindTable(node.Table)?.Columns.Where(c => !c.IsAutoIncrement).ToList() ?? [];
        _shell.EditorFor(conn).InsertAtCaret(
            $"INSERT INTO {SqlQuote.Qualified(node.Schema, node.Table)}\n({string.Join(", ", cols.Select(c => SqlQuote.IdentifierIfNeeded(c.Name)))})\n" +
            $"VALUES\n({string.Join(", ", cols.Select(c => $"<{{{c.Name}: {c.ColumnType}}}>"))});\n");
    }

    [RelayCommand]
    private async Task SendUpdate(NavNode? node)
    {
        if (node?.Table is null || SelectedConnection is not { } conn) return;
        var info = await conn.Schemas.GetSchemaAsync(node.Schema);
        var table = info.FindTable(node.Table);
        var cols = table?.Columns ?? [];
        var keys = cols.Where(c => c.IsPrimaryKey).ToList();
        _shell.EditorFor(conn).InsertAtCaret(
            $"UPDATE {SqlQuote.Qualified(node.Schema, node.Table)}\nSET\n" +
            string.Join(",\n", cols.Where(c => !c.IsPrimaryKey).Select(c => $"  {SqlQuote.IdentifierIfNeeded(c.Name)} = <{{{c.Name}}}>")) +
            $"\nWHERE {string.Join(" AND ", (keys.Count > 0 ? keys : cols.Take(1)).Select(c => $"{SqlQuote.IdentifierIfNeeded(c.Name)} = <{{{c.Name}}}>"))};\n");
    }

    [RelayCommand]
    private async Task SendCreate(NavNode? node)
    {
        if (node is null || SelectedConnection is not { } conn) return;
        var sql = await CreateStatementAsync(conn, node);
        if (sql.Length > 0) _shell.EditorFor(conn).InsertAtCaret(sql + ";\n");
    }

    [RelayCommand]
    private async Task CopyName(NavNode? node)
    {
        if (node is null) return;
        var name = node.Kind == NavKind.Schema || node.Table is null ? SqlQuote.IdentifierIfNeeded(node.Text) : SqlQuote.Qualified(node.Schema, node.Table);
        await App.CopyToClipboardAsync(name);
    }

    [RelayCommand]
    private async Task CopyCreate(NavNode? node)
    {
        if (node is null || SelectedConnection is not { } conn) return;
        var sql = await CreateStatementAsync(conn, node);
        if (sql.Length > 0) await App.CopyToClipboardAsync(sql + ";");
    }

    private async Task<string> CreateStatementAsync(ServerConnection conn, NavNode node)
    {
        var type = node.Kind switch
        {
            NavKind.Schema => "DATABASE",
            NavKind.Table => "TABLE",
            NavKind.View => "VIEW",
            NavKind.Procedure => "PROCEDURE",
            NavKind.Function => "FUNCTION",
            NavKind.Trigger => "TRIGGER",
            NavKind.Event => "EVENT",
            NavKind.Sequence => "SEQUENCE",
            _ => null,
        };
        if (type is null) return "";
        try
        {
            return type == "DATABASE"
                ? (await conn.Meta.QueryAsync($"SHOW CREATE DATABASE {SqlQuote.Identifier(node.Schema)}")) is [var row, ..] ? row[1] as string ?? "" : ""
                : await conn.Schemas.GetCreateStatementAsync(node.Schema, node.Table!, type);
        }
        catch (Exception e)
        {
            await _shell.Dialogs.ShowErrorAsync("Create Statement", e.Message);
            return "";
        }
    }

    [RelayCommand]
    private void AlterTable(NavNode? node)
    {
        if (node?.Kind != NavKind.Table || SelectedConnection is not { } conn) return;
        _shell.OpenOrActivate(t => t.Connection == conn && t.IsFor(node.Schema, node.Table!),
            () => new TableEditorViewModel(conn, _shell, node.Schema, node.Table));
    }

    [RelayCommand]
    private void CreateTable(NavNode? node)
    {
        if (SelectedConnection is not { } conn) return;
        var schema = node?.Schema is { Length: > 0 } s ? s : (_shell.ActiveDocument as SqlEditorViewModel)?.CurrentSchema ?? "";
        if (schema.Length == 0) return;
        _shell.OpenDocument(new TableEditorViewModel(conn, _shell, schema, null));
    }

    /// <summary>The row's info button: the inspector for tables and views, the Information panel otherwise.</summary>
    [RelayCommand]
    private void Info(NavNode? node)
    {
        if (node is null) return;
        if (node.Kind is NavKind.Table or NavKind.View) InspectTable(node);
        else SelectedNode = node;
    }

    /// <summary>The row's edit button: the table editor for tables, the CREATE OR REPLACE script in an SQL tab otherwise.</summary>
    [RelayCommand]
    private void EditObject(NavNode? node)
    {
        if (node is null || SelectedConnection is not { } conn) return;
        if (node.Kind == NavKind.Table)
        {
            AlterTable(node);
            return;
        }
        var type = node.Kind switch
        {
            NavKind.View => "VIEW",
            NavKind.Procedure => "PROCEDURE",
            NavKind.Function => "FUNCTION",
            NavKind.Trigger => "TRIGGER",
            NavKind.Event => "EVENT",
            _ => null,
        };
        if (type is null) return;
        _shell.OpenOrActivate(e => e.Connection == conn && e.IsFor(node.Schema, type, node.Table!),
            () => new ObjectEditorViewModel(conn, _shell, node.Schema, type, node.Table, null, savedEdited: false));
    }

    /// <summary>The run button of a routine: asks for its parameters, then runs it in a query tab of its own.</summary>
    [RelayCommand]
    private async Task RunRoutine(NavNode? node)
    {
        if (node?.Table is null || SelectedConnection is not { } conn || node.Kind is not (NavKind.Procedure or NavKind.Function)) return;
        var isFunction = node.Kind == NavKind.Function;
        try
        {
            // by type too: a procedure and a function can have the same name. Position 0 is what a function returns.
            var rows = await conn.Meta.QueryAsync(
                "SELECT PARAMETER_NAME, DTD_IDENTIFIER, PARAMETER_MODE FROM information_schema.PARAMETERS " +
                "WHERE SPECIFIC_SCHEMA = @s AND SPECIFIC_NAME = @n AND ROUTINE_TYPE = @t AND ORDINAL_POSITION > 0 ORDER BY ORDINAL_POSITION",
                default, ("@s", node.Schema), ("@n", node.Table), ("@t", isFunction ? "FUNCTION" : "PROCEDURE"));
            var parameters = rows.Select(r => new RoutineParameter(r[0]?.ToString() ?? "", r[1]?.ToString() ?? "", r[2]?.ToString() ?? "IN")).ToList();
            var w = new Views.RoutineRunWindow(node.Schema, node.Table, isFunction, parameters);
            if (!await _shell.Dialogs.ShowDialogAsync<bool>(w)) return;
            var editor = _shell.NewQuery(conn, RoutineCall.Script(node.Schema, node.Table, isFunction, parameters, w.Values), node.Schema, node.Table);
            editor.IsScratch = true;
            await editor.ExecuteAllCommand.ExecuteAsync(null);
        }
        catch (MySqlConnector.MySqlException e) { await _shell.Dialogs.ShowErrorAsync("Run " + node.Table, e.Message); }
    }

    /// <summary>A new view / routine / trigger / event in the object editor (from the folder's right-click menu).</summary>
    [RelayCommand]
    private void CreateObject(NavNode? node)
    {
        if (node is null || SelectedConnection is not { } conn) return;
        var type = node.Kind switch
        {
            NavKind.ViewsFolder or NavKind.View => "VIEW",
            NavKind.ProceduresFolder or NavKind.Procedure => "PROCEDURE",
            NavKind.FunctionsFolder or NavKind.Function => "FUNCTION",
            NavKind.EventsFolder or NavKind.Event => "EVENT",
            NavKind.TriggersFolder or NavKind.Table => "TRIGGER",
            _ => null,
        };
        if (type is null) return;
        OpenNewObject(conn, node.Schema, type, type == "TRIGGER" ? node.Table : null);
    }

    private void OpenNewObject(ServerConnection conn, string schema, string type, string? table = null)
    {
        var name = type == "TRIGGER" && table is not null ? $"{table}_before_insert" : "new_" + type.ToLowerInvariant();
        _shell.OpenDocument(new ObjectEditorViewModel(conn, _shell, schema, type, null, ObjectScript.Template(type, name, table), savedEdited: true));
    }

    /// <summary>
    /// The schema a "new …" button creates in: the one of the row selected in the navigator, else the SQL tab's
    /// default schema.
    /// </summary>
    public string? TargetSchema() =>
        SelectedNode is { Schema.Length: > 0 } n ? n.Schema
        : _shell.ActiveDocument is SqlEditorViewModel { CurrentSchema: { Length: > 0 } s } ? s : null;

    /// <summary>The toolbar's / + menu's new object buttons: SCHEMA, TABLE, VIEW, PROCEDURE, FUNCTION or EVENT.</summary>
    [RelayCommand]
    private async Task CreateNew(string? type)
    {
        if (SelectedConnection is not { } conn || type is null) return;
        if (type == "SCHEMA")
        {
            await CreateSchema();
            return;
        }
        if (TargetSchema() is not { } schema)
        {
            await _shell.Dialogs.ShowInfoAsync("New " + type.ToLowerInvariant(),
                "Select a schema in the Navigator first (or set a default schema), so the new object knows where to go.");
            return;
        }
        if (type == "TABLE") _shell.OpenDocument(new TableEditorViewModel(conn, _shell, schema, null));
        else OpenNewObject(conn, schema, type);
    }

    [RelayCommand]
    private void InspectTable(NavNode? node)
    {
        if (node?.Table is null || SelectedConnection is not { } conn || node.Kind is not (NavKind.Table or NavKind.View)) return;
        _shell.OpenOrActivate(t => t.Connection == conn && t.Schema == node.Schema && t.Table == node.Table,
            () => new TableInspectorViewModel(conn, _shell, node.Schema, node.Table));
    }

    [RelayCommand]
    private async Task CreateSchema()
    {
        if (SelectedConnection is not { } conn) return;
        try
        {
            var w = new Views.SchemaWindow(null, "utf8mb4", "", await conn.Schemas.GetCollationsAsync());
            if (!await _shell.Dialogs.ShowDialogAsync<bool>(w)) return;
            await RunDdlAsync(conn, $"CREATE DATABASE {SqlQuote.Identifier(w.SchemaName)} CHARACTER SET {w.Charset}" + (w.Collation.Length > 0 ? $" COLLATE {w.Collation}" : ""), null);
            await conn.Schemas.RefreshSchemaListAsync();
        }
        catch (MySqlConnector.MySqlException e) { await _shell.Dialogs.ShowErrorAsync("Create Schema", e.Message); }
    }

    /// <summary>The character set and collation new tables in the schema get.</summary>
    [RelayCommand]
    private async Task AlterSchema(NavNode? node)
    {
        if (node?.Kind != NavKind.Schema || SelectedConnection is not { } conn) return;
        try
        {
            var now = await conn.Meta.QueryAsync("SELECT DEFAULT_CHARACTER_SET_NAME, DEFAULT_COLLATION_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @s", default, ("@s", node.Schema));
            if (now.Count == 0) return;
            var (charset, collation) = (now[0][0] as string ?? "", now[0][1] as string ?? "");
            var w = new Views.SchemaWindow(node.Schema, charset, collation, await conn.Schemas.GetCollationsAsync());
            if (!await _shell.Dialogs.ShowDialogAsync<bool>(w) || (w.Charset == charset && w.Collation == collation)) return;
            var sql = $"ALTER DATABASE {SqlQuote.Identifier(node.Schema)} CHARACTER SET {w.Charset}" + (w.Collation.Length > 0 ? $" COLLATE {w.Collation}" : "");
            if (await _shell.Dialogs.ConfirmAsync("Alter Schema", $"Change {node.Schema} on {conn.Where}? Only tables made from now on are affected.", "Apply", sql + ";"))
                await RunDdlAsync(conn, sql, node.Schema);
        }
        catch (MySqlConnector.MySqlException e) { await _shell.Dialogs.ShowErrorAsync("Alter Schema", e.Message); }
    }

    [RelayCommand]
    private void SearchSchema(NavNode? node)
    {
        if (SelectedConnection is { } conn && AdminPages.Open(_shell, conn, "search") is DataSearchViewModel page && node?.Schema is { Length: > 0 } s) page.PickOnly(s);
    }

    [RelayCommand]
    private void CompareSchema(NavNode? node)
    {
        if (SelectedConnection is { } conn && AdminPages.Open(_shell, conn, "compare") is SchemaCompareViewModel page && node?.Schema is { Length: > 0 } s) (page.Source.Connection, page.Source.Schema) = (conn, s);
    }

    [RelayCommand]
    private void CopySchema(NavNode? node)
    {
        if (SelectedConnection is not { } conn || AdminPages.Open(_shell, conn, "copy") is not SchemaCopyViewModel { IsRunning: false } page || node?.Schema is not { Length: > 0 } s) return;
        (page.Source.Connection, page.Source.Schema, page.TargetName) = (conn, s, s + "_copy");
    }

    [RelayCommand]
    private async Task Drop(NavNode? node)
    {
        if (node is null || SelectedConnection is not { } conn) return;
        var (type, name) = node.Kind switch
        {
            NavKind.Schema => ("DATABASE", SqlQuote.Identifier(node.Schema)),
            NavKind.Table => ("TABLE", SqlQuote.Qualified(node.Schema, node.Table!)),
            NavKind.View => ("VIEW", SqlQuote.Qualified(node.Schema, node.Table!)),
            NavKind.Procedure => ("PROCEDURE", SqlQuote.Qualified(node.Schema, node.Table!)),
            NavKind.Function => ("FUNCTION", SqlQuote.Qualified(node.Schema, node.Table!)),
            NavKind.Trigger => ("TRIGGER", SqlQuote.Qualified(node.Schema, node.Table!)),
            NavKind.Event => ("EVENT", SqlQuote.Qualified(node.Schema, node.Table!)),
            NavKind.Sequence => ("SEQUENCE", SqlQuote.Qualified(node.Schema, node.Table!)),
            _ => ("", ""),
        };
        if (type.Length == 0) return;
        var sql = $"DROP {type} {name}";
        if (!await _shell.Dialogs.ConfirmAsync($"Drop {type.ToLowerInvariant()}", $"Drop {node.Text} on {conn.Where}?\n\nThis can't be undone.", "Drop", sql)) return;
        await RunDdlAsync(conn, sql, node.Kind == NavKind.Schema ? null : node.Schema);
        if (node.Kind == NavKind.Schema) await conn.Schemas.RefreshSchemaListAsync();
    }

    [RelayCommand]
    private async Task Truncate(NavNode? node)
    {
        if (node?.Kind != NavKind.Table || SelectedConnection is not { } conn) return;
        var sql = $"TRUNCATE TABLE {SqlQuote.Qualified(node.Schema, node.Table!)}";
        if (!await _shell.Dialogs.ConfirmAsync("Truncate table", $"Delete all rows of {node.Text} on {conn.Where}?\n\nThis can't be undone.", "Truncate", sql)) return;
        await RunDdlAsync(conn, sql, node.Schema);
    }

    [RelayCommand]
    private void DumpSchema(NavNode? node)
    {
        if (SelectedConnection is not { } conn) return;
        var page = AdminPages.Open(_shell, conn, "export") as DataExportViewModel;
        if (node?.Schema is { Length: > 0 } s) page?.SelectOnly(s);
    }

    [RelayCommand]
    private void TableDataImport(NavNode? node)
    {
        if (SelectedConnection is not { } conn) return;
        var table = node?.Kind == NavKind.Table ? node.Table : null;
        AdminPages.OpenTableImport(_shell, conn, node?.Schema is { Length: > 0 } s ? s : null, table);
    }

    [RelayCommand]
    private async Task TableDataExport(NavNode? node)
    {
        if (node?.Kind is not (NavKind.Table or NavKind.View) || SelectedConnection is not { } conn) return;
        var table = node.Table!;
        var path = await _shell.Dialogs.PickSaveFileAsync($"Export {table}", table + ".csv", ResultExporter.Filters);
        if (path is null) return;
        var entry = _shell.Output.Add(conn.Name, $"Export {node.Schema}.{table} to {path}", "Running…", OutputStatus.Running);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var rows = await _shell.RunExportAsync(conn, $"Export of {node.Schema}.{table} to {path}", ct => TableExporter.ExportAsync(conn, node.Schema, table, path, ct));
            entry.Status = OutputStatus.Ok;
            entry.Message = $"{rows:N0} row(s) exported";
        }
        catch (OperationCanceledException)
        {
            entry.Status = OutputStatus.Warning;
            entry.Message = "Stopped: nothing was exported";
        }
        catch (Exception e)
        {
            entry.Status = OutputStatus.Error;
            entry.Message = e.Message;
            await _shell.Dialogs.ShowErrorAsync("Table Data Export", e.Message);
        }
        entry.Duration = ValueFormatter.FormatDuration(sw.Elapsed);
    }

    private async Task RunDdlAsync(ServerConnection conn, string sql, string? schema)
    {
        var entry = _shell.Output.Add(conn.Name, sql, "Running…", OutputStatus.Running);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var n = await conn.Meta.ExecuteAsync(sql);
            entry.Status = OutputStatus.Ok;
            entry.Message = $"{n} row(s) affected";
            _shell.History.Add(conn.Name, sql);
            if (schema is not null) RefreshSchema(conn, schema);
        }
        catch (Exception e)
        {
            entry.Status = OutputStatus.Error;
            entry.Message = e.Message;
            await _shell.Dialogs.ShowErrorAsync("Error", e.Message);
        }
        entry.Duration = ValueFormatter.FormatDuration(sw.Elapsed);
    }
}
