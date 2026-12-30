using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Schema;

/// <summary>
/// What's on the server, read from information_schema and kept until refreshed: the schema list, and per schema
/// (on first use) its tables, views, columns, routines, triggers and events, each in one query. Shared by the
/// navigator and completion for one connection, using its own metadata session so it never waits on an editor's query.
/// </summary>
public sealed class SchemaCache(DbSession? session)
{
    private readonly Dictionary<string, SchemaInfo> _schemas = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly Dictionary<string, Task<SchemaInfo>> _loading = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly Lock _lock = new();

    public DbSession Session { get; } = session!;

    /// <summary>For tests: puts a ready schema in the cache with no server.</summary>
    internal void Seed(SchemaInfo schema)
    {
        schema.Loaded = true;
        lock (_lock)
        {
            _schemas[schema.Name] = schema;
            SchemaNames = [.. SchemaNames.Append(schema.Name).Distinct()];
        }
    }

    public IReadOnlyList<string> SchemaNames { get; private set; } = [];

    public event Action? SchemaListChanged;
    public event Action<SchemaInfo>? SchemaLoaded;

    public static readonly HashSet<string> SystemSchemas = [with(StringComparer.OrdinalIgnoreCase), "information_schema", "mysql", "performance_schema", "sys"];

    public async Task RefreshSchemaListAsync(CancellationToken ct = default)
    {
        var rows = await Session.QueryAsync("SELECT SCHEMA_NAME FROM information_schema.SCHEMATA ORDER BY SCHEMA_NAME", ct);
        var names = rows.Select(r => (string)r[0]!).ToList();
        lock (_lock)
        {
            SchemaNames = names;
            foreach (var gone in _schemas.Keys.Except(names, StringComparer.OrdinalIgnoreCase).ToList())
                _schemas.Remove(gone);
        }
        SchemaListChanged?.Invoke();
    }

    /// <summary>The schema if already loaded (never waits).</summary>
    public SchemaInfo? TryGet(string schema)
    {
        lock (_lock) return _schemas.TryGetValue(schema, out var s) ? s : null;
    }

    /// <summary>Loads a schema's objects (once; later calls get the same task until <see cref="Invalidate"/>).</summary>
    public Task<SchemaInfo> GetSchemaAsync(string schema, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_schemas.TryGetValue(schema, out var s)) return Task.FromResult(s);
            if (_loading.TryGetValue(schema, out var t)) return t;
            t = LoadSchemaAsync(schema, ct);
            _loading[schema] = t;
            return t;
        }
    }

    public void Invalidate(string schema)
    {
        lock (_lock)
        {
            _schemas.Remove(schema);
            _loading.Remove(schema);
        }
    }

    public void InvalidateAll()
    {
        lock (_lock)
        {
            _schemas.Clear();
            _loading.Clear();
        }
    }

    private async Task<SchemaInfo> LoadSchemaAsync(string schema, CancellationToken ct)
    {
        try
        {
            var info = new SchemaInfo(schema);
            var p = ("@s", (object?)schema);

            foreach (var r in await Session.QueryAsync(
                         """
                         SELECT TABLE_NAME, TABLE_TYPE, ENGINE, TABLE_ROWS, DATA_LENGTH, INDEX_LENGTH, AUTO_INCREMENT,
                                TABLE_COLLATION, TABLE_COMMENT, CREATE_TIME, UPDATE_TIME, ROW_FORMAT, CREATE_OPTIONS
                         FROM information_schema.TABLES WHERE TABLE_SCHEMA = @s ORDER BY TABLE_NAME
                         """, ct, p))
            {
                var type = (string)r[1]!;
                var kind = type switch
                {
                    "VIEW" => TableKind.View,
                    "SYSTEM VIEW" => TableKind.SystemView,
                    "SEQUENCE" => TableKind.Sequence,
                    _ => TableKind.Table,
                };
                info.Tables.Add(new TableInfo(schema, (string)r[0]!, kind)
                {
                    Engine = r[2] as string ?? "",
                    Rows = ToLong(r[3]),
                    DataLength = ToLong(r[4]),
                    IndexLength = ToLong(r[5]),
                    AutoIncrement = ToLong(r[6]),
                    Collation = r[7] as string ?? "",
                    Comment = r[8] as string ?? "",
                    Created = r[9] as DateTime?,
                    Updated = r[10] as DateTime?,
                    RowFormat = r[11] as string ?? "",
                    CreateOptions = r[12] as string ?? "",
                });
            }

            var byName = info.Tables.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var r in await Session.QueryAsync(
                         """
                         SELECT TABLE_NAME, COLUMN_NAME, ORDINAL_POSITION, COLUMN_TYPE, DATA_TYPE, IS_NULLABLE, COLUMN_DEFAULT,
                                COLUMN_KEY, EXTRA, COLUMN_COMMENT, CHARACTER_SET_NAME, COLLATION_NAME, GENERATION_EXPRESSION
                         FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = @s ORDER BY TABLE_NAME, ORDINAL_POSITION
                         """, ct, p))
            {
                if (!byName.TryGetValue((string)r[0]!, out var table)) continue;
                table.Columns.Add(new ColumnInfo((string)r[1]!, Convert.ToInt32(r[2]), r[3] as string ?? "", r[4] as string ?? "",
                    (r[5] as string) == "YES", r[6] as string, r[7] as string ?? "", r[8] as string ?? "", r[9] as string ?? "",
                    r[10] as string, r[11] as string, r[12] as string));
            }

            foreach (var r in await Session.QueryAsync(
                         """
                         SELECT ROUTINE_NAME, ROUTINE_TYPE, DTD_IDENTIFIER, ROUTINE_COMMENT
                         FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @s ORDER BY ROUTINE_NAME
                         """, ct, p))
                info.Routines.Add(new RoutineInfo((string)r[0]!, (string)r[1]! == "FUNCTION", r[2] as string ?? "", r[3] as string ?? ""));

            foreach (var r in await Session.QueryAsync(
                         """
                         SELECT TRIGGER_NAME, ACTION_TIMING, EVENT_MANIPULATION, EVENT_OBJECT_TABLE, ACTION_STATEMENT
                         FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = @s ORDER BY TRIGGER_NAME
                         """, ct, p))
                info.Triggers.Add(new TriggerInfo((string)r[0]!, (string)r[1]!, (string)r[2]!, (string)r[3]!, r[4] as string ?? ""));

            foreach (var r in await Session.QueryAsync(
                         "SELECT EVENT_NAME FROM information_schema.EVENTS WHERE EVENT_SCHEMA = @s ORDER BY EVENT_NAME", ct, p))
                info.Events.Add((string)r[0]!);

            info.Loaded = true;
            lock (_lock)
            {
                _schemas[schema] = info;
                _loading.Remove(schema);
            }
            SchemaLoaded?.Invoke(info);
            return info;
        }
        catch
        {
            lock (_lock) _loading.Remove(schema);
            throw;
        }
    }

    private static long? ToLong(object? v) => v is null ? null : Convert.ToInt64(v);

    // ---------------------------------------------------------------- per-table detail (inspector, table editor)

    public async Task<List<IndexInfo>> GetIndexesAsync(string schema, string table, CancellationToken ct = default)
    {
        // IGNORED is MariaDB 10.6+; older servers and MySQL don't have the column
        const string query = """
            SELECT INDEX_NAME, NON_UNIQUE, INDEX_TYPE, COLUMN_NAME, SUB_PART, INDEX_COMMENT, COLLATION{0}
            FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = @s AND TABLE_NAME = @t ORDER BY INDEX_NAME = 'PRIMARY' DESC, INDEX_NAME, SEQ_IN_INDEX
            """;
        List<object?[]> rows;
        try { rows = await Session.QueryAsync(string.Format(query, ", IGNORED"), ct, ("@s", schema), ("@t", table)); }
        catch (MySqlConnector.MySqlException e) when (e.ErrorCode == MySqlConnector.MySqlErrorCode.BadFieldError)
        {
            rows = await Session.QueryAsync(string.Format(query, ""), ct, ("@s", schema), ("@t", table));
        }
        return [.. rows.GroupBy(r => (string)r[0]!)
            .Select(g => new IndexInfo(g.Key, Convert.ToInt64(g.First()[1]) == 0, g.First()[2] as string ?? "",
                [.. g.Select(r => (r[4] is null ? (string)r[3]! : $"{r[3]}({r[4]})") + (r[6] as string == "D" ? " DESC" : ""))],
                g.First()[5] as string ?? "", g.First().Length > 7 && g.First()[7] as string == "YES"))];
    }

    /// <summary>
    /// Column-level CHECK constraints by column (MariaDB keeps them with the column: a MODIFY without them drops them;
    /// the JSON type's json_valid() check is one). Empty where the server has no LEVEL column (MySQL, old MariaDB).
    /// </summary>
    public async Task<Dictionary<string, string>> GetColumnChecksAsync(string schema, string table, CancellationToken ct = default)
    {
        try
        {
            return (await Session.QueryAsync(
                    "SELECT CONSTRAINT_NAME, CHECK_CLAUSE FROM information_schema.CHECK_CONSTRAINTS WHERE CONSTRAINT_SCHEMA = @s AND TABLE_NAME = @t AND LEVEL = 'Column'",
                    ct, ("@s", schema), ("@t", table)))
                .ToDictionary(r => (string)r[0]!, r => (string)r[1]!, StringComparer.OrdinalIgnoreCase);
        }
        catch (MySqlConnector.MySqlException) { return [with(StringComparer.OrdinalIgnoreCase)]; }
    }

    /// <summary>CHECK constraints on the whole table (CONSTRAINT x CHECK …) by name: a MODIFY leaves them alone.</summary>
    public async Task<Dictionary<string, string>> GetTableChecksAsync(string schema, string table, CancellationToken ct = default)
    {
        try
        {
            return (await Session.QueryAsync(
                    "SELECT CONSTRAINT_NAME, CHECK_CLAUSE FROM information_schema.CHECK_CONSTRAINTS WHERE CONSTRAINT_SCHEMA = @s AND TABLE_NAME = @t AND LEVEL = 'Table'",
                    ct, ("@s", schema), ("@t", table)))
                .ToDictionary(r => (string)r[0]!, r => (string)r[1]!, StringComparer.OrdinalIgnoreCase);
        }
        catch (MySqlConnector.MySqlException) { return [with(StringComparer.OrdinalIgnoreCase)]; }
    }

    public async Task<List<ForeignKeyInfo>> GetForeignKeysAsync(string schema, string table, CancellationToken ct = default)
    {
        var rows = await Session.QueryAsync(
            """
            SELECT k.CONSTRAINT_NAME, k.COLUMN_NAME, k.REFERENCED_TABLE_SCHEMA, k.REFERENCED_TABLE_NAME, k.REFERENCED_COLUMN_NAME,
                   r.UPDATE_RULE, r.DELETE_RULE
            FROM information_schema.KEY_COLUMN_USAGE k
            JOIN information_schema.REFERENTIAL_CONSTRAINTS r
              ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME AND r.TABLE_NAME = k.TABLE_NAME
            WHERE k.TABLE_SCHEMA = @s AND k.TABLE_NAME = @t AND k.REFERENCED_TABLE_NAME IS NOT NULL
            ORDER BY k.CONSTRAINT_NAME, k.ORDINAL_POSITION
            """, ct, ("@s", schema), ("@t", table));
        return [.. rows.GroupBy(r => (string)r[0]!)
            .Select(g => new ForeignKeyInfo(g.Key, [.. g.Select(r => (string)r[1]!)], (string)g.First()[2]!, (string)g.First()[3]!,
                [.. g.Select(r => (string)r[4]!)], (string)g.First()[5]!, (string)g.First()[6]!))];
    }

    public async Task<string> GetCreateStatementAsync(string schema, string name, string objectType, CancellationToken ct = default)
    {
        var q = SqlQuote.Qualified(schema, name);
        var rows = await Session.QueryAsync($"SHOW CREATE {objectType} {q}", ct);
        if (rows.Count == 0) return "";
        // SHOW CREATE TABLE/VIEW/SEQUENCE: column 1; PROCEDURE/FUNCTION/TRIGGER: 2 (after sql_mode);
        // EVENT: 3 (after sql_mode and time_zone)
        var col = objectType switch { "TABLE" or "VIEW" or "SEQUENCE" or "DATABASE" => 1, "EVENT" => 3, _ => 2 };
        return rows[0].Length > col ? rows[0][col] as string ?? "" : "";
    }

    public async Task<List<string>> GetCharsetsAsync(CancellationToken ct = default) =>
        [.. (await Session.QueryAsync("SELECT CHARACTER_SET_NAME FROM information_schema.CHARACTER_SETS ORDER BY 1", ct)).Select(r => (string)r[0]!)];

    /// <summary>
    /// Full collation names (utf8mb4_uca1400_ai_ci): MariaDB 11 lists some in COLLATIONS without the character set,
    /// the full names are in COLLATION_CHARACTER_SET_APPLICABILITY.FULL_COLLATION_NAME. MySQL has no such column.
    /// </summary>
    public async Task<List<(string Collation, string Charset)>> GetCollationsAsync(CancellationToken ct = default)
    {
        try
        {
            return [.. (await Session.QueryAsync(
                    "SELECT DISTINCT FULL_COLLATION_NAME, CHARACTER_SET_NAME FROM information_schema.COLLATION_CHARACTER_SET_APPLICABILITY ORDER BY 1", ct))
                .Select(r => ((string)r[0]!, (string)r[1]!))];
        }
        catch (MySqlConnector.MySqlException)
        {
            return [.. (await Session.QueryAsync("SELECT COLLATION_NAME, CHARACTER_SET_NAME FROM information_schema.COLLATIONS ORDER BY 1", ct)).Select(r => ((string)r[0]!, (string)r[1]!))];
        }
    }

    public async Task<List<string>> GetEnginesAsync(CancellationToken ct = default) =>
        [.. (await Session.QueryAsync("SELECT ENGINE FROM information_schema.ENGINES WHERE SUPPORT IN ('YES','DEFAULT') ORDER BY ENGINE", ct)).Select(r => (string)r[0]!)];
}
