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

    public ServerConnection(ConnectionProfile profile, string? password, AppSettings settings, SshTunnel? tunnel = null)
    {
        Profile = profile;
        _password = password;
        _tunnel = tunnel;
        Meta = Endpoint.NewSession();
        Schemas = new SchemaCache(Meta);
        Completion = new CompletionEngine(Schemas, new CompletionOptions { UpperCaseKeywords = settings.UpperCaseKeywords });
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

    public async Task OpenAsync(CancellationToken ct = default)
    {
        await Meta.OpenAsync(ct);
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

    /// <summary>A short-lived extra connection (dumps, imports) that doesn't hold up the others.</summary>
    public DbSession NewDetachedSession() => Endpoint.NewSession();

    public async ValueTask DisposeAsync()
    {
        List<DbSession> all;
        lock (_sessions) { all = [.. _sessions]; _sessions.Clear(); }
        foreach (var s in all) await s.DisposeAsync();
        await Meta.DisposeAsync();
        if (OwnsTunnel && _tunnel is not null) await _tunnel.DisposeAsync();
    }
}
