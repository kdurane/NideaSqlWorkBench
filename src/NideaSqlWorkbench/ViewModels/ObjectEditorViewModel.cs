using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>
/// The editor for a view, procedure, function, trigger or event (as Workbench's): the plain CREATE statement in a
/// code editor, the name read from it as you type, and Apply, which shows the statements that will put it in place
/// (CREATE OR REPLACE, or a DROP first where needed) and runs them. Revert goes back to the server's version.
/// </summary>
public sealed partial class ObjectEditorViewModel : WorkbenchDocument, ISavedTab
{
    private readonly ServerConnection _connection;
    private readonly Shell _shell;
    private string _serverDdl = "";

    /// <param name="name">The object on the server, or null for a new one.</param>
    /// <param name="ddl">Text to start with (restored tab, new object); null reads it from the server.</param>
    /// <param name="savedEdited">The given text may differ from the server's (restored or new): it counts as edited.</param>
    public ObjectEditorViewModel(ServerConnection connection, Shell shell, string schema, string type, string? name, string? ddl, bool savedEdited)
    {
        _connection = connection;
        _shell = shell;
        Schema = schema;
        ObjectType = type;
        OriginalName = name;
        CanClose = true;
        Document = new TextDocument(ddl ?? "");
        Document.UndoStack.ClearAll();
        Document.TextChanged += (_, _) =>
        {
            IsDirty = Document.Text != _serverDdl;
            ParsedName = ObjectScript.ParseName(Document.Text, ObjectType) ?? "";
            UpdateTitle();
            _shell.AutoSaver?.MarkDirty(_connection);
        };
        ParsedName = ObjectScript.ParseName(Document.Text, type) ?? name ?? "";
        UpdateTitle();
        if (ddl is null && name is not null) _ = LoadAsync();
        else
        {
            IsDirty = savedEdited;
            if (name is not null) _ = LoadServerVersionAsync();
        }
    }

    public override ServerConnection Connection => _connection;
    public TextDocument Document { get; }
    public string Schema { get; }
    public string ObjectType { get; }
    public string? OriginalName { get; private set; }
    public Core.Completion.CompletionEngine Completion => _connection.Completion;
    public bool AutoCompletion => _shell.Settings.AutoCompletion;
    public bool IsFor(string schema, string type, string name) => Schema == schema && ObjectType == type && OriginalName == name;

    public string Kind => ObjectType switch
    {
        "VIEW" => "View",
        "PROCEDURE" => "Routine",
        "FUNCTION" => "Routine",
        "TRIGGER" => "Trigger",
        _ => "Event",
    };

    public string IconKey => ObjectType switch
    {
        "VIEW" => "Icon.View",
        "TRIGGER" => "Icon.Trigger",
        "EVENT" => "Icon.Event",
        "FUNCTION" => "Icon.Function",
        _ => "Icon.Procedure",
    };

    public string IconBrushKey => ObjectType == "VIEW" ? "IconViewBrush" : "IconRoutineBrush";

    [ObservableProperty]
    public partial string ParsedName { get; set; } = "";

    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool WordWrap { get; set; }

    public string NameNote => $"The name of the {ObjectType.ToLowerInvariant()} is read from the DDL statement as you type.";

    private void UpdateTitle() => Title = $"{(ParsedName.Length > 0 ? ParsedName : OriginalName ?? "new")} - {Kind}" + (IsDirty ? " *" : "");

    partial void OnIsDirtyChanged(bool value) => UpdateTitle();

    private async Task<string> ReadServerDdlAsync()
    {
        var create = await _connection.Schemas.GetCreateStatementAsync(Schema, OriginalName!, ObjectType);
        return ObjectScript.ForDisplay(create, ObjectType, Schema);
    }

    private async Task LoadAsync()
    {
        try
        {
            _serverDdl = await ReadServerDdlAsync();
            Document.Text = _serverDdl;
            Document.UndoStack.ClearAll();
            IsDirty = false;
        }
        catch (Exception e) { Error = e.Message; }
    }

    private async Task LoadServerVersionAsync()
    {
        try
        {
            _serverDdl = await ReadServerDdlAsync();
            IsDirty = Document.Text != _serverDdl;
        }
        catch (Exception) { /* gone from the server: Apply creates it again */ }
    }

    [RelayCommand]
    private async Task Revert()
    {
        if (OriginalName is null) return;
        if (IsDirty && !await _shell.Dialogs.ConfirmAsync("Revert", "Discard your changes and reload the definition from the server?", "Revert"))
            return;
        await LoadAsync();
    }

    [RelayCommand]
    private void Beautify()
    {
        var text = Document.Text;
        Document.Text = ObjectType == "VIEW" ? ObjectScript.Layout(text, "VIEW") : RoutineAware(text);
    }

    private static string RoutineAware(string ddl)
    {
        var begin = SqlLexer.Tokenize(ddl).FirstOrDefault(t => t.Kind == SqlTokenKind.Word && t.Text(ddl).Equals("BEGIN", StringComparison.OrdinalIgnoreCase));
        return begin.Length == 0 ? SqlFormatter.Format(ddl) : ddl[..begin.Start].TrimEnd() + "\n" + RoutineFormatter.Format(ddl[begin.Start..]);
    }

    private string? NewNameOrNull(string? name) => name is { Length: > 0 } && !name.Equals(OriginalName, StringComparison.Ordinal) ? name : null;

    private async Task<bool> ExistsAsync(string name)
    {
        var sql = ObjectType switch
        {
            "VIEW" => "SELECT 1 FROM information_schema.TABLES WHERE TABLE_SCHEMA = @s AND TABLE_NAME = @n",
            "TRIGGER" => "SELECT 1 FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = @s AND TRIGGER_NAME = @n",
            "EVENT" => "SELECT 1 FROM information_schema.EVENTS WHERE EVENT_SCHEMA = @s AND EVENT_NAME = @n",
            _ => $"SELECT 1 FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @s AND ROUTINE_NAME = @n AND ROUTINE_TYPE = '{ObjectType}'",
        };
        // renaming only the case (Foo to foo) finds the object itself
        if (name.Equals(OriginalName, StringComparison.OrdinalIgnoreCase) && (_connection.LowerCaseNames != 0 || ObjectType is "PROCEDURE" or "FUNCTION" or "EVENT")) return false;
        try { return await _connection.Meta.ScalarAsync(sql, default, ("@s", Schema), ("@n", name)) is not null; }
        catch (MySqlConnector.MySqlException) { return false; }
    }

    [RelayCommand]
    private async Task Apply()
    {
        Error = "";
        var statements = ObjectScript.ForApply(Document.Text, ObjectType, OriginalName, _connection.IsMariaDb);
        // CREATE OR REPLACE (or the DROP before it) would quietly take the place of another object of that name
        if (NewNameOrNull(ObjectScript.ParseName(Document.Text, ObjectType)) is { } taken && await ExistsAsync(taken) &&
            !await _shell.Dialogs.ConfirmAsync("Name in use", $"{Schema} already has a {ObjectType.ToLowerInvariant()} called {taken}. Applying this REPLACES it, and its definition is lost.", "Replace it"))
            return;
        // a rename drops the original: say so in words, not only in the SQL
        var newName = ObjectScript.ParseName(Document.Text, ObjectType);
        var message = ObjectScript.IsRename(ObjectType, OriginalName, newName)
            ? $"This RENAMES the {ObjectType.ToLowerInvariant()} {OriginalName} to {newName}: {newName} is created and {OriginalName} is dropped. " +
              "Anything that uses the old name will stop working.\n\nReview the SQL that will be run:"
            : "Review the SQL that will be run:";
        if (!await _shell.Dialogs.ConfirmAsync("Apply SQL Script to Database", message, "Apply", ObjectScript.AsScript(statements, Schema)))
            return;
        IsBusy = true;
        var entry = _shell.Output.Add(_connection.Name, $"Apply {ObjectType.ToLowerInvariant()} {ParsedName}", "Running…", OutputStatus.Running);
        try
        {
            await using var session = _connection.NewDetachedSession();
            await session.OpenAsync();
            await session.UseSchemaAsync(Schema);
            await KeepSqlModeAsync(session, ObjectType, Schema, OriginalName);
            foreach (var st in statements) await session.ExecuteAsync(st);
            OriginalName = ObjectScript.ParseName(Document.Text, ObjectType) ?? OriginalName;
            entry.Status = OutputStatus.Ok;
            entry.Message = "Applied";
            foreach (var st in statements) _shell.History.Add(_connection.Name, st);
            SqlEditorViewModel.Navigator?.RefreshSchema(_connection, Schema);
            _serverDdl = await ReadServerDdlAsync();
            Document.Text = _serverDdl;
            IsDirty = false;
        }
        catch (Exception e)
        {
            entry.Status = OutputStatus.Error;
            entry.Message = e.Message;
            Error = e.Message;
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// A routine, trigger or event keeps the sql_mode it was created with (and it changes what it does: || as concat,
    /// strictness): an edited one is created again under that mode, not this connection's. Events keep their time zone.
    /// </summary>
    internal static async Task KeepSqlModeAsync(Core.Db.DbSession session, string objectType, string schema, string? originalName)
    {
        if (originalName is null || objectType == "VIEW") return;
        try
        {
            var rows = await session.QueryAsync($"SHOW CREATE {objectType} {SqlQuote.Qualified(schema, originalName)}");
            if (rows.Count == 0 || rows[0][1] is not string mode) return;
            await session.ExecuteAsync($"SET SESSION sql_mode = {SqlQuote.String(mode)}");
            if (objectType == "EVENT" && rows[0][2] is string tz) await session.ExecuteAsync($"SET SESSION time_zone = {SqlQuote.String(tz)}");
        }
        catch (MySqlConnector.MySqlException) { /* gone from the server: created with the connection's mode */ }
    }

    [RelayCommand]
    private async Task SaveToFile()
    {
        var path = await _shell.Dialogs.PickSaveFileAsync("Save DDL", (ParsedName.Length > 0 ? ParsedName : "object") + ".sql", ("SQL", ["*.sql"]));
        if (path is null) return;
        var text = Document.Text + "\n";
        try { await Task.Run(() => Core.Text.TextFile.Write(path, text, Core.Text.FileEncoding.Utf8)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await _shell.Dialogs.ShowErrorAsync("Save DDL", e.Message); }
    }

    [RelayCommand]
    private async Task LoadFromFile()
    {
        var path = await _shell.Dialogs.PickOpenFileAsync("Load DDL", ("SQL", ["*.sql"]), ("All files", ["*"]));
        if (path is not null && await ScriptFiles.OpenAsync(_shell.Dialogs, path, "Load DDL") is { } script) Document.Text = script.Text.Trim();
    }

    public SavedTab ToSavedTab() => new()
    {
        Title = Title ?? "",
        Text = Document.Text,
        Schema = Schema,
        ObjectType = ObjectType,
        ObjectName = OriginalName,
        IsDirty = IsDirty,
    };

    public override async Task<bool> ConfirmCloseAsync()
    {
        if (!IsDirty || _shell.AutoSaver?.WillRestore(_connection) == true) return true;
        return await _shell.Dialogs.ConfirmAsync("Unapplied changes", $"{ParsedName} has changes that haven't been applied. Close and lose them?", "Close");
    }
}
