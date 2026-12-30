using System.Data;
using System.Diagnostics;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Core.Sql;
using MySqlConnector;

namespace NideaSqlWorkbench.Core.Db;

/// <summary>
/// One open connection to a server, used by one SQL editor tab (or the navigator). Runs one thing at a time; a running
/// query is cancelled with KILL QUERY from a second, short-lived connection.
/// </summary>
/// <param name="beforeConnect">Run before each connect (an SSH tunnel making sure it's up).</param>
public sealed class DbSession(ConnectionProfile profile, string? password, string? hostOverride = null, int? portOverride = null,
    Func<CancellationToken, Task>? beforeConnect = null) : IAsyncDisposable
{
    private readonly ConnectionProfile _profile = profile;
    private readonly string? _password = password;
    private readonly string? _host = hostOverride;
    private readonly int? _port = portOverride;
    private readonly Func<CancellationToken, Task>? _beforeConnect = beforeConnect;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private MySqlConnection? _connection;
    private readonly List<(string Level, int Code, string Message)> _infoWarnings = [];
    // table keys looked up for editable results; kept briefly (another tab may ALTER the table)
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Schema, string Table), (List<string> Key, long Ticks)> _tableKeys = new();

    public ConnectionProfile Profile => _profile;
    public string ServerVersion { get; private set; } = "";
    /// <summary>The server's product, version and what it supports, parsed from <see cref="ServerVersion"/> on connect.</summary>
    public ServerInfo Info { get; private set; } = ServerInfo.Unknown;
    public int ConnectionId { get; private set; }
    public string? CurrentSchema { get; private set; }
    public bool IsOpen => _connection?.State == ConnectionState.Open;
    public bool IsBusy => _gate.CurrentCount == 0;
    public bool IsMariaDb => Info.IsMariaDb;
    /// <summary>A transaction is open here, as of the last script (MariaDB only: MySQL doesn't say).</summary>
    public bool InTransaction => _inTransaction && IsOpen;
    /// <summary>What the connection is encrypted with ("TLSv1.3 TLS_AES_256_GCM_SHA384"), or "" if it isn't.</summary>
    public string Encryption { get; private set; } = "";
    private int _waitTimeout = 28800;   // seconds the server lets this session sit idle
    /// <summary>The session's sql_mode has NO_BACKSLASH_ESCAPES (as of connecting or the last script): '\' is then an ordinary character in strings.</summary>
    public bool NoBackslashEscapes { get; private set; }

    /// <summary>The schema changed (USE, or the default schema set from the navigator).</summary>
    public event Action<string?>? SchemaChanged;

    public async Task OpenAsync(CancellationToken ct = default)
    {
        if (_beforeConnect is not null) await _beforeConnect(ct);
        var cs = ConnectionFactory.Build(_profile, _password, null, _host, _port);
        var c = new MySqlConnection(cs.ConnectionString);
        c.InfoMessage += (_, e) => _infoWarnings.AddRange(e.Errors.Select(w => (w.Level, (int)w.ErrorCode, w.Message)));
        await c.OpenAsync(ct);
        _connection = c;
        ServerVersion = c.ServerVersion;
        Info = ServerInfo.Parse(c.ServerVersion);
        ConnectionId = c.ServerThread;
        if (_profile.SqlMode.Length > 0)
            await ExecuteNonQueryRawAsync($"SET SESSION sql_mode = '{_profile.SqlMode.Replace("'", "''")}'", ct);
        foreach (var sql in SessionSetup) await ExecuteNonQueryRawAsync(sql, ct);
        await ReadConnectionInfoAsync(ct);
        await RefreshSchemaAsync(ct);
        _lastUsed = Environment.TickCount64;
    }

    private async Task ReadConnectionInfoAsync(CancellationToken ct)
    {
        Encryption = "";
        try
        {
            string version = "", cipher = "";
            await using (var cmd = new MySqlCommand("SHOW SESSION STATUS WHERE Variable_name IN ('Ssl_cipher', 'Ssl_version')", Conn))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                    if (r.GetString(0).Equals("Ssl_cipher", StringComparison.OrdinalIgnoreCase)) cipher = r.GetString(1);
                    else version = r.GetString(1);
            if (cipher.Length > 0) Encryption = $"{version} {cipher}".Trim();
            await using var wait = new MySqlCommand("SELECT @@SESSION.wait_timeout", Conn);
            _waitTimeout = Convert.ToInt32(await wait.ExecuteScalarAsync(ct));
        }
        catch (MySqlException) { }   // a proxy that doesn't answer these
    }

    /// <summary>
    /// Pings a connection that has sat idle for <paramref name="seconds"/> (sooner if the server would drop it), so a
    /// firewall or wait_timeout doesn't take an open transaction with it. Does nothing while it's busy or gone.
    /// </summary>
    public async Task KeepAliveAsync(int seconds)
    {
        var idle = (Environment.TickCount64 - _lastUsed) / 1000;
        if (!IsOpen || idle < Math.Min(seconds, Math.Max(5, _waitTimeout / 2))) return;
        try
        {
            if (!await _gate.WaitAsync(0)) return;
            // a dead connection is left as it is: the next statement finds out, reconnects and says what was lost
            try { if (_connection is { State: ConnectionState.Open } c && await c.PingAsync()) _lastUsed = Environment.TickCount64; }
            finally { _gate.Release(); }
        }
        catch (Exception e) when (e is ObjectDisposedException or MySqlException or InvalidOperationException or IOException or System.Net.Sockets.SocketException) { }   // closed meanwhile
    }

    private MySqlConnection Conn => _connection ?? throw new InvalidOperationException("Not connected.");

    /// <summary>Statements run on every (re)connect, e.g. SET SESSION sql_safe_updates = 1.</summary>
    public List<string> SessionSetup { get; } = [];

    private long _lastUsed;   // Environment.TickCount64 when the connection last did something

    /// <summary>
    /// The connection was lost and opened again (server restart, idle timeout, network). The argument says whether
    /// something a script left in the session was lost with it (user variables, temporary tables, an open transaction,
    /// locks); <see cref="SessionSetup"/> has already been run again.
    /// </summary>
    public event Action<bool>? Reconnected;

    // a script run here left something in the session that a reconnect loses (see SessionState)
    private bool _hasState;

    // the server has a transaction open in this session, as of the last script (MariaDB only: it says so)
    private bool _inTransaction;
    // what a reconnect lost, until the user has been told by refusing to run something (see EnsureOpenAsync)
    private string? _lost;

    /// <summary>Called holding the gate.</summary>
    /// <param name="needsState">
    /// It's the user's own work, which may count on what earlier statements set up. If a reconnect lost that, it isn't
    /// run, once: the rest of a lost transaction would otherwise be committed statement by statement, with no ROLLBACK.
    /// </param>
    private async Task EnsureOpenAsync(CancellationToken ct, bool needsState = false)
    {
        await EnsureConnectedAsync(ct);
        if (!needsState || _lost is not { } lost) return;
        _lost = null;
        throw new SessionLostException(lost);
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (_connection is { State: ConnectionState.Open })
        {
            // a connection the server dropped still says Open until it's used: check one that sat idle
            var idle = Environment.TickCount64 - _lastUsed;
            _lastUsed = Environment.TickCount64;
            if (idle < 10_000 || await _connection.PingAsync(ct)) return;
        }
        // reconnect after a dropped connection (server restart, idle timeout)
        var wasOpen = _connection is not null;
        var hadTransaction = _inTransaction;
        var schema = CurrentSchema;
        if (_connection is not null)
        {
            try { await _connection.DisposeAsync(); }
            catch (Exception e) when (e is MySqlException or IOException or System.Net.Sockets.SocketException) { }
        }
        _connection = null;
        try { await OpenAsync(ct); }
        catch (Exception e) when (wasOpen && e is MySqlException or IOException or System.Net.Sockets.SocketException or TimeoutException)
        {
            throw new InvalidOperationException($"The connection was lost and reconnecting failed: {e.Message}", e);
        }
        _lastUsed = Environment.TickCount64;
        if (!string.IsNullOrEmpty(schema) && schema != CurrentSchema)
        {
            // not UseSchemaAsync: the gate is already held
            await ExecuteNonQueryRawAsync("USE " + SqlQuote.Identifier(schema), ct);
            await RefreshSchemaAsync(ct);
        }
        var lost = _hasState || hadTransaction;
        if (lost)
            _lost = hadTransaction
                ? "The connection had dropped, and the server rolled back the transaction that was open: its changes are gone. " +
                  "Nothing was run just now. Check your data, then start again from the beginning of the transaction."
                : "The connection had dropped, and what earlier statements set up went with it (variables, temporary tables, locks, any open transaction). " +
                  "Nothing was run just now. Set those up again if you need them, then run it again.";
        _hasState = false;
        if (wasOpen) Reconnected?.Invoke(lost);
    }

    private async Task RefreshSchemaAsync(CancellationToken ct)
    {
        // the sql_mode too: a script may have SET it, and NO_BACKSLASH_ESCAPES changes where its strings end
        string? db;
        await using (var cmd = new MySqlCommand("SELECT DATABASE(), @@SESSION.sql_mode" + (IsMariaDb ? ", @@in_transaction" : ""), Conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            await r.ReadAsync(ct);
            db = r.IsDBNull(0) ? null : r.GetString(0);
            NoBackslashEscapes = !r.IsDBNull(1) && r.GetString(1).Contains("NO_BACKSLASH_ESCAPES", StringComparison.OrdinalIgnoreCase);
            _inTransaction = r.FieldCount > 2 && Convert.ToInt64(r.GetValue(2)) != 0;
        }
        if (db != CurrentSchema)
        {
            CurrentSchema = db;
            SchemaChanged?.Invoke(db);
        }
    }

    // After something that succeeded: a connection lost only now mustn't make it look as if it (a COMMIT) had failed.
    private async Task RefreshAfterAsync()
    {
        try { await RefreshSchemaAsync(CancellationToken.None); }
        catch (Exception e) when (e is MySqlException or InvalidOperationException or IOException or System.Net.Sockets.SocketException) { }
    }

    public async Task UseSchemaAsync(string schema, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureOpenAsync(ct);
            await ExecuteNonQueryRawAsync("USE " + SqlQuote.Identifier(schema), ct);
            await RefreshSchemaAsync(ct);
        }
        finally { _gate.Release(); }
    }

    private async Task ExecuteNonQueryRawAsync(string sql, CancellationToken ct)
    {
        await using var cmd = new MySqlCommand(sql, Conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Runs a script statement by statement, reporting each result as it finishes. Stops at the first error unless
    /// <paramref name="continueOnError"/>. <paramref name="rowLimit"/> adds LIMIT to plain SELECTs (0 = no limit).
    /// </summary>
    public async Task ExecuteScriptAsync(IReadOnlyList<SqlStatement> statements, int rowLimit, bool continueOnError,
        Action<QueryResult> onResult, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureOpenAsync(ct, needsState: true);
            using var reg = ct.Register(() => _ = KillQueryAsync());
            for (var i = 0; i < statements.Count; i++)
            {
                if (ct.IsCancellationRequested) break;   // Stop pressed between statements: KILL QUERY found nothing to kill
                var before = CollectStats ? await StatusAsync() : null;
                var noise = CollectStats ? await StatusAsync() : null;
                var results = await ExecuteOneAsync(statements[i], i, rowLimit, ct);
                if (before is not null && noise is not null && await StatusAsync() is { } after)
                    results[^1].Stats = [.. after.Select(s => (s.Key, s.Value - 2 * noise.GetValueOrDefault(s.Key) + before.GetValueOrDefault(s.Key))).Where(s => s.Item2 > 0)];
                if (results.All(r => r.Error is null))
                {
                    var autoCommitOff = SessionSetup.Contains("SET autocommit = 0");
                    _hasState = _hasState || SessionState.LeavesState(statements[i], autoCommitOff, transactions: !IsMariaDb);
                    // until the server is asked below, in case the connection goes before that
                    _inTransaction = _inTransaction || (IsMariaDb && SessionState.LeavesState(statements[i], autoCommitOff) && !SessionState.LeavesState(statements[i], autoCommitOff, transactions: false));
                }
                foreach (var r in results) onResult(r);
                if (results.Any(r => r.Error is not null) && (!continueOnError || ct.IsCancellationRequested))
                    break;
            }
            if (IsOpen) await RefreshSchemaAsync(CancellationToken.None);
        }
        finally
        {
            _lastUsed = Environment.TickCount64;
            _gate.Release();
        }
    }

    /// <summary>
    /// Count what the server does for each statement (SHOW SESSION STATUS before and after). Off by default: those
    /// queries in between change what ROW_COUNT() and FOUND_ROWS() give the user's next statement.
    /// </summary>
    public bool CollectStats { get; set; }

    /// <summary>The counters that say how a query ran; the reads of SHOW STATUS itself are measured and taken off.</summary>
    private async Task<Dictionary<string, long>?> StatusAsync()
    {
        if (!IsOpen) return null;
        try
        {
            await using var cmd = new MySqlCommand("SHOW SESSION STATUS WHERE Variable_name REGEXP '^(Handler_|Created_tmp|Select_|Sort_|Table_locks|Rows_|Bytes_|Opened_tables)'", Conn);
            await using var r = await cmd.ExecuteReaderAsync(CancellationToken.None);
            var d = new Dictionary<string, long>();
            while (await r.ReadAsync(CancellationToken.None))
                if (long.TryParse(r.GetString(1), out var v)) d[r.GetString(0)] = v;
            return d;
        }
        catch (Exception e) when (e is MySqlException or InvalidOperationException or IOException or System.Net.Sockets.SocketException) { return null; }
    }

    private async Task<List<QueryResult>> ExecuteOneAsync(SqlStatement statement, int index, int rowLimit, CancellationToken ct)
    {
        var results = new List<QueryResult>();
        _infoWarnings.Clear();   // left over from other queries on this session
        var sql = RowLimiter.Apply(statement.Text, rowLimit, out var limited);
        var sw = Stopwatch.StartNew();
        try
        {
            await using var cmd = new MySqlCommand(sql, Conn);
            await using var reader = await cmd.ExecuteReaderAsync(CancellationToken.None);   // cancelled by KILL QUERY, not by tearing down the socket
            do
            {
                var result = new QueryResult { Sql = statement.Text, StatementIndex = index, Line = statement.Line, LimitApplied = false };
                var duration = sw.Elapsed;
                if (reader.FieldCount > 0)
                {
                    var columns = ReadColumns(reader);
                    var rows = new List<object?[]>();
                    var fetch = Stopwatch.StartNew();
                    while (await reader.ReadAsync(CancellationToken.None))
                    {
                        var row = new object?[reader.FieldCount];
                        for (var c = 0; c < row.Length; c++) row[c] = ReadValue(reader, c);
                        rows.Add(row);
                    }
                    result = new QueryResult
                    {
                        Sql = statement.Text,
                        StatementIndex = index,
                        Line = statement.Line,
                        Columns = columns,
                        Rows = rows,
                        LimitApplied = limited && rows.Count >= rowLimit,
                        Duration = duration,
                        FetchDuration = fetch.Elapsed,
                    };
                }
                else
                {
                    result.Duration = duration;
                    result.RowsAffected = reader.RecordsAffected;
                    result.LastInsertId = cmd.LastInsertedId;
                }
                results.Add(result);
                sw.Restart();
            } while (await reader.NextResultAsync(CancellationToken.None));
        }
        catch (MySqlException e)
        {
            results.Add(new QueryResult
            {
                Sql = statement.Text,
                StatementIndex = index,
                Line = statement.Line,
                Duration = sw.Elapsed,
                Error = ServerErrors.Describe(e),
                ErrorCode = e.Number,
                Cancelled = ct.IsCancellationRequested || e.ErrorCode == MySqlErrorCode.QueryInterrupted,
            });
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.Net.Sockets.SocketException)
        {
            results.Add(new QueryResult { Sql = statement.Text, StatementIndex = index, Line = statement.Line, Duration = sw.Elapsed, Error = e.Message });
        }

        // Warnings for the last statement. Not by always running SHOW WARNINGS: that resets ROW_COUNT() for the user's
        // next statement. Statements without a result set report warnings through InfoMessage (the driver reads them only
        // when the server says there are some, as the mysql client does). The driver doesn't flag warnings after a result
        // set, so a SELECT gets SHOW WARNINGS (safe there: it keeps FOUND_ROWS(), and ROW_COUNT() after a SELECT is -1 anyway).
        if (IsOpen && results.Count > 0 && results[^1].Error is null)
        {
            var last = results[^1];
            if (_infoWarnings.Count > 0)
                last.Warnings.AddRange(_infoWarnings);
            else if (last.HasResultSet)
            {
                try
                {
                    await using var w = new MySqlCommand("SHOW WARNINGS", Conn);
                    await using var wr = await w.ExecuteReaderAsync(CancellationToken.None);
                    while (await wr.ReadAsync(CancellationToken.None))
                        last.Warnings.Add((wr.GetString(0), wr.GetInt32(1), wr.GetString(2)));
                }
                catch (MySqlException) { }
            }
            last.WarningCount = last.Warnings.Count;
        }
        _infoWarnings.Clear();
        return results;
    }

    /// <summary>
    /// The columns that identify a row: the primary key's, else those of the first unique key on NOT NULL columns, else
    /// none (or a view). Run on the metadata session, not an editor's: any query in between resets FOUND_ROWS().
    /// </summary>
    public async Task<IReadOnlyList<string>> GetTableKeyAsync(string schema, string table, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureOpenAsync(ct);
            return await TableKeyAsync(schema, table);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Forget cached table keys (after DDL; callable from any thread).</summary>
    public void ForgetTableKeys() => _tableKeys.Clear();

    private async Task<List<string>> TableKeyAsync(string schema, string table)
    {
        if (_tableKeys.TryGetValue((schema, table), out var cached) && Environment.TickCount64 - cached.Ticks < 30_000) return cached.Key;
        const string sql = "SELECT INDEX_NAME, COLUMN_NAME, NULLABLE FROM information_schema.STATISTICS " +
                           "WHERE TABLE_SCHEMA = @s AND TABLE_NAME = @t AND NON_UNIQUE = 0 " +
                           "ORDER BY INDEX_NAME <> 'PRIMARY', INDEX_NAME, SEQ_IN_INDEX";
        await using var cmd = new MySqlCommand(sql, Conn);
        cmd.Parameters.AddWithValue("@s", schema);
        cmd.Parameters.AddWithValue("@t", table);
        var indexes = new List<(string Index, List<string> Columns, bool Nullable)>();
        await using (var reader = await cmd.ExecuteReaderAsync(CancellationToken.None))
        {
            while (await reader.ReadAsync(CancellationToken.None))
            {
                var name = reader.GetString(0);
                if (indexes.Count == 0 || indexes[^1].Index != name) indexes.Add((name, [], false));
                var last = indexes[^1];
                last.Columns.Add(reader.GetString(1));
                indexes[^1] = last with { Nullable = last.Nullable || reader.GetString(2) == "YES" };
            }
        }
        var key = indexes.FirstOrDefault(i => i.Index == "PRIMARY" || !i.Nullable).Columns ?? [];
        _tableKeys[(schema, table)] = (key, Environment.TickCount64);
        return key;
    }

    /// <summary>A DATE without the midnight the driver adds (as text if it's no real date, like 2026-00-00).</summary>
    public static object PlainDate(MySqlDataReader reader, int c, object value) => value switch
    {
        MySqlDateTime md when reader.GetDataTypeName(c) == "DATE" => md.IsValidDateTime ? DateOnly.FromDateTime(md.GetDateTime()) : $"{md.Year:0000}-{md.Month:00}-{md.Day:00}",
        DateTime d when reader.GetDataTypeName(c) == "DATE" => DateOnly.FromDateTime(d),
        _ => value,
    };

    /// <summary>A cell as the grid shows it; values the driver can't map (odd dates...) as their text.</summary>
    public static object? ReadValue(MySqlDataReader reader, int c)
    {
        try
        {
            if (reader.IsDBNull(c)) return null;
            return reader.GetFieldType(c) == typeof(decimal) ? ReadDecimal(reader, c) : PlainDate(reader, c, reader.GetValue(c));
        }
        catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { return reader.GetString(c); }
    }

    /// <summary>
    /// A DECIMAL exactly: .NET's decimal holds 28-29 digits, DECIMAL up to 65, and the driver rounds what doesn't
    /// fit. Those come back as their text (a string literal stores it exactly).
    /// </summary>
    public static object ReadDecimal(MySqlDataReader reader, int c)
    {
        var exact = reader.GetMySqlDecimal(c).ToString();
        try
        {
            var d = reader.GetDecimal(c);
            return d.ToString(System.Globalization.CultureInfo.InvariantCulture) == exact ? d : exact;
        }
        catch (OverflowException) { return exact; }
    }

    private static List<ResultColumn> ReadColumns(MySqlDataReader reader)
    {
        var schema = reader.GetColumnSchema();
        var columns = new List<ResultColumn>(schema.Count);
        foreach (var col in schema)
        {
            var my = col as MySqlDbColumn;
            columns.Add(new ResultColumn(
                col.ColumnName,
                (my?.ProviderType.ToString() ?? col.DataTypeName ?? "").ToUpperInvariant(),
                col.DataType ?? typeof(object),
                col.BaseTableName ?? "",
                col.BaseSchemaName ?? "",
                col.BaseColumnName ?? "",
                col.IsKey == true,
                col.IsUnique == true,
                col.AllowDBNull != false,
                col.IsAutoIncrement == true,
                col.DataType == typeof(byte[]),
                col.ColumnSize ?? 0) { TableAlias = my?.TableName ?? "" });
        }
        return columns;
    }

    /// <summary>Runs a query and returns its rows (for the navigator, admin pages...). Not for user scripts.</summary>
    public async Task<List<object?[]>> QueryAsync(string sql, CancellationToken ct = default, params (string Name, object? Value)[] args)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureOpenAsync(ct);
            await using var cmd = new MySqlCommand(sql, Conn);
            foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var rows = new List<object?[]>();
            while (await reader.ReadAsync(ct))
            {
                var row = new object?[reader.FieldCount];
                for (var c = 0; c < row.Length; c++)
                {
                    try { row[c] = reader.IsDBNull(c) ? null : reader.GetValue(c); }
                    catch (Exception e) when (e is InvalidCastException or FormatException) { row[c] = reader.GetString(c); }
                }
                rows.Add(row);
            }
            return rows;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Runs a query and returns columns + rows (for admin grids).</summary>
    public async Task<QueryResult> QueryTableAsync(string sql, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureOpenAsync(ct);
            var r = await ExecuteOneAsync(new SqlStatement(sql, 0, sql.Length, 1), 0, 0, ct);
            return r.FirstOrDefault(x => x.HasResultSet || x.Error is not null) ?? r[0];
        }
        finally { _gate.Release(); }
    }

    public async Task<int> ExecuteAsync(string sql, CancellationToken ct = default, params (string Name, object? Value)[] args)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureOpenAsync(ct);
            await using var cmd = new MySqlCommand(sql, Conn);
            foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
            return await cmd.ExecuteNonQueryAsync(ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<object?> ScalarAsync(string sql, CancellationToken ct = default, params (string Name, object? Value)[] args)
    {
        var rows = await QueryAsync(sql, ct, args);
        return rows.Count > 0 && rows[0].Length > 0 ? rows[0][0] : null;
    }

    /// <summary>Runs a statement of the user's that depends on or changes the transaction (COMMIT, ROLLBACK, SET autocommit).</summary>
    /// <param name="needsState">Don't run it if a reconnect lost the transaction (<see cref="SessionLostException"/>).</param>
    public async Task ExecuteForUserAsync(string sql, bool needsState, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureOpenAsync(ct, needsState);
            await ExecuteNonQueryRawAsync(sql, ct);
            await RefreshAfterAsync();
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Runs the user's work (saving grid edits) holding the session's gate, with direct access to the connection. Not run
    /// if a reconnect lost the open transaction it would have joined (<see cref="SessionLostException"/>).
    /// </summary>
    public async Task<T> WithConnectionAsync<T>(Func<MySqlConnection, Task<T>> work, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureOpenAsync(ct, needsState: true);
            var result = await work(Conn);
            await RefreshAfterAsync();   // it may have opened a transaction (autocommit off)
            return result;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Stops the running statement (KILL QUERY from another connection), keeping this connection open.</summary>
    public async Task KillQueryAsync()
    {
        if (ConnectionId == 0) return;
        try
        {
            if (_beforeConnect is not null) await _beforeConnect(CancellationToken.None);
            var cs = ConnectionFactory.Build(_profile, _password, "", _host, _port);
            await using var c = new MySqlConnection(cs.ConnectionString);
            await c.OpenAsync();
            await using var cmd = new MySqlCommand($"KILL QUERY {ConnectionId}", c);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception) { }   // best effort, run fire-and-forget from a cancel: never throw unobserved
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync();
        _connection = null;
        _gate.Dispose();
    }
}

/// <summary>Something wasn't run because a dropped connection lost what it may depend on. The message says what, and what to do.</summary>
public sealed class SessionLostException(string message) : Exception(message);
