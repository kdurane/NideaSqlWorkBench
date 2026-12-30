using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.ViewModels;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>The table editor: the ALTER it writes, and what's left when part of one fails.</summary>
internal static class TableEditorChecks
{
    public static void Run(CheckContext c)
    {
        UniqueIndexes(c);
        ForeignKeysAndRename(c);
        Columns(c);
    }

    private static TableEditorViewModel Open(CheckContext c, string table)
    {
        var editor = new TableEditorViewModel(c.Connection, c.Shell, c.Schema, table);
        PumpUntil(() => !editor.IsNew || editor.Error.Length > 0);
        Pump(100);   // its triggers load after the table
        return editor;
    }

    private static ColumnRow Column(TableEditorViewModel t, string name) => t.Columns.First(x => x.Name == name);
    private static IndexRow Index(TableEditorViewModel t, string name) => t.Indexes.First(x => x.Name == name);
    private static void Apply(TableEditorViewModel t) => Await(t.ApplyCommand.ExecuteAsync(null));

    private static void UniqueIndexes(CheckContext c)
    {
        c.Sql("CREATE TABLE ix(id int primary key, a int, b int, c int, KEY idx_a(a), UNIQUE KEY uq_b(b) COMMENT 'keep')");
        string Sql(TableEditorViewModel e) => e.GenerateSql().Replace($"ALTER TABLE `{c.Schema}`.`ix`\n  ", "").Replace(",\n  ", ", ");

        var t = Open(c, "ix");
        c.Same("an unchanged table has no ALTER", "", Sql(t));
        Index(t, "idx_a").Kind = IndexKind.Unique;
        c.Same("INDEX to UNIQUE", "DROP INDEX `idx_a`, ADD UNIQUE KEY `idx_a` (`a`)", Sql(t));
        c.Check("  ticks UQ", Column(t, "a").Unique);
        Index(t, "idx_a").Kind = IndexKind.Index;
        c.Same("  and back", "", Sql(t));
        Index(t, "uq_b").Kind = IndexKind.Index;
        c.Same("UNIQUE to INDEX", "DROP INDEX `uq_b`, ADD KEY `uq_b` (`b`) COMMENT 'keep'", Sql(t));
        Index(t, "uq_b").Kind = IndexKind.Unique;
        Column(t, "b").Unique = false;
        c.Same("unticking UQ drops the index", "DROP INDEX `uq_b`", Sql(t));
        Column(t, "b").Unique = true;
        c.Same("  ticking it again keeps it as it was", "", Sql(t));
        t.SelectedIndex = Index(t, "uq_b");
        t.RemoveIndexCommand.Execute(null);
        c.Same("removing a unique index", "DROP INDEX `uq_b`", Sql(t));
        c.Check("  unticks UQ", !Column(t, "b").Unique);

        t = Open(c, "ix");
        Column(t, "c").Unique = true;
        t.SelectedColumn = Column(t, "a");
        t.AddIndexCommand.Execute(null);
        t.SelectedIndex!.Name = "uq_a";
        t.SelectedIndex.Kind = IndexKind.Unique;
        c.Same("one by tick, one in the Indexes tab", "ADD UNIQUE KEY `uq_a` (`a`), ADD UNIQUE KEY `c_UNIQUE` (`c`)", Sql(t));
        Apply(t);
        c.Same("  applied", "", t.Error + t.GenerateSql());
    }

    private static void ForeignKeysAndRename(CheckContext c)
    {
        string Keys() => c.Value("SELECT GROUP_CONCAT(CONSTRAINT_NAME, ':', DELETE_RULE) FROM information_schema.REFERENTIAL_CONSTRAINTS " +
                                 $"WHERE CONSTRAINT_SCHEMA = '{c.Schema}' AND TABLE_NAME = 'chi'");
        c.Sql("CREATE TABLE par(id int primary key)");
        c.Sql("CREATE TABLE chi(id int primary key, pid int, n varchar(5), CONSTRAINT fk1 FOREIGN KEY(pid) REFERENCES par(id))");
        c.Sql("INSERT INTO chi VALUES(1, NULL, 'abc')");

        var t = Open(c, "chi");
        t.ForeignKeys[0].OnDelete = "CASCADE";
        Column(t, "n").Type = "int(11)";
        Apply(t);
        c.Same("a failed ALTER puts the foreign key back", "fk1:RESTRICT", Keys());
        c.Check("  and says so", t.Error.Contains("was put back"), t.Error);
        Column(t, "n").Type = "varchar(6)";
        Apply(t);
        c.Same("the corrected edit applies", "fk1:CASCADE", t.Error + Keys());

        c.Sql("SET foreign_key_checks = 0");
        c.Sql("INSERT INTO chi VALUES(2, 99, 'x')");
        c.Sql("SET foreign_key_checks = 1");
        t.ForeignKeys[0].OnDelete = "SET NULL";
        Apply(t);
        c.Check("a key that can't be put back is reported", Keys() == "NULL" && t.Error.Contains("WAS DROPPED"), t.Error);
        c.Sql("DELETE FROM chi WHERE id = 2");
        Apply(t);
        c.Same("  and the next Apply adds it", "fk1:SET NULL", t.Error + Keys());

        t.TableName = "par";
        t.Comment = "hello";
        Apply(t);
        c.Check("a failed rename says the rest was applied", t.Error.Contains("were applied; renaming it to par failed") && t.GenerateSql().StartsWith("RENAME"), t.Error + t.GenerateSql());
        t.TableName = "chi2";
        Apply(t);
        c.Same("  and works with a free name", "hello", t.Error + c.Value($"SELECT TABLE_COMMENT FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{c.Schema}' AND TABLE_NAME = 'chi2'"));
    }

    private static void Columns(CheckContext c)
    {
        string Create(string table) => (string)c.Rows($"SHOW CREATE TABLE {table}")[0][1]!;
        c.Sql("CREATE TABLE co(id int primary key, a int CHECK (a > 0), b int CHECK (b > a), g int AS (a + 1), j json, " +
              "ts timestamp NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp() INVISIBLE)");
        var t = Open(c, "co");
        c.Same("CHECKs, JSON, generated and invisible columns: no ALTER", "", t.GenerateSql());
        Column(t, "a").Name = "a2";
        Column(t, "j").Name = "j2";
        Column(t, "g").Comment = "generated";
        Column(t, "ts").Comment = "stamp";
        Apply(t);
        c.Same("renaming them applies", "", t.Error);
        var create = Create("co");
        foreach (var part in new[] { "CHECK (`a2` > 0)", "CHECK (`b` > `a2`)", "AS (`a2` + 1) VIRTUAL COMMENT 'generated'", "CHECK (json_valid(`j2`))" })
            c.Check("  " + part, create.Contains(part), create);
        var stamp = create.Split('\n').First(l => l.Contains("`ts`"));   // where INVISIBLE goes depends on the version
        c.Check("  ON UPDATE and INVISIBLE stay", stamp.Contains("ON UPDATE current_timestamp()") && stamp.Contains("INVISIBLE") && stamp.Contains("'stamp'"), stamp);

        c.Sql("CREATE TABLE coll(id int primary key, a varchar(20), b varchar(20)) COLLATE utf8mb4_general_ci");
        c.Sql("INSERT INTO coll VALUES(1, '日本', '日本')");
        t = Open(c, "coll");
        t.Collation = "latin1_swedish_ci";
        Column(t, "a").Comment = "edited";
        Apply(t);
        c.Same("a new table collation converts no column", "a:utf8mb4_general_ci,b:utf8mb4_general_ci",
            t.Error + c.Value($"SELECT GROUP_CONCAT(COLUMN_NAME, ':', COLLATION_NAME ORDER BY 1) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = '{c.Schema}' AND TABLE_NAME = 'coll' AND COLLATION_NAME IS NOT NULL"));
        c.Same("  nor their text", "日本/日本", c.Value("SELECT CONCAT(a, '/', b) FROM coll"));
    }
}
