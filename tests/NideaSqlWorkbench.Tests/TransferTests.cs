using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Core.Transfer;

namespace NideaSqlWorkbench.Tests;

public class TransferTests
{
    [Theory]
    [InlineData("CREATE ALGORITHM=UNDEFINED DEFINER=`root`@`localhost` SQL SECURITY DEFINER VIEW `v` AS select 1",
        "CREATE ALGORITHM=UNDEFINED SQL SECURITY DEFINER VIEW `v` AS select 1")]
    [InlineData("CREATE DEFINER=`app`@`%` PROCEDURE `p`() BEGIN SELECT 1; END",
        "CREATE PROCEDURE `p`() BEGIN SELECT 1; END")]
    [InlineData("CREATE DEFINER='u'@'10.0.0.%' TRIGGER t BEFORE INSERT ON x FOR EACH ROW SET NEW.a = 1",
        "CREATE TRIGGER t BEFORE INSERT ON x FOR EACH ROW SET NEW.a = 1")]
    [InlineData("CREATE DEFINER = CURRENT_USER() EVENT e ON SCHEDULE EVERY 1 DAY DO DELETE FROM log",
        "CREATE EVENT e ON SCHEDULE EVERY 1 DAY DO DELETE FROM log")]
    [InlineData("CREATE DEFINER=root@localhost FUNCTION f() RETURNS int RETURN 1",
        "CREATE FUNCTION f() RETURNS int RETURN 1")]
    public void StripDefiner_RemovesTheAccount(string sql, string expected) =>
        Assert.Equal(expected, SqlNames.StripDefiner(sql));

    [Theory]
    [InlineData("CREATE VIEW v AS SELECT 'DEFINER=`x`@`y`' AS s")]
    [InlineData("CREATE PROCEDURE p() SQL SECURITY DEFINER BEGIN END")]
    public void StripDefiner_LeavesOtherDefinersAlone(string sql) =>
        Assert.Equal(sql, SqlNames.StripDefiner(sql));

    [Theory]
    [InlineData("USE `shop`", true)]
    [InlineData("/*!40000 DROP DATABASE IF EXISTS `shop`*/", true)]
    [InlineData("/*M!100100 DROP SCHEMA shop */", true)]
    [InlineData("DROP /* old */ DATABASE shop", true)]
    [InlineData("CREATE DATABASE /*!32312 IF NOT EXISTS*/ `shop`", true)]
    [InlineData("CREATE OR REPLACE DATABASE shop", true)]
    [InlineData("ALTER DATABASE `shop` CHARACTER SET utf8mb4", true)]
    [InlineData("DROP TABLE IF EXISTS `database`", false)]
    [InlineData("/*!50001 DROP VIEW IF EXISTS `v`*/", false)]
    [InlineData("CREATE TABLE `t` (`schema` int)", false)]
    [InlineData("INSERT INTO t VALUES ('DROP DATABASE shop')", false)]
    public void ForcedTarget_LeavesOutSchemaStatements(string sql, bool skipped) =>
        Assert.Equal(skipped, DumpRestorer.IsSchemaStatement(sql));

    private static string Show(params string?[] values) => string.Join(" | ", values.Select(v => v ?? "<null>"));

    private static string TempFile(string ext, string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"nidea-test-{Guid.NewGuid():N}{ext}");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Csv_NullOnlyWhenUnquoted()
    {
        // as LOAD DATA: unquoted NULL / \N (and empty, if EmptyAsNull) are NULL; quoted they're text
        var path = TempFile(".csv", "a,b,c,d,e,f\nNULL,\"NULL\",\\N,\"\\N\",,\"\"\n");
        try
        {
            using var r = TabularReader.Open(path, new TabularOptions());
            Assert.Equal(Show(null, "NULL", null, "\\N", null, ""), Show(r.ReadRows().Single()));
            using var keep = TabularReader.Open(path, new TabularOptions { EmptyAsNull = false });
            Assert.Equal(Show(null, "NULL", null, "\\N", "", ""), Show(keep.ReadRows().Single()));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Json_NullOnlyForJsonNull()
    {
        var path = TempFile(".json", "[{\"a\": null, \"b\": \"NULL\", \"c\": \"\"}]");
        try
        {
            using var r = TabularReader.Open(path, new TabularOptions());
            Assert.Equal(Show(null, "NULL", ""), Show(r.ReadRows().Single()));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Csv_QuotesNewlinesAndDetectedSemicolon()
    {
        var path = TempFile(".csv", "id;name;note\r\n1;\"Smith; John\";\"line1\nline2\"\r\n2;\"say \"\"hi\"\"\";\r\n\r\n3;x\n");
        try
        {
            using var r = TabularReader.Open(path, new TabularOptions { EmptyAsNull = false });
            Assert.Equal(';', r.Delimiter);
            Assert.Equal(["id", "name", "note"], r.Columns);
            var rows = r.ReadRows().ToList();
            Assert.Equal(3, rows.Count);
            Assert.Equal(Show("1", "Smith; John", "line1\nline2"), Show(rows[0]));
            Assert.Equal(Show("2", "say \"hi\"", ""), Show(rows[1]));
            Assert.Equal(Show("3", "x", null), Show(rows[2]));   // short row: missing value
            Assert.Equal(3, r.ReadRows().Count());      // reads again from the start
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Csv_NoHeader_NamesColumns()
    {
        var path = TempFile(".csv", "a,b\nc,d\n");
        try
        {
            using var r = TabularReader.Open(path, new TabularOptions { HasHeader = false });
            Assert.Equal(["column_1", "column_2"], r.Columns);
            Assert.Equal(2, r.ReadRows().Count());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Json_ArrayAndLines()
    {
        var arr = TempFile(".json", """[{"id": 1, "name": "a", "tags": [1,2]}, {"id": 2, "extra": true, "name": null}]""");
        var lines = TempFile(".jsonl", "{\"x\": 1}\n{\"x\": 2.5}\n");
        try
        {
            using var r = TabularReader.Open(arr, new TabularOptions());
            Assert.Equal(["id", "name", "tags", "extra"], r.Columns);
            var rows = r.ReadRows().ToList();
            Assert.Equal(Show("1", "a", "[1,2]", null), Show(rows[0]));
            Assert.Equal(Show("2", null, null, "1"), Show(rows[1]));
            using var l = TabularReader.Open(lines, new TabularOptions());
            Assert.Equal(Show("2.5"), Show(l.ReadRows().Last()));
        }
        finally { File.Delete(arr); File.Delete(lines); }
    }

    [Theory]
    [InlineData("int", "1", "-20", "")]
    [InlineData("bigint", "1", "9999999999")]
    [InlineData("decimal(12,2)", "1.5", "123.25")]
    [InlineData("varchar(16)", "007", "12")]
    [InlineData("date", "2026-12-26", "2025-01-01")]
    [InlineData("datetime", "2026-12-26 10:00:00", "2025-01-01")]
    [InlineData("double", "1e5", "2")]
    [InlineData("varchar(32)", "hello world, this is longer")]
    public void TypeGuess(string expected, params string[] values)
    {
        var g = new ColumnTypeGuess();
        foreach (var v in values) g.Add(v);
        Assert.Equal(expected, g.SqlType);
    }

    [Fact]
    public void ImportError_PointsAtTheFileRow()
    {
        var msg = TableDataImporter.Describe("Incorrect integer value: 'x' for column `a` at row 3", 1001);
        Assert.Equal("Incorrect integer value: 'x' for column `a` at data row 1,003", msg);
    }
}
