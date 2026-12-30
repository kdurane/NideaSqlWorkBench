using System.Collections.ObjectModel;
using System.Diagnostics;
using AvaloniaEdit.Document;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Core.Text;
using NideaSqlWorkbench.Services;
using MySqlConnector;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>What the editor view gives the view model: caret, selection, and marking statements.</summary>
public interface ISqlEditorView
{
    int CaretOffset { get; set; }
    int SelectionStart { get; }
    int SelectionLength { get; }
    void Select(int start, int length);
    void MarkError(int start, int length, string message);
    void ClearErrors();
    void FocusEditor();
}

/// <summary>
/// An SQL editor tab: the script, its own connection session (so a long query here doesn't hold up other tabs),
/// running all / the current statement / the selection, stop, explain, transactions, and the result tabs below.
/// </summary>
public sealed partial class SqlEditorViewModel : WorkbenchDocument, ISavedTab
{
    private readonly ServerConnection _connection;
    private readonly Shell _shell;
    private readonly Task _sessionReady;
    private DbSession? _session;
    private CancellationTokenSource? _runCts;
    private readonly DispatcherTimer _elapsedTimer;
    private readonly Stopwatch _runWatch = new();
    private int _resultNumber;
    private string _baseTitle;

    public SqlEditorViewModel(ServerConnection connection, Shell shell, string title, string? schema, string? text)
    {
        _connection = connection;
        _shell = shell;
        _baseTitle = title;
        Title = title;
        Document = new TextDocument(text ?? "");
        Document.UndoStack.ClearAll();
        Document.TextChanged += (_, _) =>
        {
            IsDirty = true;
            shell.AutoSaver?.MarkDirty(connection);
        };
        IsDirty = false;
        RowLimit = shell.Settings.RowLimit;
        ContinueOnError = shell.Settings.ContinueOnError;
        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _elapsedTimer.Tick += (_, _) => Elapsed = ValueFormatter.FormatDuration(_runWatch.Elapsed);
        _sessionReady = OpenSessionAsync(schema);
    }

    public override ServerConnection Connection => _connection;
    public TextDocument Document { get; }
    public ISqlEditorView? View { get; set; }
    public ShellSettings Settings => new(_shell.Settings);
    public Core.Completion.CompletionEngine Completion => _connection.Completion;

    public ObservableCollection<ResultSetViewModel> Results { get; } = [];

    /// <summary>Result tabs one run may open (Workbench's limit too): a script of a thousand SELECTs would take all the memory.</summary>
    public const int MaxResults = 50;

    /// <summary>The script file's encoding: saved the way it was opened.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EncodingText))]
    public partial FileEncoding Encoding { get; set; } = FileEncoding.Utf8;

    /// <summary>Shown in the toolbar when it isn't plain UTF-8.</summary>
    public string EncodingText => Encoding == FileEncoding.Utf8 ? "" : Encoding.DisplayName;

    public bool IsProduction => _connection.Profile.IsProduction;
    public IReadOnlyList<string> Schemas => _connection.Schemas.SchemaNames;

    public static IReadOnlyList<RowLimitOption> RowLimitOptions { get; } =
    [
        new(0, "Don't Limit"), new(10, "Limit to 10 rows"), new(50, "Limit to 50 rows"), new(100, "Limit to 100 rows"),
        new(200, "Limit to 200 rows"), new(500, "Limit to 500 rows"), new(1000, "Limit to 1000 rows"),
        new(2000, "Limit to 2000 rows"), new(5000, "Limit to 5000 rows"), new(10000, "Limit to 10000 rows"),
        new(50000, "Limit to 50000 rows"),
    ];

    [ObservableProperty]
    public partial ResultSetViewModel? SelectedResult { get; set; }

    [ObservableProperty]
    public partial string? CurrentSchema { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool IsConnecting { get; set; } = true;

    [ObservableProperty]
    public partial string Status { get; set; } = "Connecting…";

    [ObservableProperty]
    public partial string Elapsed { get; set; } = "";

    [ObservableProperty]
    public partial int RowLimit { get; set; }

    [ObservableProperty]
    public partial bool ContinueOnError { get; set; }

    [ObservableProperty]
    public partial bool AutoCommit { get; set; } = true;

    [ObservableProperty]
    public partial bool WordWrap { get; set; }

    /// <summary>Count what the server does for each statement (the results' Query Stats view).</summary>
    [ObservableProperty]
    public partial bool CollectStats { get; set; }

    [ObservableProperty]
    public partial string? FilePath { get; set; }

    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    [ObservableProperty]
    public partial bool ResultsVisible { get; set; }

    public RowLimitOption SelectedRowLimit
    {
        get => RowLimitOptions.FirstOrDefault(o => o.Value == RowLimit) ?? RowLimitOptions[6];
        set
        {
            if (value is null) return;
            RowLimit = value.Value;
            _shell.Settings.RowLimit = value.Value;
            _shell.Settings.Save();
            OnPropertyChanged();
        }
    }

    partial void OnIsDirtyChanged(bool value) => UpdateTitle();

    /// <summary>
    /// A throwaway query tab (Select Rows from the navigator): closing it never asks about its text, edited or not,
    /// as in Workbench. Saving it to a file makes it a normal tab.
    /// </summary>
    public bool IsScratch { get; set; }

    /// <summary>What the auto-save keeps of this tab.</summary>
    public SavedTab ToSavedTab() => new()
    {
        Title = _baseTitle,
        Text = Document.Text,
        FilePath = FilePath,
        IsDirty = FilePath is not null && IsDirty,
        FileHash = _disk?.Hash,
        Encoding = Encoding == FileEncoding.Utf8 ? null : Encoding.Name,
        Bom = Encoding.Bom,
        Generated = FilePath is null && !IsDirty,
        Scratch = IsScratch,
        Schema = CurrentSchema,
        Caret = View?.CaretOffset ?? _restoredCaret,
    };

    private int _restoredCaret;

    /// <summary>Puts back a tab saved by the auto-save.</summary>
    public void RestoreFrom(SavedTab tab)
    {
        FilePath = tab.FilePath;
        IsScratch = tab.Scratch;
        if (tab.Encoding is { } name) Encoding = new FileEncoding(name, tab.Bom);
        // untitled: edited unless the app wrote the text (saves from before Generated existed count as edited)
        IsDirty = tab.FilePath is null ? !tab.Generated : tab.IsDirty;
        _restoredCaret = Math.Clamp(tab.Caret, 0, Document.TextLength);
        if (tab.FilePath is not { } path) return;
        // unedited: the text was just read from the file. Edited: compare against the file as it was when saved, so
        // a change made while the app was closed is still noticed (older saves have no hash: take the file as it is)
        if (!IsDirty || tab.FileHash is null) _disk = FileStamp.Of(path, IsDirty ? null : Document.Text, Encoding);
        else _disk = new FileStamp(DateTime.MinValue, -1, tab.FileHash);
    }

    /// <summary>Caret position to put the view at when it first attaches (restored tabs).</summary>
    public int InitialCaret => _restoredCaret;
    partial void OnFilePathChanged(string? value) => UpdateTitle();

    private void UpdateTitle() => Title = (FilePath is null ? _baseTitle : Path.GetFileName(FilePath)) + (IsDirty && FilePath is not null ? " *" : "");

    private async Task OpenSessionAsync(string? schema)
    {
        try
        {
            _session = await _connection.CreateSessionAsync(schema);
            _session.SchemaChanged += s => Dispatcher.UIThread.Post(() => CurrentSchema = s);
            // a dropped connection reconnects by itself; only worth saying when something set up here went with it
            _session.Reconnected += lost =>
            {
                if (lost)
                    Dispatcher.UIThread.Post(() => _shell.Output.Add(_connection.Name, "Reconnect",
                        "The connection dropped and was reopened: variables, temporary tables, locks and any open transaction from earlier statements are gone.", OutputStatus.Warning));
            };
            CurrentSchema = _session.CurrentSchema;
            Status = $"Connected to {_connection.Name}";
            _shell.AutoSaver?.MarkDirty(_connection);
            if (_shell.Settings.SafeUpdates)
            {
                const string safe = "SET SESSION sql_safe_updates = 1";
                _session.SessionSetup.Add(safe);   // again after a reconnect
                await _session.ExecuteAsync(safe);
            }
        }
        catch (Exception e)
        {
            Status = "Not connected: " + e.Message;
            _shell.Output.Add(_connection.Name, "Open editor session", e.Message, OutputStatus.Error);
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private async Task<DbSession?> SessionAsync()
    {
        await _sessionReady;
        return _session;
    }

    // ---------------------------------------------------------------- running

    /// <summary>How this session reads '\' in strings (off under NO_BACKSLASH_ESCAPES), so statements split where the server would.</summary>
    public bool BackslashEscapes => !(_session?.NoBackslashEscapes ?? _connection.Profile.SqlMode.Contains("NO_BACKSLASH_ESCAPES", StringComparison.OrdinalIgnoreCase));

    /// <summary>Runs the selection, or the whole script if nothing is selected (Ctrl+Shift+Enter).</summary>
    [RelayCommand]
    private Task ExecuteAll()
    {
        var text = Document.Text;
        var offset = 0;
        if (View is { SelectionLength: > 0 } v)
        {
            offset = v.SelectionStart;
            text = text.Substring(v.SelectionStart, v.SelectionLength);
        }
        var statements = SqlScript.Split(text, BackslashEscapes).Select(s => s with { Start = s.Start + offset, End = s.End + offset }).ToList();
        return RunAsync(statements);
    }

    /// <summary>Runs the statement under the caret (Ctrl+Enter).</summary>
    [RelayCommand]
    private Task ExecuteCurrent()
    {
        if (View is { SelectionLength: > 0 }) return ExecuteAll();
        var caret = View?.CaretOffset ?? 0;
        var statement = SqlScript.StatementAt(Document.Text, caret, BackslashEscapes);
        if (statement is null) return Task.CompletedTask;
        View?.Select(statement.Start, statement.End - statement.Start);
        return RunAsync([statement]);
    }

    private ResultViewMode _nextView = ResultViewMode.Grid;

    /// <summary>Runs the selection or the whole script and shows the results as text.</summary>
    [RelayCommand]
    private Task ExecuteAllToText()
    {
        _nextView = ResultViewMode.Text;
        return ExecuteAll();
    }

    /// <summary>Runs the statement under the caret and shows the result a column per line (the mysql client's \G).</summary>
    [RelayCommand]
    private Task ExecuteCurrentVertical()
    {
        _nextView = ResultViewMode.Vertical;
        return ExecuteCurrent();
    }

    /// <summary>EXPLAIN for the statement under the caret: the plan table and the visual plan.</summary>
    [RelayCommand]
    private async Task Explain()
    {
        SqlStatement? statement;
        if (View is { SelectionLength: > 0 } v)
        {
            // one statement only: the server would run whatever followed the first ';' for real
            var selected = SqlScript.Split(Document.Text.Substring(v.SelectionStart, v.SelectionLength), BackslashEscapes);
            if (selected.Count > 1)
            {
                await _shell.Dialogs.ShowInfoAsync("Explain", $"The selection has {selected.Count} statements. Select one, or put the cursor in it.");
                return;
            }
            statement = selected.FirstOrDefault();
        }
        else statement = SqlScript.StatementAt(Document.Text, View?.CaretOffset ?? 0, BackslashEscapes);
        if (statement is null) return;
        if (statement.Verb is not ("SELECT" or "WITH" or "INSERT" or "REPLACE" or "UPDATE" or "DELETE" or "TABLE" or "VALUES"))
        {
            await _shell.Dialogs.ShowInfoAsync("Explain", "Only SELECT, INSERT, REPLACE, UPDATE and DELETE have an execution plan.");
            return;
        }
        if (await SessionAsync() is not { } session) return;
        var json = await session.QueryTableAsync("EXPLAIN FORMAT=JSON " + statement.Text);
        if (json.Error is not null)
        {
            _shell.Output.Add(_connection.Name, "EXPLAIN " + statement.Text, json.Error, OutputStatus.Error);
            return;
        }
        var plan = json.Rows.Count > 0 ? json.Rows[0][0] as string ?? "" : "";
        var table = await session.QueryTableAsync("EXPLAIN " + statement.Text);
        _shell.OpenDocument(new ExplainViewModel(_connection, statement.Text, plan, table));
    }

    /// <summary>Runs SQL that isn't in the script (maintenance commands...), showing its results here.</summary>
    public async Task RunTextAsync(string sql)
    {
        _shell.Activate(this);
        await RunAsync([.. SqlScript.Split(sql, BackslashEscapes).Select(s => s with { Start = -1, End = -1 })]);
    }

    [RelayCommand]
    private void Stop()
    {
        _runCts?.Cancel();
        Status = "Stopping…";
    }

    /// <summary>On a connection marked as production: dangerous statements are listed before anything runs.</summary>
    private async Task<bool> ConfirmProductionAsync(List<SqlStatement> statements)
    {
        var risky = statements.Select(s => (s.Text, Why: Dangerous.Why(s))).Where(s => s.Why is not null).ToList();
        return risky.Count == 0 || await _shell.Dialogs.ConfirmAsync("Production server",
            $"{_connection.Name} is marked as a PRODUCTION server. " + (risky.Count == 1 ? "This statement can't easily be undone:" : $"These {risky.Count} statements can't easily be undone:"),
            "Run on production", string.Join("\n\n", risky.Take(100).Select(s => $"-- {s.Why}\n{(s.Text.Length > 2000 ? s.Text[..2000] + "…" : s.Text)};")));
    }

    private async Task RunAsync(List<SqlStatement> statements)
    {
        var view = _nextView;
        _nextView = ResultViewMode.Grid;
        if (statements.Count == 0 || IsBusy) return;
        if (IsProduction && !await ConfirmProductionAsync(statements)) return;
        if (await SessionAsync() is not { } session)
        {
            await _shell.Dialogs.ShowErrorAsync("Not connected", Status);
            return;
        }

        View?.ClearErrors();
        session.CollectStats = CollectStats;
        IsBusy = true;
        _runCts = new CancellationTokenSource();
        _runWatch.Restart();
        _elapsedTimer.Start();
        Status = statements.Count == 1 ? "Running…" : $"Running {statements.Count} statements…";

        var newResults = new List<ResultSetViewModel>();
        var schemaBefore = session.CurrentSchema;
        var ddl = false;
        var errors = 0;
        var entries = new Dictionary<int, OutputEntry>();

        try
        {
            // one output line per statement, filled in as it finishes
            var current = 0;
            OutputEntry Entry(int i)
            {
                if (!entries.TryGetValue(i, out var e))
                    entries[i] = e = _shell.Output.Add(_connection.Name, statements[i].Text, "Running…", OutputStatus.Running);
                return e;
            }
            Entry(0);

            await session.ExecuteScriptAsync(statements, RowLimit, ContinueOnError, result =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    var st = statements[result.StatementIndex];
                    var e = Entry(result.StatementIndex);
                    e.Message = result.Summary;
                    e.Duration = result.HasResultSet
                        ? $"{ValueFormatter.FormatDuration(result.Duration)} / {ValueFormatter.FormatDuration(result.FetchDuration)}"
                        : ValueFormatter.FormatDuration(result.Duration);
                    e.Status = result.Error is not null ? (result.Cancelled ? OutputStatus.Warning : OutputStatus.Error)
                        : result.WarningCount > 0 ? OutputStatus.Warning : OutputStatus.Ok;
                    if (result.Warnings.Count > 0)
                        e.Message += " — " + string.Join("; ", result.Warnings.Take(3).Select(w => $"{w.Level} {w.Code}: {w.Message}"));
                    if (result.Error is not null)
                    {
                        errors++;
                        if (st.Start >= 0) View?.MarkError(st.Start, st.End - st.Start, result.Error);
                    }
                    if (result.HasResultSet && newResults.Count >= MaxResults)
                        e.Message += $" — not shown: a run opens at most {MaxResults} result tabs";
                    else if (result.HasResultSet)
                    {
                        var needsKey = EditableResult.NeedsTableKey(result);
                        var rs = new ResultSetViewModel(result, ++_resultNumber, session.CurrentSchema, ApplyChangesAsync, keyPending: needsKey)
                        {
                            WidthScope = _connection.Profile.Id,
                        };
                        if (view != ResultViewMode.Grid) rs.ShowAs(view);
                        newResults.Add(rs);
                        if (needsKey) _ = LoadTableKeyAsync(rs);
                    }
                    if (st.Verb is "CREATE" or "ALTER" or "DROP" or "RENAME" or "TRUNCATE")
                    {
                        ddl = true;
                        _connection.Meta.ForgetTableKeys();   // a key may have changed
                    }
                    if (result.StatementIndex + 1 < statements.Count && result.StatementIndex + 1 > current)
                    {
                        current = result.StatementIndex + 1;
                        Entry(current);
                    }
                });
                if (result.Error is null) _shell.History.Add(_connection.Name, statements[result.StatementIndex].Text);
            }, _runCts.Token);
        }
        catch (Exception e)
        {
            errors++;
            _shell.Output.Add(_connection.Name, "Run", e.Message, OutputStatus.Error);
            if (e is SessionLostException) await _shell.Dialogs.ShowErrorAsync("Nothing was run", e.Message);
        }
        finally
        {
            _elapsedTimer.Stop();
            Elapsed = ValueFormatter.FormatDuration(_runWatch.Elapsed);
            IsBusy = false;
        }

        // let the posted result callbacks run first
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        foreach (var e in entries.Values.Where(e => e.Status == OutputStatus.Running))
        {
            e.Status = OutputStatus.Info;
            e.Message = "Not run";
        }

        if (newResults.Count > 0)
        {
            // results that are pinned or still have unsaved edits stay; others are replaced
            foreach (var old in Results.Where(r => !r.HasChanges && !r.IsPinned).ToList()) Results.Remove(old);
            foreach (var r in newResults) Results.Add(r);
            SelectedResult = newResults[0];
            ResultsVisible = true;
        }
        Status = errors > 0 ? $"{errors} error(s)" : _runCts.IsCancellationRequested ? "Cancelled" : $"Done in {Elapsed}";
        CurrentSchema = session.CurrentSchema;
        if (ddl && session.CurrentSchema is { } s) Navigator?.RefreshSchema(_connection, s);
        if (ddl || session.CurrentSchema != schemaBefore) _ = _connection.Schemas.RefreshSchemaListAsync();
        if (CurrentSchema is { Length: > 0 } cs && _connection.Profile.LastSchema != cs)
        {
            _connection.Profile.LastSchema = cs;
            if (_shell.Connections.Store.Find(_connection.Profile.Id) is not null) _shell.Connections.Store.AddOrUpdate(_connection.Profile);
        }
    }

    /// <summary>Set by App: the navigator refreshes a schema after DDL.</summary>
    public static NavigatorViewModel? Navigator { get; set; }

    public async Task UseSchemaAsync(string schema)
    {
        if (await SessionAsync() is not { } session) return;
        try
        {
            await session.UseSchemaAsync(schema);
            CurrentSchema = session.CurrentSchema;
            _shell.Output.Add(_connection.Name, $"USE {SqlQuote.Identifier(schema)}", "Default schema set", OutputStatus.Ok);
        }
        catch (Exception e)
        {
            _shell.Output.Add(_connection.Name, $"USE {schema}", e.Message, OutputStatus.Error);
        }
    }

    partial void OnCurrentSchemaChanged(string? value)
    {
        _shell.AutoSaver?.MarkDirty(_connection);
        if (value is { Length: > 0 } && _session is { } s && s.CurrentSchema != value && !IsBusy)
            _ = UseSchemaAsync(value);
    }

    partial void OnAutoCommitChanged(bool value) => _ = SetAutoCommitAsync(value);

    private async Task SetAutoCommitAsync(bool on)
    {
        if (await SessionAsync() is not { } session) return;
        // kept for a reconnect, so the session matches the toolbar
        session.SessionSetup.RemoveAll(s => s.StartsWith("SET autocommit", StringComparison.Ordinal));
        if (!on) session.SessionSetup.Add("SET autocommit = 0");
        await RunSimpleAsync(session, $"SET autocommit = {(on ? 1 : 0)}", needsState: false);
    }

    [RelayCommand]
    private async Task Commit()
    {
        if (await SessionAsync() is { } session) await RunSimpleAsync(session, "COMMIT");
    }

    [RelayCommand]
    private async Task Rollback()
    {
        if (await SessionAsync() is { } session) await RunSimpleAsync(session, "ROLLBACK");
    }

    private async Task RunSimpleAsync(DbSession session, string sql, bool needsState = true)
    {
        try
        {
            _lastSimpleFailed = true;
            await session.ExecuteForUserAsync(sql, needsState);
            _lastSimpleFailed = false;
            _shell.Output.Add(_connection.Name, sql, "OK", OutputStatus.Ok);
        }
        catch (Exception e)
        {
            _shell.Output.Add(_connection.Name, sql, e.Message, OutputStatus.Error);
            if (e is SessionLostException) await _shell.Dialogs.ShowErrorAsync($"{sql} wasn't run", e.Message);
        }
    }

    /// <summary>
    /// Looks up the key of the table a result comes from, on the metadata session (a query on the editor's own session
    /// would reset FOUND_ROWS() for the user's next statement), then lets the grid be edited if the whole key is there.
    /// </summary>
    private async Task LoadTableKeyAsync(ResultSetViewModel result)
    {
        var data = result.Data;
        try
        {
            var key = await _connection.Meta.GetTableKeyAsync(data.Schema, data.Table!);
            Dispatcher.UIThread.Post(() => data.SetTableKey(key));
        }
        catch (Exception e)
        {
            Dispatcher.UIThread.Post(() => data.SetTableKeyFailed(e.Message));
        }
    }

    /// <summary>Saves a result tab's edits: shows the statements, then runs them in one transaction.</summary>
    private async Task ApplyChangesAsync(ResultSetViewModel result)
    {
        var changes = result.Data.GenerateChanges();
        if (changes.Count == 0 || await SessionAsync() is not { } session) return;
        // what's typed from here on wouldn't be in these statements, yet would count as saved with them
        result.Data.IsSaving = true;
        try { await ApplyChangesAsync(result, changes, session); }
        finally { result.Data.IsSaving = false; }
    }

    private async Task ApplyChangesAsync(ResultSetViewModel result, List<EditableResult.Change> changes, DbSession session)
    {
        var script = string.Join(";\n", changes.Select(c => c.Sql)) + ";";
        // MyISAM, Aria, MEMORY...: a ROLLBACK doesn't undo what already ran there, so a failure part way leaves part saved
        var engine = await NonTransactionalEngineAsync(session, result.Data.Schema, result.Data.Table!);
        var prompt = engine is null
            ? "Review the statements that will save your changes:"
            : $"Review the statements that will save your changes.\n{result.Data.Table} uses {engine}, which can't roll back: if a statement fails, the ones before it stay saved.";
        if (!await _shell.Dialogs.ConfirmAsync("Apply SQL Script to Database", prompt, "Apply", script))
            return;
        var saved = result.Data.Rows.Where(r => r.Inserted || r.IsModified).ToList();
        var insertIds = new List<long>();
        var inUserTransaction = false;
        var ran = 0;   // statements that succeeded (what stays saved on a non-transactional table)
        var entry = _shell.Output.Add(_connection.Name, $"Apply changes to {result.Data.Table}", "Running…", OutputStatus.Running);
        try
        {
            await session.WithConnectionAsync(async conn =>
            {
                async Task Exec(string sql)
                {
                    await using var c = new MySqlCommand(sql, conn);
                    await c.ExecuteNonQueryAsync();
                }
                // A transaction the user started here (START TRANSACTION, or autocommit off with changes made) must not
                // be committed behind their back, which starting our own would do: the edits join it under a savepoint
                // (undone alone if one fails), and the user's COMMIT keeps them. With autocommit off that holds even with
                // none open yet: the edits open one.
                try
                {
                    await using var probe = new MySqlCommand("SELECT @@in_transaction OR NOT @@autocommit", conn);   // MariaDB only
                    inUserTransaction = Convert.ToInt64(await probe.ExecuteScalarAsync() ?? 0) == 1;
                }
                catch (MySqlException) { inUserTransaction = !AutoCommit; }
                await Exec(inUserTransaction ? "SAVEPOINT nidea_apply" : "START TRANSACTION");
                try
                {
                    foreach (var change in changes)
                    {
                        await using var cmd = new MySqlCommand(change.Sql, conn);
                        if (await cmd.ExecuteNonQueryAsync() == 0 && change.RowExistsSql is not null)
                        {
                            // nothing affected: fine if the row already had these values, not if it's gone (its key changed or it was deleted)
                            await using var check = new MySqlCommand(change.RowExistsSql, conn);
                            if (await check.ExecuteScalarAsync() is null)
                                throw new InvalidOperationException($"The row wasn't found (changed or deleted since it was read?):\n{change.Sql}");
                        }
                        if (change.IsInsert) insertIds.Add(cmd.LastInsertedId);
                        ran++;
                    }
                    await Exec(inUserTransaction ? "RELEASE SAVEPOINT nidea_apply" : "COMMIT");
                }
                catch
                {
                    try { await Exec(inUserTransaction ? "ROLLBACK TO SAVEPOINT nidea_apply" : "ROLLBACK"); } catch { /* connection gone: the server rolls back */ }
                    throw;
                }
                return 0;
            });
            result.Data.AcceptChanges(insertIds);
            entry.Status = inUserTransaction ? OutputStatus.Warning : OutputStatus.Ok;
            entry.Message = inUserTransaction
                ? $"{changes.Count} statement(s) applied inside your open transaction: COMMIT to keep them, ROLLBACK undoes them"
                : $"{changes.Count} statement(s) applied";
            foreach (var c in changes) _shell.History.Add(_connection.Name, c.Sql);
        }
        catch (Exception e)
        {
            entry.Status = OutputStatus.Error;
            entry.Message = e.Message;
            var what = engine is null || ran == 0
                ? "Nothing was saved (the changes were rolled back)."
                : $"{ran} of {changes.Count} statement(s) ran before the error and stay saved: {engine} can't roll back. " +
                  "Re-run the query to see the table as it is now before applying again.";
            await _shell.Dialogs.ShowErrorAsync("Apply failed", $"{what}\n\n{ServerErrors.Describe(e)}");
            return;
        }

        // show what the server stored (defaults, timestamps, rounding); the save itself already succeeded
        try { await session.WithConnectionAsync(async conn => { await result.Data.RefreshRowsAsync(conn, saved); return 0; }); }
        catch (Exception e) { _shell.Output.Add(_connection.Name, $"Re-read saved rows of {result.Data.Table}", e.Message, OutputStatus.Warning); }
    }

    /// <summary>The table's engine if it can't roll back (MyISAM, Aria, MEMORY...), null if it can or that's unknown.</summary>
    private static async Task<string?> NonTransactionalEngineAsync(DbSession session, string schema, string table)
    {
        var q = await session.QueryTableAsync(
            "SELECT t.ENGINE FROM information_schema.TABLES t JOIN information_schema.ENGINES e ON e.ENGINE = t.ENGINE " +
            $"WHERE t.TABLE_SCHEMA = {SqlQuote.String(schema)} AND t.TABLE_NAME = {SqlQuote.String(table)} AND e.TRANSACTIONS <> 'YES'");
        return q.Error is null && q.Rows.Count > 0 ? q.Rows[0][0] as string : null;
    }

    [RelayCommand]
    private Task CloseResult(ResultSetViewModel? result) => CloseResultsAsync(result is null ? [] : [result]);

    [RelayCommand]
    private Task CloseOtherResults(ResultSetViewModel? result) => CloseResultsAsync([.. Results.Where(r => r != result && !r.IsPinned)]);

    [RelayCommand]
    private Task CloseAllResults() => CloseResultsAsync([.. Results.Where(r => !r.IsPinned)]);

    private async Task CloseResultsAsync(List<ResultSetViewModel> close)
    {
        var edited = close.Count(r => r.HasChanges);
        if (edited > 0 && !await _shell.Dialogs.ConfirmAsync("Unsaved edits",
                edited == 1 ? $"{close.First(r => r.HasChanges).Title} has edits that haven't been applied. Close and lose them?" : $"{edited} results have edits that haven't been applied. Close and lose them?", "Close"))
            return;
        foreach (var r in close) Results.Remove(r);
        if (Results.Count == 0) ResultsVisible = false;
    }

    [RelayCommand]
    private async Task RenameResult(ResultSetViewModel? result)
    {
        if (result is not null && await _shell.Dialogs.PromptAsync("Rename Result", "Name for the tab (empty: its number):", result.Title) is { } name)
            result.Name = name.Trim() == $"Result {result.Number}" ? "" : name.Trim();
    }

    [RelayCommand]
    private Task Help() => _shell.Help?.ShowForAsync(Document.Text, View?.CaretOffset ?? 0, activate: true) ?? Task.CompletedTask;

    /// <summary>The caret moved and stopped: the Help panel may be following it.</summary>
    public void CaretSettled()
    {
        if (_shell.Help is { FollowCaret: true } help) _ = help.ShowForAsync(Document.Text, View?.CaretOffset ?? 0, activate: false);
    }

    /// <summary>Keeps the selection (or the statement under the caret) as a snippet.</summary>
    [RelayCommand]
    private Task SaveSnippet()
    {
        var sql = View is { SelectionLength: > 0 } v ? Document.GetText(v.SelectionStart, v.SelectionLength)
            : SqlScript.StatementAt(Document.Text, View?.CaretOffset ?? 0, BackslashEscapes)?.Text is { } s ? s + ";\n" : "";
        return _shell.Snippets?.AddAsync(sql) ?? Task.CompletedTask;
    }

    /// <summary>Checks this server's grammar as the user types; null until connected.</summary>
    public SyntaxChecker? Syntax => IsConnecting || _session is null ? null : _connection.Syntax;

    [RelayCommand]
    private void ToggleResults() => ResultsVisible = !ResultsVisible;

    // ---------------------------------------------------------------- text

    /// <param name="caretIn">Where in the inserted text to leave the caret (default: after it).</param>
    public void InsertAtCaret(string text, int? caretIn = null)
    {
        var caret = Math.Clamp(View?.CaretOffset ?? Document.TextLength, 0, Document.TextLength);
        Document.Insert(caret, text);
        View?.CaretOffset = caret + (caretIn ?? text.Length);
        _shell.Activate(this);
        View?.FocusEditor();
    }

    [RelayCommand]
    private void Beautify()
    {
        var hasSel = View is { SelectionLength: > 0 };
        var start = hasSel ? View!.SelectionStart : 0;
        var length = hasSel ? View!.SelectionLength : Document.TextLength;
        var formatted = SqlFormatter.Format(Document.GetText(start, length), _shell.Settings.UpperCaseKeywords);
        Document.Replace(start, length, formatted);
    }

    [RelayCommand]
    private async Task OpenFile()
    {
        var path = await _shell.Dialogs.PickOpenFileAsync("Open SQL Script", ("SQL scripts", ["*.sql"]), ("All files", ["*"]));
        if (path is null) return;
        if (await ScriptFiles.OpenAsync(_shell.Dialogs, path) is not { } script) return;
        var (text, encoding) = script;
        if (Document.TextLength == 0 && FilePath is null)
        {
            Document.Text = text;
            SetFile(path, text, encoding);
        }
        else _shell.NewQuery(_connection, text, CurrentSchema).SetFile(path, text, encoding);
    }

    /// <summary>The tab now shows <paramref name="path"/>, whose contents are <paramref name="text"/> (just read or written).</summary>
    public void SetFile(string path, string text, FileEncoding encoding)
    {
        Encoding = encoding;
        FilePath = path;
        IsDirty = false;
        _disk = FileStamp.Of(path, text, encoding);
    }

    /// <summary>The file as this tab last read or wrote it: to notice when something else changes it.</summary>
    private FileStamp? _disk;
    private bool _checkingFile;

    private sealed record FileStamp(DateTime WriteUtc, long Length, string Hash)
    {
        public static readonly FileStamp Missing = new(DateTime.MinValue, -1, "");

        public bool Matches(FileInfo f) => f.Exists ? f.LastWriteTimeUtc == WriteUtc && f.Length == Length : Length < 0 && Hash == "";

        /// <summary>The file now; <paramref name="text"/> is its contents when already known (null: read it).</summary>
        public static FileStamp Of(string path, string? text, FileEncoding encoding)
        {
            try
            {
                var f = new FileInfo(path);
                if (!f.Exists) return Missing;
                return new FileStamp(f.LastWriteTimeUtc, f.Length, HashOf(text ?? ScriptFiles.Read(path, encoding).Text));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Missing; }
        }

        public static string HashOf(string text) =>
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>
    /// Has the file been changed (or deleted) by something else since this tab read or wrote it? Offers to reload it,
    /// as Workbench does. Called when the tab or the window comes to the front; asks once per change.
    /// </summary>
    public async Task CheckFileChangedAsync()
    {
        if (FilePath is not { } path || _checkingFile) return;
        var info = new FileInfo(path);
        if (_disk is { } known && known.Matches(info)) return;
        _checkingFile = true;
        try
        {
            var name = Path.GetFileName(path);
            if (!info.Exists)
            {
                if (_disk != FileStamp.Missing)   // say so once
                {
                    _disk = FileStamp.Missing;
                    IsDirty = true;   // the text now exists only here
                    _shell.Output.Add(_connection.Name, "File changed", $"{path} has been deleted or moved. The tab keeps its text: save it to write the file again.", OutputStatus.Warning);
                }
                return;
            }
            ScriptText file;
            try { file = await Task.Run(() => ScriptFiles.Read(path, Encoding)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }   // mid-write: try next time
            var text = file.Text;
            var stamp = new FileStamp(info.LastWriteTimeUtc, info.Length, FileStamp.HashOf(text));
            var previous = _disk;
            _disk = stamp;   // before asking: the dialog takes the focus away and gives it back
            if (previous is null || previous.Hash == stamp.Hash) return;   // first look, or only touched
            if (!IsDirty && Document.Text == text) return;
            var reload = await _shell.Dialogs.ConfirmAsync("File changed",
                IsDirty
                    ? $"{name} has been changed outside Nidea SQL Workbench, and this tab has edits that aren't saved. Reload the file and lose the edits?"
                    : $"{name} has been changed outside Nidea SQL Workbench. Reload it?",
                "Reload", path);
            if (!reload)
            {
                IsDirty = true;   // the tab no longer matches the file
                return;
            }
            // the file may have changed again while the question was up
            if (!_disk.Matches(new FileInfo(path)))
            {
                try { file = await Task.Run(() => ScriptFiles.Read(path, Encoding)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            var caret = View?.CaretOffset ?? 0;
            Document.Text = file.Text;   // one undo step: Ctrl+Z gets the old text back
            SetFile(path, file.Text, file.Encoding);
            if (View is { } v) v.CaretOffset = Math.Min(caret, Document.TextLength);
        }
        finally
        {
            _checkingFile = false;
        }
    }

    [RelayCommand]
    private async Task Save()
    {
        if (FilePath is null)
        {
            await SaveAs();
            return;
        }
        // don't silently overwrite changes something else made since this tab read the file
        var path = FilePath;
        if (_disk is { } known && !known.Matches(new FileInfo(path)))
        {
            var now = FileStamp.Of(path, null, Encoding);
            if (now.Hash != known.Hash && now.Length >= 0 &&
                !await _shell.Dialogs.ConfirmAsync("File changed", $"{Path.GetFileName(path)} has been changed outside Nidea SQL Workbench since it was opened. Overwrite it with this tab's text?", "Overwrite", path))
                return;
        }
        await WriteAsync(path);
    }

    private async Task<bool> WriteAsync(string path)
    {
        try
        {
            var text = Document.Text;
            var encoding = Encoding;
            if (!encoding.CanEncode(text))
            {
                if (!await _shell.Dialogs.ConfirmAsync("Save SQL Script",
                        $"The text has characters that {encoding.DisplayName}, the file's encoding, doesn't have. Save it as UTF-8 instead?", "Save as UTF-8"))
                    return false;
                encoding = FileEncoding.Utf8;
            }
            await Task.Run(() => TextFile.Write(path, text, encoding));
            SetFile(path, text, encoding);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _shell.Dialogs.ShowErrorAsync("Save SQL Script", $"Couldn't save {path}:\n{e.Message}");
            return false;
        }
    }

    [RelayCommand]
    private async Task SaveAs()
    {
        var path = await _shell.Dialogs.PickSaveFileAsync("Save SQL Script", (FilePath is null ? _baseTitle : Path.GetFileName(FilePath)) + ".sql", ("SQL scripts", ["*.sql"]));
        if (path is not null) await WriteAsync(path);
    }

    public override async Task<bool> ConfirmCloseAsync()
    {
        if (IsBusy && !await _shell.Dialogs.ConfirmAsync("Query running", "A query is still running in this tab. Stop it and close?", "Stop and close"))
            return false;
        // on exit / disconnect the auto-save keeps the text for next time, so don't ask then
        var kept = _shell.AutoSaver?.WillRestore(_connection) == true;
        if (FilePath is not null && IsDirty && !kept &&
            !await _shell.Dialogs.ConfirmAsync("Unsaved changes", $"{Path.GetFileName(FilePath)} has unsaved changes. Close without saving?", "Close without saving"))
            return false;
        // an untitled tab's text exists nowhere else: closing it on its own would lose it (unless the app wrote it and
        // it hasn't been touched since, or it's a throwaway Select Rows tab)
        if (FilePath is null && IsDirty && !IsScratch && Document.TextLength > 0 && !string.IsNullOrWhiteSpace(Document.Text) && !kept &&
            !await _shell.Dialogs.ConfirmAsync("Close tab", $"{_baseTitle} has text that isn't saved to a file. Close it and lose the text?", "Close"))
            return false;
        if (Results.Any(r => r.HasChanges) &&
            !await _shell.Dialogs.ConfirmAsync("Unsaved edits", "A result has edits that haven't been applied. Close and lose them?", "Close"))
            return false;
        return await ConfirmTransactionAsync();
    }

    /// <summary>An open transaction is rolled back by the server when the tab's connection closes: commit it, or let it go?</summary>
    private async Task<bool> ConfirmTransactionAsync()
    {
        if (IsBusy || _session is not { InTransaction: true } session) return true;   // stopping a running query: asked already
        var answer = await _shell.Dialogs.ChooseAsync("Open transaction",
            $"{Title} has a transaction open on {_connection.Name}. Closing it rolls back every change made in it.", "Commit and close", "Roll back and close");
        if (answer is not { } a) return false;
        await RunSimpleAsync(session, a == 0 ? "COMMIT" : "ROLLBACK");
        // a COMMIT that failed (said already) keeps the tab open; after a failed ROLLBACK the server does it anyway
        return a == 1 || !_lastSimpleFailed;
    }

    private bool _lastSimpleFailed;

    public override void Closed()
    {
        _runCts?.Cancel();
        _elapsedTimer.Stop();
        if (_session is { } s) _ = _connection.CloseSessionAsync(s);
    }
}

public sealed record RowLimitOption(int Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Editor settings the view reads.</summary>
public sealed record ShellSettings(AppSettings App);
