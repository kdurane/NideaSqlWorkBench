using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Tests;

public class SqlQuoteTests
{
    [Theory]
    [InlineData("plain", "'plain'")]
    [InlineData("O'Brien", "'O''Brien'")]
    [InlineData("two\nlines", "'two\nlines'")]
    public void Strings_never_escape_a_quote_with_a_backslash(string value, string expected) =>
        Assert.Equal(expected, SqlQuote.String(value));

    [Fact]
    public void Value_with_a_backslash_is_hex_so_it_reads_the_same_under_any_sql_mode()
    {
        // under NO_BACKSLASH_ESCAPES 'x\\\' ends the string and the rest ran as SQL (an UPDATE losing its WHERE)
        Assert.Equal("_utf8mb4 0x785C27205748455245206964", SqlQuote.Literal("x\\' WHERE id"));
        Assert.Equal("_utf8mb4 0x6100", SqlQuote.Literal("a\0"));
        Assert.Equal("'it''s'", SqlQuote.Literal("it's"));
    }

    [Fact]
    public void Dump_strings_keep_mysqldump_escapes() =>
        Assert.Equal("'a\\'b\\\\c\\nd'", SqlQuote.DumpLiteral("a'b\\c\nd"));
}

public class SplitterNoBackslashEscapesTests
{
    [Fact]
    public void Backslash_is_an_ordinary_character()
    {
        const string script = "select 'C:\\'; delete from t where id = 1; select 'x';";
        Assert.Equal(3, SqlScript.Split(script, backslashEscapes: false).Count);
        // read the default way the first string runs on and swallows everything after it, the DELETE included
        Assert.Single(SqlScript.Split(script));
        Assert.Equal("select 'C:\\'", SqlScript.StatementAt(script, 3, backslashEscapes: false)!.Text);
    }
}
