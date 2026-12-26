using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NideaSqlWorkbench.Core.Completion;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Schema;

namespace NideaSqlWorkbench.Services;

/// <summary>
/// A connection the user has opened: the profile, the password used, a metadata session (navigator, completion,
/// admin pages) with its schema cache, and new sessions on demand for each SQL editor tab.
/// </summary>
public sealed partial class ServerConnection : ObservableObject, IAsyncDisposable
{
    private readonly string? _password;
    private readonly List<DbSession> _sessions = [];

    public ServerConnection(ConnectionProfile profile, string? password, AppSettings settings)
    {
        Profile = profile;
        _password = password;
        Meta = new DbSession(profile, password);
        Schemas = new SchemaCache(Meta);
        Completion = new CompletionEngine(Schemas, new CompletionOptions { UpperCaseKeywords = settings.UpperCaseKeywords });
    }

    public ConnectionProfile Profile { get; }
    /// <summary>The password this connection was opened with (for the extra connections dumps and imports use).</summary>
    internal string? Password => _password;
    public DbSession Meta { get; }
    public SchemaCache Schemas { get; }
    public CompletionEngine Completion { get; }
    public string Name => Profile.Name;
    public string ServerVersion => Meta.ServerVersion;
    public bool IsMariaDb => Meta.IsMariaDb;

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
            Completion.SystemVariables = vars.Select(r => ((string)r[0]!).ToLowerInvariant()).ToList();
            Completion.Engines = await Schemas.GetEnginesAsync();
            Completion.Charsets = await Schemas.GetCharsetsAsync();
            Completion.Collations = (await Schemas.GetCollationsAsync()).Select(c => c.Collation).ToList();
        }
        catch (Exception) { /* completion just has fewer lists */ }
    }

    /// <summary>A new session for an editor tab, opened in <paramref name="schema"/> (or the profile's default).</summary>
    public async Task<DbSession> CreateSessionAsync(string? schema, CancellationToken ct = default)
    {
        var s = new DbSession(Profile, _password);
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
    public DbSession NewDetachedSession() => new(Profile, _password);

    public async ValueTask DisposeAsync()
    {
        List<DbSession> all;
        lock (_sessions) { all = [.. _sessions]; _sessions.Clear(); }
        foreach (var s in all) await s.DisposeAsync();
        await Meta.DisposeAsync();
    }
}
