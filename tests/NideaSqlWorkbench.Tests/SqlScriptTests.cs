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
