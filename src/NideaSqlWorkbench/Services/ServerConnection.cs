using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NideaSqlWorkbench.Core.Completion;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Services;

/// <summary>
/// A connection the user has opened: the profile, the password used, a metadata session (navigator, completion,
/// admin pages) with its schema cache, and new sessions on demand for each SQL editor tab.
/// </summary>
public sealed partial class ServerConnection : ObservableObject, IAsyncDisposable
{
    private readonly string? _password;
    private readonly List<DbSession> _sessions = [];

    private readonly SshTunnel? _tunnel;
    private readonly int _keepAliveSeconds;

    public ServerConnection(ConnectionProfile profile, string? password, AppSettings settings, SshTunnel? tunnel = null)
    {
        Profile = profile;
        _keepAliveSeconds = settings.KeepAliveSeconds;
        _password = password;
        _tunnel = tunnel;
        Meta = Endpoint.NewSession();
        Schemas = new SchemaCache(Meta);
        Completion = new CompletionEngine(Schemas, new CompletionOptions { UpperCaseKeywords = settings.UpperCaseKeywords }) { HelpPage = HelpPageAsync };
    }

    public ConnectionProfile Profile { get; }
    /// <summary>The password this connection was opened with (for the extra connections dumps and imports use).</summary>
    internal string? Password => _password;
    /// <summary>Where extra connections (dumps, imports) go: the profile, password and tunnel end if any.</summary>
    public DbEndpoint Endpoint => _tunnel is null
        ? new(Profile, _password)
        : new(Profile, _password, SshTunnel.LocalHost, _tunnel.LocalPort, _tunnel.EnsureConnectedAsync);

    /// <summary>Set once the connection is open: disposing it then closes the SSH tunnel too (failed attempts keep it for the next).</summary>
    public bool OwnsTunnel { get; set; }
    public DbSession Meta { get; }
    public SchemaCache Schemas { get; }
    public CompletionEngine Completion { get; }
    public string Name => Profile.Name;
    public string ServerVersion => Meta.ServerVersion;
    public bool IsMariaDb => Meta.IsMariaDb;
    /// <summary>Version and feature checks for this server (see <see cref="ServerInfo"/>).</summary>
    public ServerInfo Info => Meta.Info;

    /// <summary>Server-wide user accounts etc. aren't cached: admin pages read them fresh.</summary>
    public ObservableCollection<string> RecentSchemas { get; } = [];

    /// <summary>"TLSv1.3 …", "not encrypted", or how it stays on this computer.</summary>
    public string EncryptionText => Meta.Encryption.Length > 0 ? Meta.Encryption
        : Profile.UseSsh ? "through SSH" : Profile.UsesSocket ? "local socket" : "not encrypted";

    /// <summary>Data crosses a network unencrypted (not a socket, tunnel or this computer).</summary>
    public bool IsExposed => Meta.Encryption.Length == 0 && Profile is { UseSsh: false, UsesSocket: false } &&
                             !(Profile.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (System.Net.IPAddress.TryParse(Profile.Host, out var ip) && System.Net.IPAddress.IsLoopback(ip)));

    /// <summary>The server for a question about something that can't be undone: name, address, and whether it's a live one.</summary>
    public string Where => $"{Name} ({Profile.Summary})" + (Profile.IsProduction ? " — a PRODUCTION server" : "");

    /// <summary>lower_case_table_names: 0 names as written and case matters, 1 stored in lower case, 2 as written, case ignored.</summary>
    public int LowerCaseNames { get; private set; }

    /// <summary>The name of the computer (or container) the server runs on.</summary>
    public string HostName { get; private set; } = "";

    public string? LowerCaseTableNames => LowerCaseNames == 1
        ? "This server stores table and schema names in lower case (lower_case_table_names = 1): capitals in new names are lost."
        : null;

    private Avalonia.Threading.DispatcherTimer? _keepAlive;

    private void StartKeepAlive(int seconds)
    {
        if (seconds <= 0) return;
        _keepAlive = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _keepAlive.Tick += (_, _) =>
        {
            List<DbSession> all;
            lock (_sessions) all = [Meta, .. _sessions];
            foreach (var s in all) _ = Task.Run(() => s.KeepAliveAsync(seconds));
        };
        _keepAlive.Start();
    }

    public async Task OpenAsync(CancellationToken ct = default)
    {
        await Meta.OpenAsync(ct);
        try { LowerCaseNames = Convert.ToInt32(await Meta.ScalarAsync("SELECT @@lower_case_table_names", ct) ?? 0); }
        catch (MySqlConnector.MySqlException) { }
        try { HostName = await Meta.ScalarAsync("SELECT @@hostname", ct) as string ?? ""; }
        catch (MySqlConnector.MySqlException) { }
        StartKeepAlive(_keepAliveSeconds);
        await Schemas.RefreshSchemaListAsync(ct);
        _ = LoadCompletionListsAsync();
    }

    private async Task LoadCompletionListsAsync()
    {
        try
        {
            var vars = await Meta.QueryAsync("SELECT VARIABLE_NAME FROM information_schema.SESSION_VARIABLES ORDER BY 1");
            Completion.SystemVariables = [.. vars.Select(r => ((string)r[0]!).ToLowerInvariant())];
            Completion.Engines = await Schemas.GetEnginesAsync();
            Completion.Charsets = await Schemas.GetCharsetsAsync();
            Completion.Collations = [.. (await Schemas.GetCollationsAsync()).Select(c => c.Collation)];
        }
        catch (Exception) { /* completion just has fewer lists */ }
        try
        {
            // the server's own function list (MariaDB 10.6+) has the newer functions this version has; it isn't
            // complete (native functions only), so it adds to the common list rather than replacing it
            var fns = await Meta.QueryAsync("SELECT FUNCTION FROM information_schema.SQL_FUNCTIONS");
            Completion.Functions = [.. SqlKeywords.CommonFunctions
                .Union(fns.Select(r => ((string)r[0]!).ToUpperInvariant()).Where(f => f.All(SqlLexer.IsWordChar)), StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal)];
        }
        catch (Exception) { /* older server or MySQL: the common list */ }
    }

    /// <summary>One page of the server's help, by its exact name.</summary>
    private async Task<string?> HelpPageAsync(string topic)
    {
        // the topic itself is (name, description, example); a list of several has other columns, and no name in the first
        var rows = await Meta.QueryAsync("HELP " + SqlQuote.String(topic));
        return rows.Count == 1 && rows[0].Length >= 2 && topic.Equals(rows[0][0] as string, StringComparison.OrdinalIgnoreCase) ? rows[0][1] as string : null;
    }

    /// <summary>A new session for an editor tab, opened in <paramref name="schema"/> (or the profile's default).</summary>
    public async Task<DbSession> CreateSessionAsync(string? schema, CancellationToken ct = default)
    {
        var s = Endpoint.NewSession();
        await s.OpenAsync(ct);
        if (!string.IsNullOrEmpty(schema) && Schemas.SchemaNames.Contains(schema, StringComparer.OrdinalIgnoreCase))
            await s.UseSchemaAsync(schema, ct);
        lock (_sessions) _sessions.Add(s);
        return s;
    }

    public async Task CloseSessionAsync(DbSession session)
    {
        lock (_sessions) _sessions.Remove(session);
        await session.DisposeAsync();
    }

    private SyntaxChecker? _syntax;

    /// <summary>Checks statements as they're typed, on a connection of its own (opened the first time it's used).</summary>
    public SyntaxChecker Syntax => _syntax ??= new SyntaxChecker(Endpoint);

    /// <summary>A short-lived extra connection (dumps, imports) that doesn't hold up the others.</summary>
    public DbSession NewDetachedSession() => Endpoint.NewSession();

    public async ValueTask DisposeAsync()
    {
        _keepAlive?.Stop();
        List<DbSession> all;
        lock (_sessions) { all = [.. _sessions]; _sessions.Clear(); }
        foreach (var s in all) await s.DisposeAsync();
        await Meta.DisposeAsync();
        if (_syntax is not null) await _syntax.DisposeAsync();
        if (OwnsTunnel && _tunnel is not null) await _tunnel.DisposeAsync();
    }
}
