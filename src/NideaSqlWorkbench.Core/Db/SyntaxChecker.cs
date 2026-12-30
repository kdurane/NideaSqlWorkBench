using System.Text.RegularExpressions;
using MySqlConnector;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Db;

/// <summary>A syntax error in a statement: where (offsets in the statement) and what the server says.</summary>
public sealed record SyntaxError(int Start, int Length, string Message);

/// <summary>
/// Checks a statement's syntax by having the server PREPARE it, which parses but never runs it: so it's exactly the
/// grammar of the version connected to. On a connection of its own without a default schema, so unqualified tables
/// aren't even opened, and a waiting lock can't hold up the rest of the app.
/// </summary>
public sealed partial class SyntaxChecker(DbEndpoint endpoint) : IAsyncDisposable
{
    public const int MaxLength = 64 * 1024;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private MySqlConnection? _connection;
    private long _retryAt;

    /// <summary>The error, or null: fine, or not known (not connected, too long, or a statement with a password, which isn't sent while it's being typed).</summary>
    public async Task<SyntaxError?> CheckAsync(string sql, CancellationToken ct)
    {
        if (sql.Length > MaxLength || PasswordMask.Apply(sql) != sql) return null;
        await _gate.WaitAsync(ct);
        try
        {
            if (await ConnectAsync(ct) is not { } c) return null;
            await using (var set = new MySqlCommand("SET @nsw_check = @sql", c) { CommandTimeout = 5 })
            {
                set.Parameters.AddWithValue("@sql", sql);
                await set.ExecuteNonQueryAsync(ct);
            }
            try
            {
                await using var prepare = new MySqlCommand("PREPARE nsw_check FROM @nsw_check", c) { CommandTimeout = 5 };
                await prepare.ExecuteNonQueryAsync(CancellationToken.None);   // cancelling would close the connection
            }
            // other errors (no such table, not supported in a prepared statement) come after it has been parsed
            catch (MySqlException e) when (e.ErrorCode is MySqlErrorCode.ParseError or MySqlErrorCode.SyntaxError) { return Locate(sql, e.Message); }
            catch (MySqlException e) when (c.State == System.Data.ConnectionState.Open && e.ErrorCode != MySqlErrorCode.CommandTimeoutExpired) { }
            return null;
        }
        catch (Exception e) when (e is MySqlException or InvalidOperationException or IOException or System.Net.Sockets.SocketException or TimeoutException)
        {
            await CloseAsync();
            _retryAt = Environment.TickCount64 + 30_000;
            return null;
        }
        finally { _gate.Release(); }
    }

    private async Task<MySqlConnection?> ConnectAsync(CancellationToken ct)
    {
        if (_connection is { State: System.Data.ConnectionState.Open }) return _connection;
        if (Environment.TickCount64 < _retryAt) return null;
        await CloseAsync();
        await endpoint.PrepareAsync(ct);
        var cs = endpoint.Build("");
        cs.AllowUserVariables = true;
        cs.AllowLoadLocalInfile = false;
        var c = new MySqlConnection(cs.ConnectionString);
        await c.OpenAsync(ct);
        await using var setup = new MySqlCommand("SET SESSION lock_wait_timeout = 1" + (endpoint.Profile.SqlMode.Length > 0 ? ", SESSION sql_mode = @mode" : ""), c);
        setup.Parameters.AddWithValue("@mode", endpoint.Profile.SqlMode);
        await setup.ExecuteNonQueryAsync(ct);
        return _connection = c;
    }

    /// <summary>"… near 'text' at line 2": the word there, found in the statement.</summary>
    internal static SyntaxError Locate(string sql, string message)
    {
        var m = NearPattern().Match(message);
        if (!m.Success) return new(0, sql.Length, message);
        var line = 0;
        for (var n = int.Parse(m.Groups[2].Value); n > 1 && sql.IndexOf('\n', line) is var nl and >= 0; n--) line = nl + 1;
        var near = m.Groups[1].Value;
        var short_ = message.Contains("near '", StringComparison.Ordinal) ? $"Syntax error near '{(near.Length > 40 ? near[..40] + "…" : near)}'" : message;
        if (near.Length == 0) return new(Math.Max(0, sql.TrimEnd().Length - 1), 1, "The statement isn't finished.");
        // the server cuts the text short, maybe in the middle of a character
        var at = -1;
        for (var take = Math.Min(near.Length, 60); at < 0 && take > 0; take /= 2) at = sql.IndexOf(near[..take], line, StringComparison.Ordinal);
        if (at < 0) return new(line, Math.Max(1, sql.Length - line), short_);
        var word = SqlLexer.Tokenize(sql[at..Math.Min(sql.Length, at + 200)]).FirstOrDefault(t => !t.IsTrivia);
        return new(at + word.Start, Math.Max(1, word.Length), short_);
    }

    [GeneratedRegex(@"near '(.*)' at line (\d+)$", RegexOptions.Singleline)]
    private static partial Regex NearPattern();

    private async Task CloseAsync()
    {
        var c = _connection;
        _connection = null;
        if (c is null) return;
        try { await c.DisposeAsync(); }
        catch (Exception e) when (e is MySqlException or IOException or System.Net.Sockets.SocketException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try { await CloseAsync(); _retryAt = long.MaxValue; }
        finally { _gate.Release(); }
    }
}
