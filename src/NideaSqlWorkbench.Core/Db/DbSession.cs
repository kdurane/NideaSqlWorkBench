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
public sealed class DbSession : IAsyncDisposable
{
    private readonly ConnectionProfile _profile;
    private readonly string? _password;
    private readonly string? _host;
    private readonly int? _port;
    private readonly Func<CancellationToken, Task>? _beforeConnect;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private MySqlConnection? _connection;

    /// <param name="beforeConnect">Run before each connect (an SSH tunnel making sure it's up).</param>
    public DbSession(ConnectionProfile profile, string? password, string? hostOverride = null, int? portOverride = null,
        Func<CancellationToken, Task>? beforeConnect = null)
    {
        _beforeConnect = beforeConnect;
        _profile = profile;
        _password = password;
        _host = hostOverride;
        _port = portOverride;
    }

    public ConnectionProfile Profile => _profile;
    public string ServerVersion { get; private set; } = "";
    public int ConnectionId { get; private set; }
    public string? CurrentSchema { get; private set; }
    public bool IsOpen => _connection?.State == ConnectionState.Open;
    public bool IsBusy => _gate.CurrentCount == 0;
    public bool IsMariaDb => ServerVersion.Contains("MariaDB", StringComparison.OrdinalIgnoreCase);

    /// <summary>The schema changed (USE, or the default schema set from the navigator).</summary>
    public event Action<string?>? SchemaChanged;

    public async Task OpenAsync(CancellationToken ct = default)
    {
        if (_beforeConnect is not null) await _beforeConnect(ct);
        var cs = ConnectionFactory.Build(_profile, _password, null, _host, _port);
        var c = new MySqlConnection(cs.ConnectionString);
        await c.OpenAsync(ct);
        _connection = c;
        ServerVersion = c.ServerVersion;
        ConnectionId = c.ServerThread;
        if (_profile.SqlMode.Length > 0)
            await ExecuteNonQueryRawAsync($"SET SESSION sql_mode = '{_profile.SqlMode.Replace("'", "''")}'", ct);
        await RefreshSchemaAsync(ct);
    }

    private MySqlConnection Conn => _connection ?? throw new InvalidOperationException("Not connected.");

    private async Task EnsureOpenAsync(CancellationToken ct)
    {
        if (_connection is { State: ConnectionState.Open }) return;
        // reconnect after a dropped connection (server restart, idle timeout)
        var schema = CurrentSchema;
        if (_connection is not null) await _connection.DisposeAsync();
        _connection = null;
        await OpenAsync(ct);
        if (!string.IsNullOrEmpty(schema)) await UseSchemaAsync(schema, ct);
    }

    private async Task RefreshSchemaAsync(CancellationToken ct)
    {
        await using var cmd = new MySqlCommand("SELECT DATABASE()", Conn);
        var db = await cmd.ExecuteScalarAsync(ct) as string;
        if (db != CurrentSchema)
        {
            CurrentSchema = db;
            SchemaChanged?.Invoke(db);
        }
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
            await EnsureOpenAsync(ct);
            using var reg = ct.Register(() => _ = KillQueryAsync());
            for (var i = 0; i < statements.Count; i++)
            {
                var results = await ExecuteOneAsync(statements[i], i, rowLimit, ct);
                foreach (var r in results) onResult(r);
                if (results.Any(r => r.Error is not null) && (!continueOnError || ct.IsCancellationRequested))
                    break;
            }
            if (IsOpen) await RefreshSchemaAsync(CancellationToken.None);
        }
        finally { _gate.Release(); }
    }

    private async Task<List<QueryResult>> ExecuteOneAsync(SqlStatement statement, int index, int rowLimit, CancellationToken ct)
    {
        var results = new List<QueryResult>();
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
                        for (var c = 0; c < row.Length; c++)
                        {
                            object? v;
                            try { v = reader.IsDBNull(c) ? null : reader.GetValue(c); }
                            catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException)
                            {
                                v = reader.GetString(c);   // values the driver can't map (odd dates...): show the text
                            }
                            row[c] = v;
                        }
                        rows.Add(row);
                    }
                    result = new QueryResult
                    {
                        Sql = statement.Text, StatementIndex = index, Line = statement.Line, Columns = columns, Rows = rows,
                        LimitApplied = limited && rows.Count >= rowLimit, Duration = duration, FetchDuration = fetch.Elapsed,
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
                Sql = statement.Text, StatementIndex = index, Line = statement.Line, Duration = sw.Elapsed,
                Error = e.Message, ErrorCode = e.Number,
                Cancelled = ct.IsCancellationRequested || e.ErrorCode == MySqlErrorCode.QueryInterrupted,
            });
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.Net.Sockets.SocketException)
        {
            results.Add(new QueryResult { Sql = statement.Text, StatementIndex = index, Line = statement.Line, Duration = sw.Elapsed, Error = e.Message });
        }

        // warnings for the last statement
        if (IsOpen && results.Count > 0 && results[^1].Error is null)
        {
            try
            {
                await using var w = new MySqlCommand("SHOW WARNINGS", Conn);
                await using var wr = await w.ExecuteReaderAsync(CancellationToken.None);
                while (await wr.ReadAsync(CancellationToken.None))
                    results[^1].Warnings.Add((wr.GetString(0), wr.GetInt32(1), wr.GetString(2)));
                results[^1].WarningCount = results[^1].Warnings.Count;
            }
            catch (MySqlException) { }
        }
        return results;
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
                col.ColumnSize ?? 0));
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

    /// <summary>Runs work holding the session's gate with direct access to the connection (transactions, bulk copy).</summary>
    public async Task<T> WithConnectionAsync<T>(Func<MySqlConnection, Task<T>> work, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureOpenAsync(ct);
            return await work(Conn);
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
        catch (MySqlException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync();
        _connection = null;
        _gate.Dispose();
    }
}
