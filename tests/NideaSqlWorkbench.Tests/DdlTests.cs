using NideaSqlWorkbench.Core.Schema;

namespace NideaSqlWorkbench.Tests;

public class DdlTests
{
    private static TableDef Original() => new()
    {
        Schema = "shop", Name = "t", Engine = "InnoDB", Collation = "utf8mb4_general_ci",
        Columns =
        [
            new ColumnDef { Name = "id", OriginalName = "id", Type = "int(11)", Nullable = false, AutoIncrement = true },
            new ColumnDef { Name = "name", OriginalName = "name", Type = "varchar(50)", Default = "NULL" },
            new ColumnDef { Name = "old", OriginalName = "old", Type = "int(11)" },
        ],
        Indexes = [new IndexDef { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = ["id"] }],
    };

    [Fact]
    public void CreateTable()
    {
        var sql = DdlGenerator.CreateTable(Original() with { Name = "n" });
        Assert.Equal("""
            CREATE TABLE `shop`.`n` (
              `id` int(11) NOT NULL AUTO_INCREMENT,
              `name` varchar(50) NULL DEFAULT NULL,
              `old` int(11) NULL,
              PRIMARY KEY (`id`)
            ) ENGINE=InnoDB COLLATE=utf8mb4_general_ci COMMENT=''
            """.Replace(" COMMENT=''", ""), sql.Replace(" COMMENT=''", ""));
    }

    [Fact]
    public void NoChangesGivesEmpty()
    {
        Assert.Equal("", DdlGenerator.AlterTable(Original(), Original()));
    }

    [Fact]
    public void AlterRenameDropAddIndex()
    {
        var o = Original();
        var n = o with
        {
            Columns =
            [
                o.Columns[0],
                o.Columns[1] with { Name = "title", Type = "varchar(100)" },
                new ColumnDef { Name = "price", Type = "decimal(10,2)", Nullable = false, Default = "0.00" },
            ],
            Indexes = [.. o.Indexes, new IndexDef { Name = "ix_title", Columns = ["title"] }],
        };
        Assert.Equal("""
            ALTER TABLE `shop`.`t`
              DROP COLUMN `old`,
              CHANGE COLUMN `name` `title` varchar(100) NULL DEFAULT NULL,
              ADD COLUMN `price` decimal(10,2) NOT NULL DEFAULT 0.00 AFTER `title`,
              ADD KEY `ix_title` (`title`)
            """, DdlGenerator.AlterTable(o, n));
    }

    [Fact]
    public void MovingOneColumnRepositionsOnlyThatColumn()
    {
        // before: every column got a MODIFY … AFTER once any moved (long to review, and restating untouched columns)
        var o = Original();
        var moveUp = o with { Columns = [o.Columns[0], o.Columns[2], o.Columns[1]] };
        Assert.Equal("""
            ALTER TABLE `shop`.`t`
              MODIFY COLUMN `old` int(11) NULL AFTER `id`
            """, DdlGenerator.AlterTable(o, moveUp));
        var toFirst = o with { Columns = [o.Columns[2], o.Columns[0], o.Columns[1]] };
        Assert.Equal("""
            ALTER TABLE `shop`.`t`
              MODIFY COLUMN `old` int(11) NULL FIRST
            """, DdlGenerator.AlterTable(o, toFirst));
        // moved and renamed: one CHANGE with its position; an untouched column stays out of it
        var renamedMoved = o with { Columns = [o.Columns[1] with { Name = "title" }, o.Columns[0], o.Columns[2]] };
        Assert.Equal("""
            ALTER TABLE `shop`.`t`
              CHANGE COLUMN `name` `title` varchar(50) NULL DEFAULT NULL FIRST
            """, DdlGenerator.AlterTable(o, renamedMoved));
    }

    [Fact]
    public void TableRenameAndComment()
    {
        var o = Original();
        var sql = DdlGenerator.AlterTable(o, o with { Name = "t2", Comment = "hello" });
        Assert.Equal("ALTER TABLE `shop`.`t`\n  COMMENT='hello';\nRENAME TABLE `shop`.`t` TO `shop`.`t2`", sql);
    }

    [Fact]
    public void ModifyKeepsCharsetInvisibleAndCheck()
    {
        var c = new ColumnDef
        {
            Name = "code", OriginalName = "code", Type = "varchar(10)", Nullable = false, Default = "'x'", Charset = "latin1",
            Collation = "latin1_swedish_ci", Invisible = true, Check = "`code` <> ''", Comment = "c",
        };
        Assert.Equal("`code` varchar(10) CHARACTER SET latin1 COLLATE latin1_swedish_ci NOT NULL DEFAULT 'x' INVISIBLE COMMENT 'c' CHECK (`code` <> '')", c.Definition());
        // after a change to a non-text type the character set would be an error: left out
        Assert.Equal("`code` int(11) NOT NULL DEFAULT 'x' INVISIBLE COMMENT 'c' CHECK (`code` <> '')", (c with { Type = "int(11)" }).Definition());
    }

    [Fact]
    public void RenamingAColumnKeepsItsIndexes()
    {
        var o = Original() with { Indexes = [.. Original().Indexes, new IndexDef { Name = "name_UNIQUE", Kind = IndexKind.Unique, Columns = ["name(10) DESC"] }] };
        var n = o with
        {
            Columns = [o.Columns[0], o.Columns[1] with { Name = "title" }, o.Columns[2]],
            Indexes = [o.Indexes[0], new IndexDef { Name = "name_UNIQUE", Kind = IndexKind.Unique, Columns = ["title(10) DESC"] }],
        };
        Assert.Equal("ALTER TABLE `shop`.`t`\n  CHANGE COLUMN `name` `title` varchar(50) NULL DEFAULT NULL", DdlGenerator.AlterTable(o, n));
    }

    [Fact]
    public void IndexColumnsKeepPrefixAndDirection()
    {
        Assert.Equal(("code", "(4) DESC"), IndexDef.SplitColumn("code(4) desc"));
        Assert.Equal("KEY `ix` (`a` DESC, `b`(4))", new IndexDef { Name = "ix", Columns = ["a DESC", "b(4)"] }.Definition());
    }

    [Fact]
    public void IgnoredOnlyIsSwitchedInPlace()
    {
        var o = Original() with { Indexes = [.. Original().Indexes, new IndexDef { Name = "ix_name", Columns = ["name"], StorageType = "BTREE" }] };
        var n = o with { Indexes = [o.Indexes[0], o.Indexes[1] with { Ignored = true }] };
        Assert.Equal("ALTER TABLE `shop`.`t`\n  ALTER INDEX `ix_name` IGNORED", DdlGenerator.AlterTable(o, n));
        Assert.Equal("ALTER TABLE `shop`.`t`\n  ALTER INDEX `ix_name` NOT IGNORED", DdlGenerator.AlterTable(n, o));
    }

    [Fact]
    public void IndexStorageTypeAndIgnoredInDefinition()
    {
        Assert.Equal("KEY `ix` (`a`) USING HASH COMMENT 'c' IGNORED",
            new IndexDef { Name = "ix", Columns = ["a"], StorageType = "HASH", Comment = "c", Ignored = true }.Definition());
        Assert.Equal("FULLTEXT KEY `ft` (`a`)", new IndexDef { Name = "ft", Kind = IndexKind.Fulltext, Columns = ["a"], StorageType = "BTREE" }.Definition());
        var o = Original() with { Indexes = [.. Original().Indexes, new IndexDef { Name = "ix", Columns = ["name"], StorageType = "BTREE" }] };
        var n = o with { Indexes = [o.Indexes[0], o.Indexes[1] with { StorageType = "HASH" }] };
        Assert.Equal("ALTER TABLE `shop`.`t`\n  DROP INDEX `ix`,\n  ADD KEY `ix` (`name`) USING HASH", DdlGenerator.AlterTable(o, n));
    }

    [Fact]
    public void TableOptionsSetAndCleared()
    {
        var o = Original();
        var n = o with { RowFormat = "COMPRESSED", KeyBlockSize = "8", Checksum = true, PackKeys = "1", DelayKeyWrite = true };
        Assert.Equal("ALTER TABLE `shop`.`t`\n  ROW_FORMAT=COMPRESSED KEY_BLOCK_SIZE=8 CHECKSUM=1 PACK_KEYS=1 DELAY_KEY_WRITE=1", DdlGenerator.AlterTable(o, n));
        Assert.Equal("ALTER TABLE `shop`.`t`\n  ROW_FORMAT=DEFAULT KEY_BLOCK_SIZE=0 CHECKSUM=0 PACK_KEYS=DEFAULT DELAY_KEY_WRITE=0", DdlGenerator.AlterTable(n, o));
        Assert.Equal("", DdlGenerator.AlterTable(n, n));
        Assert.DoesNotContain("ROW_FORMAT", DdlGenerator.CreateTable(o));
    }

    [Fact]
    public void CreateOptionsParsed()
    {
        const string opts = "row_format=DYNAMIC `page_compressed`=1 checksum=1 partitioned";
        Assert.Equal("DYNAMIC", TableDef.CreateOption(opts, "row_format"));
        Assert.Equal("1", TableDef.CreateOption(opts, "page_compressed"));
        Assert.Equal("1", TableDef.CreateOption(opts, "checksum"));
        Assert.Null(TableDef.CreateOption(opts, "pack_keys"));
    }
}

public class DumpTests
{
    [Fact]
    public void StripsOwnSchemaFromViews()
    {
        var sql = "CREATE VIEW `shop`.`v` AS select `o`.`id` from (`shop`.`orders` `o` join `other`.`x`) where `o`.`n` = '`shop`.y'";
        Assert.Equal("CREATE VIEW `v` AS select `o`.`id` from (`orders` `o` join `other`.`x`) where `o`.`n` = '`shop`.y'",
            NideaSqlWorkbench.Core.Sql.SqlNames.StripSchema(sql, "shop"));
    }
}

public class SchemaNamedTableTests
{
    // as the server writes them: a table with the schema's name, and an alias with it
    [Theory]
    [InlineData("CREATE VIEW `s`.`v` AS select `s`.`s`.`id` AS `id`,coalesce(`s`.`s`.`n`,`s`.`o`.`m`) AS `x` from (`s`.`s` join `s`.`o` on(`s`.`o`.`id` = `s`.`s`.`id`))",
        "CREATE VIEW `v` AS select `s`.`id` AS `id`,coalesce(`s`.`n`,`o`.`m`) AS `x` from (`s` join `o` on(`o`.`id` = `s`.`id`))")]
    [InlineData("CREATE VIEW `s`.`v` AS select `s`.`id` AS `id`,coalesce(`s`.`m`,`s`.`f`(1)) AS `q` from (`s`.`o` `s` join `s`.`s` `b` on(`b`.`id` = `s`.`id`))",
        "CREATE VIEW `v` AS select `s`.`id` AS `id`,coalesce(`s`.`m`,`f`(1)) AS `q` from (`o` `s` join `s` `b` on(`b`.`id` = `s`.`id`))")]
    public void StripSchema_KeepsTheTablesOwnName(string sql, string expected) =>
        Assert.Equal(expected, NideaSqlWorkbench.Core.Sql.SqlNames.StripSchema(sql, "s"));
}

public class InPlaceColumnTests
{
    private static TableDef T(string collation, params ColumnDef[] cols) => new() { Schema = "s", Name = "t", Collation = collation, Columns = cols };
    private static ColumnDef C(string name, string type, string check = "") => new() { Name = name, OriginalName = name, Type = type, Check = check };

    [Fact]
    public void RenameFollowsIntoCheckAndGenerated()
    {
        var a = C("a", "int", "`a` > 0 and '`a`' <> ''");
        var g = C("g", "int") with { GeneratedExpression = "`a` + `b`" };
        var old = T("", a, C("b", "int"), g);
        var sql = DdlGenerator.AlterTable(old, old with { Columns = [a with { Name = "x" }, C("b", "int"), g with { Comment = "c" }] });
        Assert.Contains("CHANGE COLUMN `a` `x` int NULL CHECK (`x` > 0 and '`a`' <> '')", sql);
        Assert.Contains("AS (`x` + `b`) VIRTUAL", sql);
    }

    [Fact]
    public void NewTableCollationLeavesEditedColumnsAlone()
    {
        var old = T("utf8mb4_general_ci", C("a", "varchar(20)"), C("n", "int"));
        var sql = DdlGenerator.AlterTable(old, old with
        {
            Collation = "utf8mb4_bin",
            Columns = [old.Columns[0] with { Comment = "c" }, old.Columns[1] with { Type = "varchar(9)" }, new ColumnDef { Name = "new", Type = "varchar(5)" }],
        });
        Assert.Contains("`a` varchar(20) COLLATE utf8mb4_general_ci NULL", sql);
        Assert.Contains("`n` varchar(9) NULL", sql);     // wasn't text: takes the new default
        Assert.Contains("`new` varchar(5) NULL", sql);
    }
}

public class ForeignKeyDdlTests
{
    private static TableDef T(params ForeignKeyDef[] fks) => new()
    {
        Schema = "shop", Name = "orders",
        Columns = [new ColumnDef { Name = "customer_id", OriginalName = "customer_id", Type = "int(11)", Nullable = false }],
        ForeignKeys = fks,
    };

    private static ForeignKeyDef Fk(string onDelete = "CASCADE") => new()
    {
        Name = "fk_c", Columns = new List<string> { "customer_id" }, RefSchema = "shop", RefTable = "customers",
        RefColumns = new List<string> { "id" }, OnDelete = onDelete,
    };

    [Fact]
    public void SameForeignKeyWithOtherListInstancesIsNoChange()
    {
        var copy = Fk() with { Columns = ["customer_id"], RefColumns = ["id"] };
        Assert.Equal("", DdlGenerator.AlterTable(T(Fk()), T(copy)));
    }

    [Fact]
    public void ChangedForeignKeyDropsInItsOwnStatement()
    {
        var sql = DdlGenerator.AlterTable(T(Fk()), T(Fk("SET NULL")));
        Assert.Equal("ALTER TABLE `shop`.`orders`\n  DROP FOREIGN KEY `fk_c`;\nALTER TABLE `shop`.`orders`\n  ADD CONSTRAINT `fk_c` FOREIGN KEY (`customer_id`) REFERENCES `customers` (`id`) ON DELETE SET NULL ON UPDATE RESTRICT", sql);
    }
}
