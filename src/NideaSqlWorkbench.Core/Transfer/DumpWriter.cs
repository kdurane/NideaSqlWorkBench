using System.IO.Compression;
using System.Text;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Sql;
using MySqlConnector;

namespace NideaSqlWorkbench.Core.Transfer;

public sealed class DumpOptions
{
    /// <summary>schema → tables and views to dump (empty list = all of them). A schema with no tables still gets its
    /// CREATE DATABASE, routines and events.</summary>
    public Dictionary<string, List<string>> Objects { get; init; } = [];
    /// <summary>CREATE TABLE / CREATE VIEW statements.</summary>
    public bool IncludeStructure { get; init; } = true;
    /// <summary>Table rows (INSERTs).</summary>
    public bool IncludeData { get; init; } = true;
    /// <summary>"schema.table" (lower case) whose rows are skipped even when <see cref="IncludeData"/> is on (log tables…).</summary>
    public HashSet<string> SkipDataFor { get; init; } = [with(StringComparer.OrdinalIgnoreCase)];
    public bool IncludeViews { get; init; } = true;
    public bool IncludeCreateSchema { get; init; } = true;
    public bool IncludeRoutines { get; init; } = true;
    public bool IncludeEvents { get; init; } = true;
    public bool IncludeTriggers { get; init; } = true;
    public bool AddDropStatements { get; init; } = true;
    /// <summary>Leave out DEFINER=user@host, so the dump loads on a server without those accounts.</summary>
    public bool StripDefiners { get; init; }
    /// <summary>START TRANSACTION WITH CONSISTENT SNAPSHOT (a consistent dump of InnoDB tables without locking).</summary>
    public bool SingleTransaction { get; init; } = true;
    /// <summary>LOCK TABLES … WRITE around each table's INSERTs (mysqldump's --add-locks: faster loads).</summary>
    public bool AddLocks { get; init; } = true;
    /// <summary>Rows go into one INSERT until it reaches this size.</summary>
    public int MaxInsertBytes { get; init; } = 1024 * 1024;
    public bool Compress { get; init; }
    /// <summary>A single .sql file, or (if <see cref="SeparateFiles"/>) a folder with schema_table.sql files.</summary>
    public required string OutputPath { get; init; }
    public bool SeparateFiles { get; init; }

    public static string Key(string schema, string table) => schema + "." + table;
}

public sealed record DumpProgress(string Schema, string Object, long Rows, long TotalRowsEstimate, int ObjectIndex, int ObjectCount, long Bytes);

/// <summary>
/// Writes SQL dumps the way mysqldump does (so the mysql client, Workbench and our own restore can load them):
/// version comments that set and restore session variables, DROP/CREATE, extended INSERTs, routines and triggers in
/// DELIMITER blocks. Uses its own connection, reading tables in one consistent snapshot. A folder dump is laid out as
/// Workbench's "dump project folder": schema_table.sql per table, schema_routines.sql for views, routines and events.
/// Everything is written as name.sql.partial and takes its real name only once the whole dump is done: a dump that
/// fails or is cancelled leaves no file that looks complete, and an earlier dump of that name stays as it was.
/// </summary>
public sealed class DumpWriter(DbEndpoint endpoint)
{
    /// <returns>What this account couldn't read and so isn't in the dump (also noted in the file); empty if all of it is.</returns>
    public async Task<IReadOnlyList<string>> WriteAsync(DumpOptions options, IProgress<DumpProgress>? progress, CancellationToken ct)
    {
        await endpoint.PrepareAsync(ct);
        var cs = endpoint.Build("");
        cs.AllowZeroDateTime = true;
        cs.ConvertZeroDateTime = false;
        await using var conn = new MySqlConnection(cs.ConnectionString);
        await conn.OpenAsync(ct);
        await Exec(conn, "SET SESSION net_write_timeout = 600, SESSION net_read_timeout = 600, SESSION time_zone = '+00:00'", ct);
        if (options.SingleTransaction)
        {
            await Exec(conn, "SET SESSION TRANSACTION ISOLATION LEVEL REPEATABLE READ", ct);
            await Exec(conn, "START TRANSACTION WITH CONSISTENT SNAPSHOT", ct);
        }

        // what to dump, with row estimates for progress
        var plan = new List<(string Schema, string Name, bool IsView, long Rows)>();
        foreach (var (schema, tables) in options.Objects)
        {
            await using var cmd = new MySqlCommand("SELECT TABLE_NAME, TABLE_TYPE, TABLE_ROWS FROM information_schema.TABLES WHERE TABLE_SCHEMA = @s ORDER BY TABLE_TYPE = 'VIEW', TABLE_NAME", conn);
            cmd.Parameters.AddWithValue("@s", schema);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var name = r.GetString(0);
                if (tables.Count > 0 && !tables.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                var isView = r.GetString(1) == "VIEW";
                if (isView && !(options.IncludeViews && options.IncludeStructure)) continue;
                plan.Add((schema, name, isView, r.IsDBNull(2) ? 0 : Convert.ToInt64(r.GetValue(2))));
            }
        }
        bool WantsData(string schema, string table) => options.IncludeData && !options.SkipDataFor.Contains(DumpOptions.Key(schema, table));
        var totalRows = plan.Where(p => !p.IsView && WantsData(p.Schema, p.Name)).Sum(p => p.Rows);
        long rowsDone = 0;
        var index = 0;

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string FileFor(string name)
        {
            var baseName = Safe(name);
            var candidate = baseName;
            for (var n = 2; !usedNames.Add(candidate); n++) candidate = $"{baseName}_{n}";
            return Path.Combine(options.OutputPath, candidate + ".sql" + (options.Compress ? ".gz" : ""));
        }

        var files = new List<DumpFile>();
        Task<DumpFile> OpenAsync(string path) => DumpFile.OpenAsync(path, options.Compress, conn.ServerVersion, files.Add);
        var missing = new List<string>();
        async Task Missing(DumpFile? file, string what)
        {
            missing.Add(what);
            if (file is not null) await file.WriteAsync($"-- NOT INCLUDED: {what.ReplaceLineEndings(" ")}\n\n");
        }

        if (options.SeparateFiles) Directory.CreateDirectory(options.OutputPath);
        try
        {
            var single = options.SeparateFiles ? null : await OpenAsync(options.OutputPath);
            var grants = options.IncludeStructure ? await GrantsAsync(conn, ct) : [];
            foreach (var schema in options.Objects.Keys)
            {
                var items = plan.Where(p => p.Schema == schema).ToList();
                // schema_routines.sql is the views/routines file (as in Workbench's folders): a table called
                // "routines" gets schema_routines_2.sql, so the restore still loads that file last
                var routinesFile = Safe($"{schema}_routines");
                usedNames.Add(routinesFile);
                if (single is not null) await WriteSchemaHeaderAsync(conn, single, schema, options, ct);
                foreach (var kind in HiddenKinds(grants, schema, options))
                    await Missing(single, $"{schema}: this account may not see all {kind} (it lacks the privilege), so any it can't see are missing");

                // tables first; views, routines and events after them (views may use tables, functions and each other)
                var views = new List<string>();
                foreach (var item in items)
                {
                    ct.ThrowIfCancellationRequested();
                    index++;
                    if (item.IsView) { views.Add(item.Name); continue; }
                    var data = WantsData(schema, item.Name);
                    var triggers = options.IncludeTriggers && options.IncludeStructure;
                    if (!options.IncludeStructure && !data && !triggers) continue;
                    var file = single ?? await OpenAsync(FileFor($"{schema}_{item.Name}"));
                    if (single is null) await WriteSchemaHeaderAsync(conn, file, schema, options, ct);
                    progress?.Report(new DumpProgress(schema, item.Name, rowsDone, totalRows, index, plan.Count, file.Bytes));
                    if (options.IncludeStructure) await WriteTableStructureAsync(conn, file, schema, item.Name, options, ct);
                    if (data)
                        rowsDone = await WriteTableDataAsync(conn, file, schema, item.Name, options,
                            n => progress?.Report(new DumpProgress(schema, item.Name, n, totalRows, index, plan.Count, file.Bytes)), rowsDone, ct);
                    if (triggers) await WriteTriggersAsync(conn, file, schema, item.Name, options, w => Missing(file, w), ct);
                    if (single is null) await file.CompleteAsync();
                }

                var routines = options.IncludeStructure && options.IncludeRoutines;
                var events = options.IncludeStructure && options.IncludeEvents;
                if (views.Count == 0 && !routines && !events) continue;
                var target = single ?? await OpenAsync(Path.Combine(options.OutputPath, routinesFile + ".sql" + (options.Compress ? ".gz" : "")));
                if (single is null) await WriteSchemaHeaderAsync(conn, target, schema, options, ct);
                // routines before views: a view that calls a function can't be created until the function exists,
                // while a routine's body isn't checked when it's created (it may use views made after it)
                if (routines) await WriteRoutinesAsync(conn, target, schema, options, w => Missing(target, w), ct);
                foreach (var v in await OrderViewsAsync(conn, schema, views, ct))
                    await WriteViewAsync(conn, target, schema, v, options, ct);
                if (events) await WriteEventsAsync(conn, target, schema, options, w => Missing(target, w), ct);
                if (single is null) await target.CompleteAsync();
            }
            if (single is not null) await single.CompleteAsync();
            ct.ThrowIfCancellationRequested();
            foreach (var f in files) f.TakeName();
        }
        finally
        {
            foreach (var f in files) await f.DisposeAsync();   // whatever didn't get its name is deleted
        }
        return missing;
    }

    /// <summary>The account's own grants (its roles' included), or none if they can't be read.</summary>
    private static async Task<List<string>> GrantsAsync(MySqlConnection conn, CancellationToken ct)
    {
        try { return [.. (await Rows(conn, "SHOW GRANTS", ct)).Select(r => r[0] as string ?? "")]; }
        catch (MySqlException) { return []; }
    }

    /// <summary>
    /// The kinds of object the account may not see all of. The server doesn't say: without the privilege they're just
    /// not listed, and the dump would look complete.
    /// </summary>
    private static IEnumerable<string> HiddenKinds(List<string> grants, string schema, DumpOptions o)
    {
        if (grants.Count == 0) yield break;
        if (o.IncludeTriggers && !GrantSql.Covers(grants, schema, "TRIGGER")) yield return "triggers";
        if (o.IncludeEvents && !GrantSql.Covers(grants, schema, "EVENT")) yield return "events";
        if (o.IncludeRoutines && !GrantSql.Covers(grants, schema, "EXECUTE", "CREATE ROUTINE", "ALTER ROUTINE", "SHOW CREATE ROUTINE")
            && !GrantSql.Covers(grants, "mysql", "SELECT") && !grants.Any(g => g.Contains(" ON `mysql`.`proc` ", StringComparison.OrdinalIgnoreCase)))
            yield return "procedures and functions";
    }

    private static string Definer(string create, DumpOptions o) => o.StripDefiners ? SqlNames.StripDefiner(create) : create;

    private static string Safe(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private static async Task Exec(MySqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new MySqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<List<object?[]>> Rows(MySqlConnection conn, string sql, CancellationToken ct, params (string, object)[] args)
    {
        await using var cmd = new MySqlCommand(sql, conn);
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<object?[]>();
        while (await r.ReadAsync(ct))
        {
            var row = new object?[r.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = r.IsDBNull(i) ? null : r.GetValue(i);
            list.Add(row);
        }
        return list;
    }

    private static async Task WriteSchemaHeaderAsync(MySqlConnection conn, DumpFile f, string schema, DumpOptions o, CancellationToken ct)
    {
        await f.WriteAsync($"--\n-- Current Database: {SqlQuote.Identifier(schema)}\n--\n\n");
        if (o.IncludeCreateSchema)
        {
            var create = await Rows(conn, $"SHOW CREATE DATABASE {SqlQuote.Identifier(schema)}", ct);
            var sql = create.Count > 0 ? create[0][1] as string ?? "" : "";
            sql = sql.Replace("CREATE DATABASE ", "CREATE DATABASE /*!32312 IF NOT EXISTS*/ ");
            await f.WriteAsync(sql + ";\n\n");
        }
        await f.WriteAsync($"USE {SqlQuote.Identifier(schema)};\n\n");
    }

    private static async Task WriteTableStructureAsync(MySqlConnection conn, DumpFile f, string schema, string table, DumpOptions o, CancellationToken ct)
    {
        var rows = await Rows(conn, $"SHOW CREATE TABLE {SqlQuote.Qualified(schema, table)}", ct);
        var create = rows.Count > 0 ? rows[0][1] as string ?? "" : "";
        await f.WriteAsync($"--\n-- Table structure for table {SqlQuote.Identifier(table)}\n--\n\n");
        if (o.AddDropStatements) await f.WriteAsync($"DROP TABLE IF EXISTS {SqlQuote.Identifier(table)};\n");
        await f.WriteAsync("/*!40101 SET @saved_cs_client     = @@character_set_client */;\n/*!40101 SET character_set_client = utf8mb4 */;\n");
        await f.WriteAsync(create + ";\n/*!40101 SET character_set_client = @saved_cs_client */;\n\n");
    }

    private static async Task<long> WriteTableDataAsync(MySqlConnection conn, DumpFile f, string schema, string table, DumpOptions o,
        Action<long> report, long rowsBefore, CancellationToken ct)
    {
        // generated columns can't be inserted: name the others. INVISIBLE ones aren't in SELECT * or a bare
        // INSERT … VALUES, so with any of those the columns are named too (or their data would be lost).
        var cols = await Rows(conn,
            "SELECT COLUMN_NAME, EXTRA FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = @s AND TABLE_NAME = @t ORDER BY ORDINAL_POSITION",
            ct, ("@s", schema), ("@t", table));
        var insertable = cols.Where(c => !((c[1] as string ?? "").Contains("GENERATED", StringComparison.OrdinalIgnoreCase) ||
                                            (c[1] as string ?? "").Contains("VIRTUAL", StringComparison.OrdinalIgnoreCase) ||
                                            (c[1] as string ?? "").Contains("PERSISTENT", StringComparison.OrdinalIgnoreCase) ||
                                            (c[1] as string ?? "").Contains("STORED", StringComparison.OrdinalIgnoreCase)))
            .Select(c => (string)c[0]!).ToList();
        if (insertable.Count == 0) return rowsBefore;
        var allColumns = insertable.Count == cols.Count && !cols.Any(c => (c[1] as string ?? "").Contains("INVISIBLE", StringComparison.OrdinalIgnoreCase));
        var columnList = allColumns ? "" : $" ({string.Join(", ", insertable.Select(SqlQuote.Identifier))})";
        var select = allColumns ? "*" : string.Join(", ", insertable.Select(SqlQuote.Identifier));

        var q = SqlQuote.Identifier(table);
        await f.WriteAsync($"--\n-- Dumping data for table {q}\n--\n\n");
        if (o.AddLocks) await f.WriteAsync($"LOCK TABLES {q} WRITE;\n");
        await f.WriteAsync($"/*!40000 ALTER TABLE {q} DISABLE KEYS */;\n");

        await using var cmd = new MySqlCommand($"SELECT {select} FROM {SqlQuote.Qualified(schema, table)}", conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var prefix = $"INSERT INTO {q}{columnList} VALUES ";
        var sb = new StringBuilder();
        long rows = 0;
        var lastReport = Environment.TickCount64;
        while (await r.ReadAsync(ct))
        {
            sb.Append(sb.Length == 0 ? prefix : ",");
            sb.Append('(');
            for (var i = 0; i < r.FieldCount; i++)
            {
                if (i > 0) sb.Append(',');
                if (!r.IsDBNull(i) && r.GetFieldType(i) == typeof(decimal))
                {
                    sb.Append(r.GetMySqlDecimal(i).ToString());   // exact: decimal rounds past 28 digits
                    continue;
                }
                object? v;
                try { v = r.IsDBNull(i) ? null : DbSession.PlainDate(r, i, r.GetValue(i)); }
                catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { v = r.GetString(i); }
                sb.Append(SqlQuote.DumpLiteral(v));
            }
            sb.Append(')');
            rows++;
            if (sb.Length >= o.MaxInsertBytes)
            {
                sb.Append(";\n");
                await f.WriteAsync(sb.ToString());
                sb.Clear();
            }
            if (Environment.TickCount64 - lastReport > 250)
            {
                report(rowsBefore + rows);
                lastReport = Environment.TickCount64;
            }
        }
        if (sb.Length > 0)
        {
            sb.Append(";\n");
            await f.WriteAsync(sb.ToString());
        }
        await f.WriteAsync($"/*!40000 ALTER TABLE {q} ENABLE KEYS */;\n");
        await f.WriteAsync(o.AddLocks ? "UNLOCK TABLES;\n\n" : "\n");
        report(rowsBefore + rows);
        return rowsBefore + rows;
    }

    private static async Task WriteTriggersAsync(MySqlConnection conn, DumpFile f, string schema, string table, DumpOptions o, Func<string, Task> missing, CancellationToken ct)
    {
        var triggers = await Rows(conn, "SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = @s AND EVENT_OBJECT_TABLE = @t ORDER BY ACTION_ORDER",
            ct, ("@s", schema), ("@t", table));
        foreach (var t in triggers)
        {
            var name = (string)t[0]!;
            var create = await Rows(conn, $"SHOW CREATE TRIGGER {SqlQuote.Qualified(schema, name)}", ct);
            if (create.Count == 0 || create[0][2] is not string body)
            {
                await missing($"trigger {schema}.{name}: its definition can't be read");
                continue;
            }
            await f.WriteAsync(WithSqlMode(create[0][1] as string, null, $"DELIMITER ;;\n{Definer(body, o)}\n;;\nDELIMITER ;\n"));
        }
    }

    /// <summary>
    /// Routines, triggers and events keep the sql_mode (events also the time zone) they were created with, and it
    /// changes what they do (PIPES_AS_CONCAT turns || into concatenation, strict modes make bad values errors):
    /// set it around the CREATE as mysqldump does, or the restore would recreate them with the dump's own mode.
    /// What ends the statement goes on a line of its own: a body may end in a "-- comment", which would swallow it.
    /// No /*!50003 ... */ around the CREATE: the mariadb client cuts it short at a /* comment */ in the body.
    /// </summary>
    private static string WithSqlMode(string? sqlMode, string? timeZone, string create)
    {
        if (sqlMode is null) return create + "\n";
        var sb = new StringBuilder();
        sb.Append("/*!50003 SET @saved_sql_mode = @@sql_mode */ ;\n");
        sb.Append($"/*!50003 SET sql_mode = {SqlQuote.String(sqlMode)} */ ;\n");
        if (timeZone is not null)
            sb.Append("/*!50106 SET @save_time_zone = @@TIME_ZONE */ ;\n").Append($"/*!50106 SET TIME_ZONE = {SqlQuote.String(timeZone)} */ ;\n");
        sb.Append(create);
        sb.Append("/*!50003 SET sql_mode = @saved_sql_mode */ ;\n");
        if (timeZone is not null) sb.Append("/*!50106 SET TIME_ZONE = @save_time_zone */ ;\n");
        return sb.Append('\n').ToString();
    }

    private static async Task<List<string>> OrderViewsAsync(MySqlConnection conn, string schema, List<string> views, CancellationToken ct)
    {
        if (views.Count < 2) return views;
        var defs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in await Rows(conn, "SELECT TABLE_NAME, VIEW_DEFINITION FROM information_schema.VIEWS WHERE TABLE_SCHEMA = @s", ct, ("@s", schema)))
            defs[(string)r[0]!] = r[1] as string ?? "";
        // a view comes after the views it mentions
        var ordered = new List<string>();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string v)
        {
            if (ordered.Contains(v, StringComparer.OrdinalIgnoreCase) || !visiting.Add(v)) return;
            var def = defs.GetValueOrDefault(v, "");
            foreach (var other in views)
                if (!other.Equals(v, StringComparison.OrdinalIgnoreCase) && def.Contains("`" + other + "`", StringComparison.OrdinalIgnoreCase))
                    Visit(other);
            ordered.Add(v);
        }
        foreach (var v in views) Visit(v);
        return ordered;
    }

    private static async Task WriteViewAsync(MySqlConnection conn, DumpFile f, string schema, string view, DumpOptions o, CancellationToken ct)
    {
        var create = await Rows(conn, $"SHOW CREATE VIEW {SqlQuote.Qualified(schema, view)}", ct);
        if (create.Count == 0) return;
        var q = SqlQuote.Identifier(view);
        await f.WriteAsync($"--\n-- View {q}\n--\n\n");
        if (o.AddDropStatements) await f.WriteAsync($"/*!50001 DROP VIEW IF EXISTS {q}*/;\n/*!50001 DROP TABLE IF EXISTS {q}*/;\n");
        await f.WriteAsync($"/*!50001 {Definer(SqlNames.StripSchema(create[0][1] as string ?? "", schema), o)} */;\n\n");
    }

    private static async Task WriteRoutinesAsync(MySqlConnection conn, DumpFile f, string schema, DumpOptions o, Func<string, Task> missing, CancellationToken ct)
    {
        var routines = await Rows(conn, "SELECT ROUTINE_NAME, ROUTINE_TYPE FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @s ORDER BY ROUTINE_TYPE, ROUTINE_NAME", ct, ("@s", schema));
        if (routines.Count == 0) return;
        await f.WriteAsync("--\n-- Routines\n--\n\n");
        foreach (var r in routines)
        {
            var name = (string)r[0]!;
            var type = (string)r[1]!;
            var create = await Rows(conn, $"SHOW CREATE {type} {SqlQuote.Qualified(schema, name)}", ct);
            if (create.Count == 0 || create[0][2] is not string body)   // NULL without privileges
            {
                await missing($"{type.ToLowerInvariant()} {schema}.{name}: this account isn't allowed to read its definition");
                continue;
            }
            if (o.AddDropStatements) await f.WriteAsync($"/*!50003 DROP {type} IF EXISTS {SqlQuote.Identifier(name)} */;\n");
            await f.WriteAsync(WithSqlMode(create[0][1] as string, null, $"DELIMITER ;;\n{Definer(body, o)}\n;;\nDELIMITER ;\n"));
        }
    }

    private static async Task WriteEventsAsync(MySqlConnection conn, DumpFile f, string schema, DumpOptions o, Func<string, Task> missing, CancellationToken ct)
    {
        var events = await Rows(conn, "SELECT EVENT_NAME FROM information_schema.EVENTS WHERE EVENT_SCHEMA = @s ORDER BY EVENT_NAME", ct, ("@s", schema));
        if (events.Count == 0) return;
        await f.WriteAsync("--\n-- Events\n--\n\n");
        foreach (var e in events)
        {
            var name = (string)e[0]!;
            var create = await Rows(conn, $"SHOW CREATE EVENT {SqlQuote.Qualified(schema, name)}", ct);
            if (create.Count == 0 || create[0][3] is not string body)
            {
                await missing($"event {schema}.{name}: its definition can't be read");
                continue;
            }
            if (o.AddDropStatements) await f.WriteAsync($"/*!50106 DROP EVENT IF EXISTS {SqlQuote.Identifier(name)} */;\n");
            await f.WriteAsync(WithSqlMode(create[0][1] as string, create[0][2] as string,
                $"DELIMITER ;;\n{Definer(body, o)}\n;;\nDELIMITER ;\n"));
        }
    }

    /// <summary>
    /// One output file with mysqldump's header and footer, written as path.partial: <see cref="CompleteAsync"/> ends it,
    /// <see cref="TakeName"/> gives it its real name. Disposed without that, it's deleted.
    /// </summary>
    private sealed class DumpFile : IAsyncDisposable
    {
        private readonly Stream _stream;
        private readonly CountingStream _counter;
        private readonly StreamWriter _writer;
        private readonly string _path;
        private string PartialPath => _path + ".partial";
        private bool _closed, _named;

        private DumpFile(string path, Stream stream, CountingStream counter)
        {
            _path = path;
            _stream = stream;
            _counter = counter;
            _writer = new StreamWriter(stream, new UTF8Encoding(false), 1 << 16);
        }

        public long Bytes => _counter.Count;

        public static async Task<DumpFile> OpenAsync(string path, bool compress, string serverVersion, Action<DumpFile> opened)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var fs = new FileStream(path + ".partial", FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            var counter = new CountingStream(fs);
            Stream s = compress ? new GZipStream(counter, CompressionLevel.Fastest) : counter;
            var f = new DumpFile(path, s, counter);
            opened(f);
            await f.WriteAsync($"""
                -- Nidea SQL Workbench dump
                -- Server version: {serverVersion}
                -- Dumped: {DateTime.Now:yyyy-MM-dd HH:mm:ss}

                /*!40101 SET @OLD_CHARACTER_SET_CLIENT=@@CHARACTER_SET_CLIENT */;
                /*!40101 SET @OLD_CHARACTER_SET_RESULTS=@@CHARACTER_SET_RESULTS */;
                /*!40101 SET @OLD_COLLATION_CONNECTION=@@COLLATION_CONNECTION */;
                /*!40101 SET NAMES utf8mb4 */;
                /*!40103 SET @OLD_TIME_ZONE=@@TIME_ZONE */;
                /*!40103 SET TIME_ZONE='+00:00' */;
                /*!40014 SET @OLD_UNIQUE_CHECKS=@@UNIQUE_CHECKS, UNIQUE_CHECKS=0 */;
                /*!40014 SET @OLD_FOREIGN_KEY_CHECKS=@@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS=0 */;
                /*!40101 SET @OLD_SQL_MODE=@@SQL_MODE, SQL_MODE='NO_AUTO_VALUE_ON_ZERO' */;
                /*!40111 SET @OLD_SQL_NOTES=@@SQL_NOTES, SQL_NOTES=0 */;


                """);
            return f;
        }

        public Task WriteAsync(string text) => _writer.WriteAsync(text);

        /// <summary>Writes the footer and closes the file.</summary>
        public async Task CompleteAsync()
        {
            await _writer.WriteAsync("""
                /*!40103 SET TIME_ZONE=@OLD_TIME_ZONE */;
                /*!40101 SET SQL_MODE=@OLD_SQL_MODE */;
                /*!40014 SET FOREIGN_KEY_CHECKS=@OLD_FOREIGN_KEY_CHECKS */;
                /*!40014 SET UNIQUE_CHECKS=@OLD_UNIQUE_CHECKS */;
                /*!40101 SET CHARACTER_SET_CLIENT=@OLD_CHARACTER_SET_CLIENT */;
                /*!40101 SET CHARACTER_SET_RESULTS=@OLD_CHARACTER_SET_RESULTS */;
                /*!40101 SET COLLATION_CONNECTION=@OLD_COLLATION_CONNECTION */;
                /*!40111 SET SQL_NOTES=@OLD_SQL_NOTES */;

                -- Dump completed

                """);
            await _writer.FlushAsync();
            await _writer.DisposeAsync();
            await _stream.DisposeAsync();
            _closed = true;
        }

        public void TakeName()
        {
            File.Move(PartialPath, _path, overwrite: true);
            _named = true;
        }

        public async ValueTask DisposeAsync()
        {
            if (_named) return;
            try
            {
                if (!_closed) await _writer.DisposeAsync();
            }
            catch (IOException) { /* disk full: that's already the error being reported */ }
            finally
            {
                try { File.Delete(PartialPath); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}

/// <summary>Counts bytes going through (for progress).</summary>
internal sealed class CountingStream(Stream inner) : Stream
{
    public long Count { get; private set; }
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
    public override int Read(byte[] buffer, int offset, int count) { var n = inner.Read(buffer, offset, count); Count += n; return n; }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { var n = await inner.ReadAsync(buffer, ct); Count += n; return n; }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); Count += count; }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) { await inner.WriteAsync(buffer, ct); Count += buffer.Length; }
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    public override async ValueTask DisposeAsync() { await inner.DisposeAsync(); await base.DisposeAsync(); }
}
