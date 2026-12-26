using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Tests;

public class SqlScriptTests
{
    [Fact]
    public void SplitsOnSemicolons_IgnoringQuotesAndComments()
    {
        var s = SqlScript.Split("select 'a;b', `c;d` from t; -- x;y\n/* ; */ select 2;\n# c;\nselect \"q\\\";\"");
        Assert.Equal(3, s.Count);
        Assert.Equal("select 'a;b', `c;d` from t", s[0].Text);
        Assert.Equal("select 2", s[1].Text);
        Assert.Equal(2, s[1].Line);
        Assert.Equal("select \"q\\\";\"", s[2].Text);
        Assert.Equal("SELECT", s[2].Verb);
    }

    [Fact]
    public void HandlesDelimiterCommand()
    {
        var script = "DELIMITER $$\nCREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END$$\nDELIMITER ;\nCALL p();";
        var s = SqlScript.Split(script);
        Assert.Equal(2, s.Count);
        Assert.Equal("CREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END", s[0].Text);
        Assert.Equal("CALL p()", s[1].Text);
        Assert.Equal(script.IndexOf("CALL", StringComparison.Ordinal), s[1].Start);
    }

    [Fact]
    public void KeepsVersionComments()
    {
        var s = SqlScript.Split("/*!40101 SET NAMES utf8mb4 */;\nselect 1");
        Assert.Equal(2, s.Count);
        Assert.Equal("/*!40101 SET NAMES utf8mb4 */", s[0].Text);
    }

    [Fact]
    public void StatementAtCaret()
    {
        const string script = "select 1;\n\nselect 2;";
        Assert.Equal("select 1", SqlScript.StatementAt(script, 3)!.Text);
        Assert.Equal("select 1", SqlScript.StatementAt(script, 9)!.Text);
        Assert.Equal("select 2", SqlScript.StatementAt(script, 11)!.Text);
    }

    [Fact]
    public void Streams()
    {
        var s = SqlScript.ReadStatements(new StringReader("a;\nb;c")).Select(x => x.Text).ToArray();
        Assert.Equal(["a", "b", "c"], s);
    }

    [Fact]
    public void LexerCarriesStateAcrossLines()
    {
        var tokens = SqlLexer.Tokenize("select /* a", 0, 11, SqlLexState.Normal, out var state);
        Assert.Equal(SqlLexState.BlockComment, state);
        Assert.Equal(SqlTokenKind.BlockComment, tokens[^1].Kind);
        var next = SqlLexer.Tokenize("b */ x", 0, 6, state, out state);
        Assert.Equal(SqlLexState.Normal, state);
        Assert.Equal(SqlTokenKind.BlockComment, next[0].Kind);
        Assert.Equal(SqlTokenKind.Word, next[^1].Kind);
    }

    [Fact]
    public void LexesOperatorsAndVariables()
    {
        const string sql = "a<=>@@global.x->>'$.k' -- c";
        var kinds = SqlLexer.Tokenize(sql).Where(t => !t.IsTrivia || t.Kind == SqlTokenKind.LineComment).Select(t => (t.Kind, t.Text(sql))).ToArray();
        Assert.Equal([(SqlTokenKind.Word, "a"), (SqlTokenKind.Operator, "<=>"), (SqlTokenKind.Variable, "@@global.x"),
            (SqlTokenKind.Operator, "->>"), (SqlTokenKind.String, "'$.k'"), (SqlTokenKind.LineComment, "-- c")], kinds);
    }
}

public class SplitterEdgeCaseTests
{
    // each was also run against MariaDB 11.8 (podman) to confirm the server accepts the pieces
    [Theory]
    [InlineData("select 'a;b' as `x;y`, \"c;d\";", 1)]
    [InlineData("select 'it''s; ok', \"a\"\"b;\";", 1)]
    [InlineData("select 'a\\\\'; select 'b\\';c';", 2)]
    [InlineData("select 1 -- comment; not split\n, 2;", 1)]
    [InlineData("select 5--3;", 1)]
    [InlineData("/* multi; line\n comment's */ select 1 /* ; */ , 2;", 1)]
    [InlineData("# don't\nselect 1; -- isn't\nselect 2;", 2)]
    [InlineData("select 'x\n-- y;\n# z;\n';", 1)]
    [InlineData("select 1;;\n;select 2", 2)]
    [InlineData("select 1;\r\n-- c\r\nselect\r\n 2;\r\n", 2)]
    [InlineData("delimiter //\nselect 1//\nselect 2 //\ndelimiter ;\nselect 3;", 3)]
    [InlineData("DELIMITER ;;\n/*!50003 CREATE*/ /*!50003 TRIGGER tr1 BEFORE INSERT ON t1 FOR EACH ROW BEGIN SET NEW.a = 1; END */;;\nDELIMITER ;\nselect 1;", 2)]
    [InlineData("select 'line1\\\nline2;';", 1)]
    public void Splits(string script, int count)
    {
        var statements = NideaSqlWorkbench.Core.Sql.SqlScript.Split(script);
        Assert.Equal(count, statements.Count);
        foreach (var s in statements) Assert.Equal(s.Text, script[s.Start..s.End]);
        Assert.Equal(statements, NideaSqlWorkbench.Core.Sql.SqlScript.ReadStatements(new StringReader(script)).ToList());
    }
}

public class RowLimiterTests
{
    [Theory]
    [InlineData("select id from t -- c", "select id from t LIMIT 5 -- c")]
    [InlineData("select 1 union select 2", "select 1 union select 2 LIMIT 5")]
    [InlineData("with c as (select 1 limit 9) select * from c", "with c as (select 1 limit 9) select * from c LIMIT 5")]
    [InlineData("(select id from a) union (select id from b)", "(select id from a) union (select id from b) LIMIT 5")]
    public void Limits(string sql, string expected)
    {
        Assert.Equal(expected, NideaSqlWorkbench.Core.Db.RowLimiter.Apply(sql, 5, out var applied));
        Assert.True(applied);
    }

    [Theory]
    [InlineData("select id from t limit 10")]
    [InlineData("select id from t order by id offset 2 rows")]
    [InlineData("select id from t order by id offset 2 rows fetch next 3 rows only")]
    [InlineData("select id from t for update")]
    [InlineData("select id from t lock in share mode")]
    [InlineData("select id into @x from t")]
    [InlineData("(with c as (select 1) select * from c)")]
    [InlineData("with c as (select 1) update t set a = 1")]
    [InlineData("update t set a = 1")]
    public void LeavesAlone(string sql)
    {
        Assert.Equal(sql, NideaSqlWorkbench.Core.Db.RowLimiter.Apply(sql, 5, out var applied));
        Assert.False(applied);
    }
}
