using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Core.Text;

namespace NideaSqlWorkbench.Tests;

public class EditorFeatureTests
{
    private static string[] Folds(string sql) => [.. SqlFolding.Find(sql).Select(f => sql[f.Start..f.End].Trim())];

    [Fact]
    public void Folds_statements_blocks_brackets_and_comments()
    {
        Assert.Empty(Folds("SELECT 1; SELECT 2;"));
        Assert.Equal(["FROM t"], Folds("SELECT 1\nFROM t;\nSELECT 2;"));
        const string proc = "DELIMITER $$\nCREATE PROCEDURE p()\nBEGIN\n  IF a THEN\n    SELECT 1;\n  END IF;\n  SELECT CASE b\n    WHEN 1 THEN 2 END;\nEND $$\nDELIMITER ;";
        var folds = Folds(proc);
        Assert.Equal(3, folds.Length);
        Assert.StartsWith("IF a THEN", folds[1]);
        Assert.EndsWith("2 END;", folds[1]);
        Assert.StartsWith("b", folds[2]);
        Assert.Contains("a,\n b", Folds("SELECT (\n a,\n b\n)"));
        Assert.Empty(Folds("BEGIN;"));
    }

    [Theory]
    [InlineData(@"\func NOW()", "NOW()")]
    [InlineData(@"\func CONCAT('a,b;', name)", "CONCAT('a,b;', name)")]
    [InlineData(@"\FUNC (SELECT MAX(id) FROM t)", "(SELECT MAX(id) FROM t)")]
    public void Expressions_are_read(string typed, string sql)
    {
        Assert.True(SqlExpression.TryParse(typed, out var e, out _));
        Assert.Equal(sql, SqlQuote.Literal(e));
        Assert.Equal(@"\func " + sql, e!.ToString());
    }

    [Theory]
    [InlineData(@"\func NOW(); DROP TABLE t")]
    [InlineData(@"\func NOW() -- ")]
    [InlineData(@"\func NOW() #")]
    [InlineData(@"\func NOW( /*")]
    [InlineData(@"\func 'abc")]
    [InlineData(@"\func 1, b = 2")]
    [InlineData(@"\func 1) OR (1")]
    [InlineData(@"\func ")]
    public void Expressions_that_could_change_the_statement_are_refused(string typed)
    {
        Assert.False(SqlExpression.TryParse(typed, out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Ordinary_text_is_not_an_expression()
    {
        Assert.False(SqlExpression.TryParse("NOW()", out _, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void Pasted_rows_are_read_as_the_grid_copies_them()
    {
        var rows = TabText.Parse("1\tNULL\t\"NULL\"\r\n2\t\"two\nlines \"\"q\"\"\"\t\n3\t\"\t5\" pipe\n");
        Assert.Equal(3, rows.Count);
        Assert.Equal<IEnumerable<string?>>(["1", null, "NULL"], rows[0]);
        Assert.Equal<IEnumerable<string?>>(["2", "two\nlines \"q\"", ""], rows[1]);
        Assert.Equal<IEnumerable<string?>>(["3", "\"", "5\" pipe"], rows[2]);
        Assert.Equal<IEnumerable<string?>>(["a", ""], Assert.Single(TabText.Parse("a\t")));
        Assert.Empty(TabText.Parse(""));
    }

    [Fact]
    public void Text_and_vertical_output()
    {
        Assert.Equal("+----+------+\n| id | n    |\n+----+------+\n|  1 | a\\nb |\n| 22 | 日本 |\n+----+------+\n",
            TabText.Table(["id", "n"], [true, false], [["1", "a\nb"], ["22", "日本"]]));
        Assert.Equal("*************************** 1. row ***************************\n  id: 1\nname: x\n", TabText.Vertical(["id", "name"], [["1", "x"]]));
    }

    [Fact]
    public void Geometry_is_read_and_damaged_values_are_not()
    {
        var point = Convert.FromHexString("E6100000" + "0101000000000000000000F03F0000000000000040");
        var g = Geometry.Parse(point)!;
        Assert.Equal(4326, g.Srid);
        Assert.Equal("POINT(1 2)", g.ToWkt());
        Assert.Null(Geometry.Parse(point[..^1]));
        Assert.Null(Geometry.Parse([.. point, 0]));
        Assert.Null(Geometry.Parse(Convert.FromHexString("00000000" + "0102000000FFFFFF7F")));   // a line of 2 billion points
        Assert.Null(Geometry.Parse("just some text"u8.ToArray()));
    }

    private const string Range = """
        PARTITION BY RANGE (year(`d`))
        SUBPARTITION BY HASH (`id`)
        SUBPARTITIONS 2
        (PARTITION `p0` VALUES LESS THAN (2020) COMMENT = 'it''s old' ENGINE = InnoDB,
         PARTITION `pm` VALUES LESS THAN MAXVALUE ENGINE = InnoDB)
        """;

    [Fact]
    public void Partitioning_is_read_and_written_back()
    {
        var p = PartitionScheme.Parse(Range)!;
        Assert.Equal(("RANGE", "year(`d`)", "HASH", 2), (p.Method, p.Expression, p.SubMethod, p.SubCount));
        Assert.Equal([new("p0", "2020", "it's old"), new("pm", "MAXVALUE")], p.Partitions);
        Assert.Equal(4, PartitionScheme.Parse("PARTITION BY KEY ()\nPARTITIONS 4")!.Count);
        Assert.Equal("LIST COLUMNS", PartitionScheme.Parse("PARTITION BY LIST  COLUMNS(`id`)\n(PARTITION `a` VALUES IN (1,2) ENGINE = InnoDB,\n PARTITION `b` VALUES IN (3) ENGINE = InnoDB)")!.Method);
        // what the boxes can't hold stays text
        Assert.Null(PartitionScheme.Parse("PARTITION BY SYSTEM_TIME LIMIT 1000\n(PARTITION `p0` HISTORY ENGINE = InnoDB,\n PARTITION `pn` CURRENT ENGINE = InnoDB)"));
        Assert.Null(PartitionScheme.Parse("PARTITION BY RANGE (`a`)\n(PARTITION `p0` VALUES LESS THAN (1) DATA DIRECTORY = '/x' ENGINE = InnoDB)"));
    }

    [Fact]
    public void The_clause_is_found_in_the_create_statement()
    {
        Assert.Equal(Range, PartitionScheme.ClauseOf("CREATE TABLE `r` (\n  `id` int(11) DEFAULT NULL COMMENT 'PARTITION BY '\n) ENGINE=InnoDB COMMENT='a\\n PARTITION BY x'\n " + Range));
        Assert.Equal("PARTITION BY HASH (`id`)\nPARTITIONS 2", PartitionScheme.ClauseOf("CREATE TABLE `r` (\n  `id` int\n) ENGINE=InnoDB\n/*!50100 PARTITION BY HASH (`id`)\nPARTITIONS 2 */"));
        Assert.Equal("", PartitionScheme.ClauseOf("CREATE TABLE `r` (\n  `id` int\n) ENGINE=InnoDB"));
    }

    [Fact]
    public void Partition_changes_never_drop_rows()
    {
        const string two = "PARTITION BY RANGE (`a`)\n(PARTITION `p0` VALUES LESS THAN (10),\n PARTITION `p1` VALUES LESS THAN (20))";
        const string three = "PARTITION BY RANGE (`a`)\n(PARTITION `p0` VALUES LESS THAN (10),\n PARTITION `p1` VALUES LESS THAN (20),\n PARTITION `p2` VALUES LESS THAN (30))";
        Assert.Null(PartitionScheme.Change(two, two.Replace("`p1`", "p1").Replace("(20)", "(20) ENGINE = InnoDB")));
        Assert.Equal("ADD PARTITION (PARTITION `p2` VALUES LESS THAN (30))", PartitionScheme.Change(two, three));
        Assert.Equal(two, PartitionScheme.Change(three, two));   // repartitions: DROP PARTITION would delete its rows
        Assert.Equal("REMOVE PARTITIONING", PartitionScheme.Change(two, ""));
        Assert.Equal(two, PartitionScheme.Change("", two));
    }

    [Fact]
    public void Alter_puts_partitioning_and_online_options_in_the_right_statements()
    {
        var old = new TableDef { Schema = "s", Name = "t", Columns = [new ColumnDef { Name = "a", OriginalName = "a" }] };
        var now = old with { Comment = "x", Partitioning = "PARTITION BY HASH (`a`)\nPARTITIONS 2" };
        Assert.Equal("ALTER TABLE `s`.`t`\n  COMMENT='x',\n  ALGORITHM=INPLACE,\n  LOCK=NONE;\nALTER TABLE `s`.`t`\nPARTITION BY HASH (`a`)\nPARTITIONS 2",
            DdlGenerator.AlterTable(old, now, "INPLACE", "NONE"));
        Assert.Equal("", DdlGenerator.AlterTable(old, old, "INPLACE", "NONE"));
        Assert.StartsWith("ALTER TABLE `s`.`t` REMOVE PARTITIONING;\nALTER TABLE", DdlGenerator.AlterTable(now, old));
    }

    private static EditableResult Result() => new(new QueryResult
    {
        Sql = "",
        Columns = [new("id", "INT", typeof(int), "t", "s", "id", true, false, false, false, false, 11), new("n", "VARCHAR", typeof(string), "t", "s", "n", false, false, true, false, false, 20)],
        Rows = [[1, "NOW()"]],
        TableKey = ["id"],
    }, "s");

    [Fact]
    public void An_expression_in_a_cell_is_sent_as_sql()
    {
        var r = Result();
        Assert.True(r.TrySetText(r.Rows[0], 1, @"\func NOW()", out _, expressions: true));
        Assert.Equal("UPDATE `s`.`t` SET `n` = NOW() WHERE `id` = 1 LIMIT 1", Assert.Single(r.GenerateStatements()));
        Assert.True(r.TrySetText(r.Rows[0], 1, @"\func NOW()", out _));   // pasted: just text
        Assert.Contains("NOW()'", Assert.Single(r.GenerateStatements()).Replace("0x5C66756E63204E4F572829", @"'\func NOW()'"));
        Assert.True(r.TrySetText(r.Rows[0], 1, @"\\func x", out _, expressions: true));
        Assert.Equal(@"\func x", r.Rows[0].Current[1]);
        Assert.False(r.TrySetText(r.Rows[0], 1, @"\func a; b", out var error, expressions: true));
        Assert.NotNull(error);
    }

    [Fact]
    public void A_row_whose_key_the_server_made_up_is_locked()
    {
        var r = Result();
        var row = r.AddRow();
        r.TrySetText(row, 0, @"\func FLOOR(RAND() * 1000)", out _, expressions: true);
        r.AcceptChanges([0]);
        Assert.True(row.KeyUnknown);
        Assert.False(r.TrySetText(row, 1, "x", out _));
        r.Delete(row);
        r.SetValue(row, 1, "x");
        Assert.Empty(r.GenerateStatements());
    }
}
