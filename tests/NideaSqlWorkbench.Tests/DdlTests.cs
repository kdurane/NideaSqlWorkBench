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
    public void TableRenameAndComment()
    {
        var o = Original();
        var sql = DdlGenerator.AlterTable(o, o with { Name = "t2", Comment = "hello" });
        Assert.Equal("ALTER TABLE `shop`.`t`\n  COMMENT='hello';\nRENAME TABLE `shop`.`t` TO `shop`.`t2`", sql);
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
