using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Core.Transfer;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>The tools' own logic: syntax check, data search, schema compare and copy, partitions, cell expressions.</summary>
internal static class CoreToolChecks
{
    public static void Run(CheckContext c)
    {
        Syntax(c);
        Partitions(c);
        Expressions(c);
        Search(c);
        Compare(c);
        Copy(c);
    }

    private static void Syntax(CheckContext c)
    {
        var checker = new SyntaxChecker(c.Endpoint);
        SyntaxError? Check(string sql) => Await(Task.Run(() => checker.CheckAsync(sql, default)));
        c.Sql("CREATE TABLE syn(id int primary key)");
        foreach (var ok in new[]
                 {
                     "SELECT * FROM nosuch WHERE a = 1", "CREATE PROCEDURE p() BEGIN DECLARE a INT; SELECT 1; END", "CREATE TRIGGER t BEFORE INSERT ON x FOR EACH ROW SET NEW.a = 1",
                     "USE mysql", "LOCK TABLES a READ", "START TRANSACTION", "SELECT 'it''s \\'q\\'', ? -- c", "CREATE EVENT e ON SCHEDULE EVERY 1 DAY DO SELECT 1", "BEGIN NOT ATOMIC SELECT 1; END",
                 })
            c.Check($"valid: {ok}", Check(ok) is null, Check(ok));
        var bad = Check("SELECT id\nFORM syn");
        c.Check("a mistake is found where it is", bad is { Start: > 9 } && "SELECT id\nFORM syn".Substring(bad.Start, bad.Length) == "syn", bad);
        c.Check("an unfinished statement", Check("SELECT id FROM")?.Message == "The statement isn't finished.", Check("SELECT id FROM"));
        Check($"INSERT INTO {c.Schema}.syn VALUES (1)");
        Check($"DROP TABLE {c.Schema}.syn");
        c.Same("checking runs nothing", "0", c.Value("SELECT COUNT(*) FROM syn"));
        c.Check("a password isn't sent", Check("CREATE USER a IDENTIFIED BY 'x' FORM") is null);
        Await(checker.DisposeAsync().AsTask());
    }

    private static TableDef Def(CheckContext c, string table)
    {
        var cache = c.Connection.Schemas;
        cache.Invalidate(c.Schema);
        var t = Await(cache.GetSchemaAsync(c.Schema)).FindTable(table)!;
        return TableDef.From(t, Await(cache.GetIndexesAsync(c.Schema, table)), Await(cache.GetForeignKeysAsync(c.Schema, table)), Await(cache.GetColumnChecksAsync(c.Schema, table)),
            PartitionScheme.ClauseOf(Await(cache.GetCreateStatementAsync(c.Schema, table, "TABLE"))));
    }

    private static void Partitions(CheckContext c)
    {
        c.Sql("CREATE TABLE pt(id int, y int, PRIMARY KEY (id, y)) PARTITION BY RANGE(y) (PARTITION p0 VALUES LESS THAN (10) COMMENT 'it''s', PARTITION p1 VALUES LESS THAN (20))");
        c.Sql("INSERT INTO pt VALUES (1, 5), (2, 15)");
        var def = Def(c, "pt");
        var scheme = PartitionScheme.Parse(def.Partitioning);
        c.Check("partitions are read", scheme is { Method: "RANGE", Partitions: [{ Comment: "it's" }, { Values: "20" }] }, def.Partitioning);
        void Alter(TableDef to)
        {
            foreach (var s in DdlGenerator.AlterSteps(def, to)) c.Sql(s.Sql);
            def = Def(c, "pt");
        }
        var more = def with { Partitioning = (scheme! with { Partitions = [.. scheme.Partitions, new("p2", "MAXVALUE")] }).ToSql() };
        c.Check("a partition at the end is only added", DdlGenerator.AlterTable(def, more).Contains("ADD PARTITION"));
        Alter(more);
        c.Same("  and there", "3", c.Value("SELECT COUNT(*) FROM information_schema.PARTITIONS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'pt'"));
        var current = PartitionScheme.Parse(def.Partitioning)!;
        Alter(def with { Partitioning = (current with { Partitions = [.. current.Partitions.Skip(1)] }).ToSql() });
        c.Same("taking a partition off keeps its rows", "2", c.Value("SELECT COUNT(*) FROM pt"));
        current = PartitionScheme.Parse(def.Partitioning)!;
        var narrow = def with { Partitioning = (current with { Partitions = [current.Partitions[0] with { Values = "10" }] }).ToSql() };
        var error = "";
        foreach (var s in DdlGenerator.AlterSteps(def, narrow)) error = c.Try(s.Sql);
        c.Check("rows that fit no partition stop it", error.Length > 0 && c.Value("SELECT COUNT(*) FROM pt") == "2", error);
        Alter(def with { Partitioning = "PARTITION BY KEY ()\nPARTITIONS 4", Comment = "keyed" });
        c.Same("another method, with another change", "keyed 4", c.Value("SELECT CONCAT(t.TABLE_COMMENT, ' ', COUNT(*)) FROM information_schema.PARTITIONS p JOIN information_schema.TABLES t USING (TABLE_SCHEMA, TABLE_NAME) WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'pt'"));
        c.Same("  read back the same", "", DdlGenerator.AlterTable(def, def with { Partitioning = "PARTITION BY KEY() PARTITIONS 4" }));
        Alter(def with { Partitioning = "", Columns = [.. def.Columns.Take(1)], Indexes = [def.Indexes[0] with { Columns = ["id"] }] });
        c.Check("partitioning off, with the key it needed", def.Partitioning == "" && c.Value("SELECT COUNT(*) FROM pt") == "2");
        c.Sql(DdlGenerator.CreateTable(def with { Name = "pt2", Partitioning = "PARTITION BY HASH (id) PARTITIONS 3" }));
        c.Same("a new partitioned table", "3", c.Value("SELECT COUNT(*) FROM information_schema.PARTITIONS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'pt2'"));
        c.Same("online options are taken", "", c.Try(DdlGenerator.AlterTable(def, def with { Columns = [.. def.Columns, new ColumnDef { Name = "z" }] }, "INSTANT", "NONE")));
    }

    private static void Expressions(CheckContext c)
    {
        c.Sql("CREATE TABLE ex(id varchar(36) primary key, n varchar(40))");
        c.Sql("INSERT INTO ex VALUES ('a', 'x')");
        var data = new EditableResult(c.Query("SELECT * FROM ex"), c.Schema);
        data.TrySetText(data.Rows[0], 1, @"\func CONCAT('a;', 1 + 1)", out _, expressions: true);
        var added = data.AddRow();
        data.TrySetText(added, 0, @"\func UUID()", out _, expressions: true);
        foreach (var s in data.GenerateStatements()) c.Sql(s);
        c.Same("an expression typed in a cell", "a;2", c.Value("SELECT n FROM ex WHERE id = 'a'"));
        c.Same("  and as a new row's key", "36", c.Value("SELECT LENGTH(id) FROM ex WHERE id <> 'a'"));
    }

    private static void Search(CheckContext c)
    {
        c.Sql("CREATE TABLE s1(id int, k varchar(5), t text, n decimal(8,2), d date, PRIMARY KEY(id, k))");
        c.Sql("INSERT INTO s1 VALUES (1, 'a''b', '50% off_x', 12.50, '2024-02-01'), (2, 'c', 'Caf\u00e9', 7, NULL)");
        c.Sql("CREATE TABLE s2(t varchar(20) CHARACTER SET latin1)");
        c.Sql("INSERT INTO s2 VALUES ('caf\u00e9 latin')");
        c.Sql("CREATE TABLE s3(t blob, g geometry)");
        c.Connection.Schemas.Invalidate(c.Schema);
        var tables = Await(c.Connection.Schemas.GetSchemaAsync(c.Schema)).BaseTables.Where(t => t.Name is "s1" or "s2" or "s3").ToList();
        List<SearchHit> Find(string text, SearchMode mode = SearchMode.Contains, bool all = false)
        {
            var hits = new List<SearchHit>();
            var problems = Await(Task.Run(() => new DataSearch(c.Endpoint).RunAsync(new(text, mode, tables) { AllTypes = all }, hits.Add, null, default)));
            c.Check($"searching for {text}", problems.Count == 0, string.Join("; ", problems));
            return hits;
        }
        c.Same("  text in any character set", "s1.t s2.t", string.Join(' ', Find("CAF\u00c9").Select(h => $"{h.Table}.{h.Column}")));
        var one = Find("0% off_");
        c.Check("  % and _ are ordinary characters", one.Count == 1 && Find("0_").Count == 0, one.Count);
        c.Same("  its row is found again", "1", c.Value($"SELECT COUNT(*) FROM s1 WHERE {one[0].Where}"));
        c.Same("  numbers and dates when asked", "0 1 1", $"{Find("12.50", SearchMode.Equals).Count} {Find("12.50", SearchMode.Equals, true).Count} {Find("2024-02-%", SearchMode.Like, true).Count}");
        c.Same("  regular expressions", "1", Find("^caf. l", SearchMode.RegExp).Count.ToString());
    }

    private static SchemaSnapshot Snapshot(CheckContext c, string schema) => Await(Task.Run(() => SchemaSnapshot.LoadAsync(new SchemaCache(c.Connection.Meta), schema, null, default)));

    private static void Compare(CheckContext c)
    {
        foreach (var t in new[] { "syn", "pt", "pt2", "ex", "s1", "s2", "s3" }) c.Sql($"DROP TABLE {t}");
        c.Sql("CREATE TABLE a(id int primary key auto_increment, name varchar(20) not null, extra int, b_id int, KEY(b_id), CONSTRAINT ck CHECK (extra > 0))");
        c.Sql("CREATE TABLE b(id int primary key, v int) PARTITION BY HASH(id) PARTITIONS 2");
        c.Sql("CREATE TABLE only_here(id int primary key, a_id int, CONSTRAINT fk1 FOREIGN KEY (a_id) REFERENCES a(id) ON DELETE CASCADE)");
        c.Sql("CREATE VIEW v AS SELECT id, name FROM a");
        c.Sql("SET SESSION sql_mode = 'PIPES_AS_CONCAT'");
        c.Sql("CREATE FUNCTION f(x int) RETURNS varchar(20) DETERMINISTIC BEGIN DECLARE y varchar(20); SET y = x || 'b'; RETURN y; END");
        c.Sql("SET SESSION sql_mode = DEFAULT");
        c.Sql($"CREATE TRIGGER `{c.Schema}`.`tr` BEFORE INSERT ON `{c.Schema}`.`a` FOR EACH ROW SET NEW.name = UPPER(NEW.name)");
        c.Sql("CREATE SEQUENCE sq");
        c.Sql($"CREATE DATABASE {c.Other}");
        c.Sql($"USE {c.Other}");
        c.Sql("CREATE TABLE a(id int primary key auto_increment, name varchar(10), gone int, CONSTRAINT ck CHECK (gone > 5)) COMMENT 'old'");
        c.Sql("INSERT INTO a(name, gone) VALUES ('keep', 9)");
        c.Sql("CREATE TABLE b(id int primary key, v int)");
        c.Sql("CREATE TABLE dropme(id int)");
        c.Sql("CREATE VIEW v AS SELECT id FROM a");
        c.Sql("CREATE PROCEDURE old_p() SELECT 1");
        c.Sql($"USE {c.Schema}");

        var differences = SchemaComparer.Compare(Snapshot(c, c.Schema), Snapshot(c, c.Other), c.Connection.IsMariaDb);
        c.Same("what differs", "FUNCTION f, PROCEDURE old_p, SEQUENCE sq, TABLE a, TABLE b, TABLE dropme, TABLE only_here, TRIGGER tr, VIEW v",
            string.Join(", ", differences.Select(d => $"{d.Type} {d.Name}").Order(StringComparer.Ordinal)));
        c.Same("  what would lose data is marked", "a, dropme", string.Join(", ", differences.Where(d => d.LosesData).Select(d => d.Name)));
        var script = SchemaComparer.Script(differences, c.Other, "check");
        c.Query(script + "SELECT 1");
        c.Sql($"USE {c.Schema}");
        var left = SchemaComparer.Compare(Snapshot(c, c.Schema), Snapshot(c, c.Other), c.Connection.IsMariaDb);
        c.Same("after running the script nothing differs", "", string.Join("\n", left.Select(d => $"{d.Type} {d.Name}: {d.Note} {string.Join("; ", d.Sql)}\n{d.Source}\n{d.Target}")));
        c.Same("  its rows are still there", "keep", c.Value($"SELECT name FROM {c.Other}.a"));
        c.Same("  a routine works as it did (its sql_mode)", "1b", c.Value($"SELECT {c.Other}.f(1)"));
    }

    private static void Copy(CheckContext c)
    {
        c.Sql($"DROP DATABASE {c.Other}");
        c.Sql("INSERT INTO a(name, extra) VALUES ('caf\u00e9', 1)");
        c.Sql("INSERT INTO only_here SELECT 1, id FROM a");
        IReadOnlyList<string> Run(SchemaCopyOptions o) => Await(Task.Run(() => SchemaCopier.CopyAsync(c.Endpoint, c.Endpoint, o, (_, _) => { }, default)));
        var missing = Run(new(c.Schema, c.Other));
        c.Check("everything was copied", missing.Count == 0, string.Join("; ", missing));
        c.Sql($"USE {c.Schema}");
        c.Same("a copy is the same", "", string.Join("\n", SchemaComparer.Compare(Snapshot(c, c.Schema), Snapshot(c, c.Other)).Select(d => $"{d.Type} {d.Name}\n{d.Source}\n{d.Target}")));
        c.Same("  with its rows", "CAF\u00c9 1", c.Value($"SELECT CONCAT(a.name, ' ', o.id) FROM {c.Other}.a JOIN {c.Other}.only_here o ON o.a_id = a.id"));
        c.Sql($"UPDATE {c.Other}.a SET name = 'mine'");
        var refused = "";
        try { Run(new(c.Schema, c.Other)); } catch (RestoreException e) { refused = e.Message; }
        c.Check("a table that's already there stops it", refused.Contains("already exists") && c.Value($"SELECT name FROM {c.Other}.a") == "mine", refused);
        Run(new(c.Schema, c.Other) { Replace = true, Tables = ["a"], IncludeRoutines = false });
        c.Same("  unless it's to be replaced", "CAF\u00c9", c.Value($"SELECT name FROM {c.Other}.a"));
    }
}
