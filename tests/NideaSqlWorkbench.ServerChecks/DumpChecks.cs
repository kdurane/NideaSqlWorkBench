using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Transfer;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>Backups: what's dumped comes back the same, and a dump that isn't complete says so.</summary>
internal static class DumpChecks
{
    public static void Run(CheckContext c)
    {
        // a table and an alias with the schema's name, and bodies that end in (or are full of) comments
        c.Sql("CREATE TABLE t(id int primary key, v varchar(50), d decimal(40,5), b varbinary(20))");
        c.Sql("INSERT INTO t VALUES(1, 'a;b', 12345678901234567890123456789012345.12345, 0x00FF27), (2, 'it''s -- x', NULL, NULL), (3, 'back\\\\slash\\n', 0, '')");
        c.Sql($"CREATE TABLE {c.Schema}(id int, n int)");
        c.Sql("CREATE FUNCTION f1() RETURNS int DETERMINISTIC RETURN 1 -- f");
        c.Sql($"CREATE VIEW v1 AS SELECT {c.Schema}.id, coalesce({c.Schema}.n, t.v) AS x FROM {c.Schema} JOIN t ON t.id = {c.Schema}.id");
        c.Sql($"CREATE VIEW v2 AS SELECT {c.Schema}.id, {c.Schema}.v, f1() AS f FROM t {c.Schema} JOIN {c.Schema}.{c.Schema} b ON b.id = {c.Schema}.id");
        c.Sql("CREATE PROCEDURE p1() SELECT 1 -- last words");
        c.Sql("CREATE PROCEDURE p2() BEGIN SELECT ';;'; /* it's */ SELECT 2; END # hash; end");
        c.Sql("CREATE TRIGGER t1 BEFORE INSERT ON t FOR EACH ROW BEGIN SET NEW.v = 'x'; END -- done");
        c.Sql("CREATE TRIGGER t2 BEFORE UPDATE ON t FOR EACH ROW BEGIN /* a comment; */ SET NEW.v = 'y'; -- it's\nEND");
        c.Sql("CREATE EVENT e1 ON SCHEDULE EVERY 1 DAY STARTS '2030-01-01 00:00:00' DO DELETE FROM t WHERE id = 9 -- nightly");

        DumpOptions Options(string path, bool folder = false, bool gzip = false) =>
            new() { Objects = new() { [c.Schema] = [] }, OutputPath = path, SeparateFiles = folder, Compress = gzip };
        var file = Path.Combine(c.Folder, "dump.sql");
        var missing = Await(Task.Run(() => new DumpWriter(c.Endpoint).WriteAsync(Options(file), null, default)));
        c.Check("root's dump misses nothing", missing.Count == 0, string.Join("\n", missing));
        // the mariadb client cuts a statement in a version comment short at a comment inside it
        c.Check("CREATE TRIGGER isn't in a version comment", !File.ReadAllText(file).Contains("/*!50003 CREATE"));

        var before = Definitions(c, c.Schema);
        Restore(c, false, file);
        Compare(c, "restored from one file", before);
        Restore(c, true, file);
        Compare(c, "restored with continue on error", before);
        var folder = Path.Combine(c.Folder, "folder");
        Await(Task.Run(() => new DumpWriter(c.Endpoint).WriteAsync(Options(folder, folder: true, gzip: true), null, default)));
        Restore(c, false, [.. Directory.GetFiles(folder).OrderBy(f => f.Contains("_routines"))]);
        Compare(c, "restored from a compressed folder", before);

        DropDatabase(c);
        Incomplete(c, Options);
    }

    private static void Restore(CheckContext c, bool continueOnError, params string[] files)
    {
        c.Sql($"DROP DATABASE IF EXISTS {c.Other}");
        var log = new List<string>();
        try
        {
            Await(Task.Run(() => new DumpRestorer(c.Endpoint).RestoreAsync(
                new RestoreOptions { Files = files, TargetSchema = c.Other, ForceTargetSchema = true, ContinueOnError = continueOnError }, null, log.Add, default)));
        }
        catch (RestoreException) { }   // it's in the log
        c.Check("restore without errors", log.Count == 0, string.Join("\n", log));
    }

    /// <summary>Every object's definition, with the schema's name left out, and every table's rows as a checksum.</summary>
    private static Dictionary<string, string> Definitions(CheckContext c, string schema)
    {
        var result = new Dictionary<string, string>();
        c.Sql($"USE {schema}");   // SHOW CREATE leaves out the default schema's name
        void Add(string type, int column, string names)
        {
            foreach (var row in c.Rows(names))
                result[$"{type} {row[0]}".Replace(schema, "SCHEMA")] = ((string)c.Rows($"SHOW CREATE {type} `{row[0]}`")[0][column]!);
        }
        Add("PROCEDURE", 2, $"SELECT ROUTINE_NAME FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = '{schema}' AND ROUTINE_TYPE = 'PROCEDURE'");
        Add("FUNCTION", 2, $"SELECT ROUTINE_NAME FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = '{schema}' AND ROUTINE_TYPE = 'FUNCTION'");
        Add("TRIGGER", 2, $"SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = '{schema}'");
        Add("EVENT", 3, $"SELECT EVENT_NAME FROM information_schema.EVENTS WHERE EVENT_SCHEMA = '{schema}'");
        Add("VIEW", 1, $"SELECT TABLE_NAME FROM information_schema.VIEWS WHERE TABLE_SCHEMA = '{schema}'");
        Add("TABLE", 1, $"SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{schema}' AND TABLE_TYPE = 'BASE TABLE'");
        foreach (var row in c.Rows($"SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{schema}' AND TABLE_TYPE = 'BASE TABLE'"))
            result[$"rows of {row[0]}".Replace(schema, "SCHEMA")] = c.Rows($"CHECKSUM TABLE `{row[0]}`")[0][1]?.ToString() ?? "NULL";
        return result;
    }

    private static void Compare(CheckContext c, string what, Dictionary<string, string> before)
    {
        // the table named after the schema keeps its name in the copy
        var after = Definitions(c, c.Other).ToDictionary(p => p.Key.Replace(c.Schema, "SCHEMA"), p => p.Value);
        c.Sql($"USE {c.Schema}");
        var different = before.Keys.Union(after.Keys).Where(k => before.GetValueOrDefault(k) != after.GetValueOrDefault(k)).ToList();
        c.Check($"{what}: {before.Count} definitions and checksums the same", different.Count == 0,
            string.Join("\n", different.Select(k => $"{k}\n  before: {before.GetValueOrDefault(k)}\n  after:  {after.GetValueOrDefault(k)}")));
    }

    private static void DropDatabase(CheckContext c)
    {
        var file = Path.Combine(c.Folder, "drop.sql");
        File.WriteAllText(file, $"""
            /*!40000 DROP DATABASE IF EXISTS `{c.Schema}`*/;
            CREATE DATABASE /*!32312 IF NOT EXISTS*/ `{c.Schema}`;
            USE `{c.Schema}`;
            CREATE TABLE `only_here`(id int);
            """);
        Restore(c, false, file);
        c.Same("restoring into another schema leaves the dump's own alone", $"{c.Schema}:0,{c.Other}:1",
            string.Join(',', new[] { c.Schema, c.Other }.Select(s => $"{s}:{c.Value($"SELECT IF(COUNT(*) = 0, 'gone', SUM(TABLE_NAME = 'only_here')) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{s}'")}")));
    }

    private static void Incomplete(CheckContext c, Func<string, bool, bool, DumpOptions> options)
    {
        const string user = Prefix + "user";
        c.Sql($"DROP USER IF EXISTS {user}@'%'");
        c.Sql($"CREATE USER {user}@'%' IDENTIFIED BY 'x'");
        try
        {
            var limited = new DbEndpoint(new ConnectionProfile { Port = c.Profile.Port, User = user }, "x");
            var file = Path.Combine(c.Folder, "limited.sql");
            IReadOnlyList<string> Dump(DumpOptions o) => Await(Task.Run(() => new DumpWriter(limited).WriteAsync(o, null, default)));

            c.Sql($"GRANT SELECT, SHOW VIEW, LOCK TABLES ON {c.Schema}.* TO {user}@'%'");
            var missing = Dump(options(file, false, false));
            c.Check("kinds of object the account can't see are reported", missing.Count == 3, string.Join("\n", missing));
            c.Same("  in the file too", "3", File.ReadLines(file).Count(l => l.StartsWith("-- NOT INCLUDED")).ToString());
            c.Sql($"GRANT EXECUTE, TRIGGER, EVENT ON {c.Schema}.* TO {user}@'%'");
            missing = Dump(options(file, false, false));
            c.Check("routines it can't read are reported by name", missing.Count == 3 && missing.All(m => m.Contains("isn't allowed to read")), string.Join("\n", missing));

            c.Sql($"REVOKE SHOW VIEW ON {c.Schema}.* FROM {user}@'%'");   // now the dump fails at the views
            var folder = Path.Combine(c.Folder, "limited");
            Directory.CreateDirectory(folder);
            var inFolder = Path.Combine(folder, $"{c.Schema}_t.sql");
            File.WriteAllText(file, "PREVIOUS");
            File.WriteAllText(inFolder, "PREVIOUS");
            foreach (var (o, old) in new[] { (options(file, false, false), file), (options(folder, true, false), inFolder) })
            {
                var failed = false;
                try { Dump(o); }
                catch (MySqlConnector.MySqlException) { failed = true; }
                c.Check($"a failed dump leaves the earlier one ({(o.SeparateFiles ? "folder" : "file")})", failed && File.ReadAllText(old) == "PREVIOUS");
            }
            using var cancel = new CancellationTokenSource();
            var cancelled = false;
            try { Await(Task.Run(() => new DumpWriter(c.Endpoint).WriteAsync(options(file, false, false), new OnProgress(cancel.Cancel), cancel.Token))); }
            catch (OperationCanceledException) { cancelled = true; }
            c.Check("  as does a cancelled one", cancelled && File.ReadAllText(file) == "PREVIOUS");
            c.Check("  and no .partial files", Directory.GetFiles(c.Folder, "*.partial", SearchOption.AllDirectories).Length == 0);
        }
        finally { c.Sql($"DROP USER {user}@'%'"); }
    }

    private sealed class OnProgress(Action action) : IProgress<DumpProgress>
    {
        public void Report(DumpProgress value) => action();
    }
}
