using System.Reflection;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>One part's server connection, scratch schema, and an app shell with fake dialogs and keyring.</summary>
internal sealed class CheckContext : IDisposable
{
    public const string Prefix = "nsw_check_";
    private readonly DbSession _db;

    public CheckContext(int port, string part)
    {
        Schema = Prefix + part.Replace('-', '_');
        Folder = Directory.CreateTempSubdirectory("nsw-check-").FullName;
        AppPaths.DataFolder = Path.Combine(Folder, "data");   // never the user's own settings and history
        Dialogs = FakeDialogs.Create(out var service);
        if (part.StartsWith("ui-")) UiChecks.StartApp(service);
        else AppBuilder.Configure<Application>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        Profile = new ConnectionProfile { Name = "check", Port = port, User = "root", LastSchema = Schema };
        Endpoint = new DbEndpoint(Profile, Environment.GetEnvironmentVariable("NSW_CHECK_PASSWORD") ?? "wbtest");
        _db = Endpoint.NewSession();
        Await(Task.Run(OpenAsync));
        CleanUp();
        Sql($"CREATE DATABASE {Schema}");
        Sql($"USE {Schema}");

        var settings = new AppSettings();
        var connections = new ConnectionManager(new ConnectionStore(), new NoSecrets(), service, settings);
        var factory = new DockFactory();
        factory.InitLayout(factory.CreateLayout());
        Shell = new Shell(factory, connections, new OutputViewModel(), new HistoryService(), settings, service);
        Connection = new ServerConnection(Profile, Endpoint.Password, settings);
        Await(Connection.OpenAsync());
    }

    public string Schema { get; }
    /// <summary>A second schema to restore into.</summary>
    public string Other => Schema + "_2";
    public string Folder { get; }
    public ConnectionProfile Profile { get; }
    public DbEndpoint Endpoint { get; }
    public ServerConnection Connection { get; }
    public Shell Shell { get; }
    public FakeDialogs Dialogs { get; }
    public int Failed { get; private set; }

    // a container just started takes a while to accept connections
    private async Task OpenAsync()
    {
        for (var tries = 0; ; tries++)
        {
            try { await _db.OpenAsync(); return; }
            catch (MySqlConnector.MySqlException) when (tries < 40) { await Task.Delay(500); }
        }
    }

    public void Check(string what, bool ok, object? got = null)
    {
        if (!ok) Failed++;
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}{(ok ? "" : $"\n         got: {got}")}");
    }

    public void Same(string what, string expected, string got) => Check(what, expected == got, $"{got}\n    expected: {expected}");

    // ---- the server, on a session of its own

    public void Sql(string sql) => Await(Task.Run(() => _db.ExecuteAsync(sql)));
    public string Value(string sql) => Await(Task.Run(() => _db.ScalarAsync(sql)))?.ToString() ?? "NULL";
    public List<object?[]> Rows(string sql) => Await(Task.Run(() => _db.QueryAsync(sql)));

    /// <summary>Runs a statement, returning the error (or "").</summary>
    public string Try(string sql)
    {
        try { Sql(sql); return ""; }
        catch (MySqlConnector.MySqlException e) { return e.Message; }
    }

    /// <summary>A result as the SQL editor gets it, with its table's key looked up.</summary>
    public QueryResult Query(string sql) => Await(Task.Run(async () =>
    {
        QueryResult? result = null;
        await _db.ExecuteScriptAsync(SqlScript.Split(sql), 0, false, r => result = r, default);
        if (result!.Error is not null) throw new InvalidOperationException(result.Error);
        if (EditableResult.NeedsTableKey(result)) result.TableKey = await _db.GetTableKeyAsync(Schema, result.SingleTable!);
        return result;
    }));

    /// <summary>After the part restarted the server.</summary>
    public void Reconnect() => Await(Task.Run(OpenAsync));

    // ---- the UI thread

    public static void Pump(int milliseconds = 20)
    {
        var frame = new DispatcherFrame();
        DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(milliseconds));
        Dispatcher.UIThread.PushFrame(frame);
    }

    public static void PumpUntil(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++) Pump(10);
        if (!done()) throw new TimeoutException("Nothing happened in 5 seconds.");
    }

    public static void Await(Task task)
    {
        while (!task.IsCompleted) Pump(2);
        task.GetAwaiter().GetResult();
    }

    public static T Await<T>(Task<T> task)
    {
        Await((Task)task);
        return task.Result;
    }

    // ---- connections that drop

    public static DbSession SessionOf(SqlEditorViewModel editor) => (DbSession)Field(typeof(SqlEditorViewModel), "_session").GetValue(editor)!;

    /// <summary>Kills the editor's connection, as if it had then sat idle long enough to be checked.</summary>
    public void Drop(SqlEditorViewModel editor)
    {
        var session = SessionOf(editor);
        Sql($"KILL {session.ConnectionId}");
        Field(typeof(DbSession), "_lastUsed").SetValue(session, Environment.TickCount64 - 20_000);
    }

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance) ?? throw new MissingFieldException(type.Name, name);

    public void CleanUp()
    {
        Sql($"DROP DATABASE IF EXISTS {Schema}");
        Sql($"DROP DATABASE IF EXISTS {Other}");
    }

    public void Dispose() => Directory.Delete(Folder, recursive: true);

    private sealed class NoSecrets : ISecretStore
    {
        public bool IsAvailable => false;
        public Task<string?> GetAsync(string service, string account) => Task.FromResult<string?>(null);
        public Task<bool> SetAsync(string service, string account, string secret, string label) => Task.FromResult(false);
        public Task RemoveAsync(string service, string account) => Task.CompletedTask;
    }
}

/// <summary>Says yes to every question, and keeps the errors shown.</summary>
public class FakeDialogs : DispatchProxy
{
    public List<string> Errors { get; } = [];
    /// <summary>Run while a question is up.</summary>
    public Action? OnConfirm { get; set; }
    /// <summary>The titles of the questions asked, and the answer to them (yes, unless this says otherwise).</summary>
    public List<string> Questions { get; } = [];
    public List<string> Details { get; } = [];
    public Func<string, bool> Answer { get; set; } = _ => true;
    /// <summary>The answer to a question with several (null: Cancel).</summary>
    public int? Choice { get; set; } = 0;
    public string? SaveAs { get; set; }
    public string? Open { get; set; }
    /// <summary>Fills in a dialog window; what it returns is the dialog's answer.</summary>
    public Func<Avalonia.Controls.Window, bool>? Fill { get; set; }
    public string? Typed { get; set; }
    public string? Password { get; set; }
    /// <summary>The answer when an SSH or sudo password is asked for (null: Cancel).</summary>
    public Func<string, string?>? Secret { get; set; }

    public static FakeDialogs Create(out IDialogService service)
    {
        service = Create<IDialogService, FakeDialogs>();
        return (FakeDialogs)(object)service;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case nameof(IDialogService.ConfirmAsync):
                OnConfirm?.Invoke();
                Questions.Add((string)args![0]!);
                Details.Add($"{args[1]}\n{args[3]}");
                return Task.FromResult(Answer((string)args[0]!));
            case nameof(IDialogService.ChooseAsync) or nameof(IDialogService.PickAsync):
                Questions.Add((string)args![0]!);
                return Task.FromResult(Choice);
            case nameof(IDialogService.PickSaveFileAsync):
                return Task.FromResult(SaveAs);
            case nameof(IDialogService.PickOpenFileAsync):
                return Task.FromResult(Open);
            case nameof(IDialogService.ShowErrorAsync):
                Errors.Add($"{args![0]}: {args[1]}");
                return Task.CompletedTask;
            case nameof(IDialogService.ShowInfoAsync):
                Questions.Add((string)args![0]!);
                return Task.CompletedTask;
            case nameof(IDialogService.AskPasswordAsync):
                return Task.FromResult(Password is { } pw ? (pw, false) : ((string, bool)?)null);
            case nameof(IDialogService.AskSecretAsync):
                Questions.Add((string)args![0]!);
                Details.Add((string)args[1]!);
                return Task.FromResult(Secret?.Invoke((string)args[2]!) is { } secret ? (secret, false) : ((string, bool)?)null);
            case nameof(IDialogService.PromptAsync):
                Questions.Add((string)args![0]!);
                return Task.FromResult(Typed);
            case nameof(IDialogService.ShowDialogAsync) when method.ReturnType == typeof(Task<bool>):
                return Task.FromResult(Fill?.Invoke((Avalonia.Controls.Window)args![0]!) ?? false);
            default:
                throw new NotSupportedException(method.Name);
        }
    }
}
