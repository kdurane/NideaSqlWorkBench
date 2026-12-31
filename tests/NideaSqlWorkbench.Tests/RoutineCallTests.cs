using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Tests;

public class RoutineCallTests
{
    [Theory]
    [InlineData("int(11)", "5", "5")]
    [InlineData("decimal(10,2)", " -1.5 ", "-1.5")]
    [InlineData("tinyint(1)", "true", "true")]
    [InlineData("int(11)", "1 OR 1", "'1 OR 1'")]
    [InlineData("int(11)", "", "NULL")]
    [InlineData("date", "2026-01-31", "'2026-01-31'")]
    [InlineData("date", "", "NULL")]
    [InlineData("varchar(20)", "", "''")]
    [InlineData("varchar(20)", "007", "'007'")]
    [InlineData("varchar(20)", "it's", "'it''s'")]
    [InlineData("varchar(20)", null, "NULL")]
    [InlineData("datetime", @"\func NOW()", "NOW()")]
    public void Values_are_written_for_their_type(string type, string? typed, string expected)
    {
        Assert.True(RoutineCall.TryValue(new("p", type, "IN"), typed, out var sql, out _));
        Assert.Equal(expected, sql);
    }

    [Fact]
    public void An_expression_cannot_leave_the_call() =>
        Assert.False(RoutineCall.TryValue(new("p", "int", "IN"), @"\func 1); DROP TABLE x", out _, out _));

    [Fact]
    public void Out_parameters_are_shown_after_the_call()
    {
        RoutineParameter[] p = [new("a", "int", "IN"), new("n", "int", "INOUT"), new("o", "int", "OUT")];
        Assert.Equal("SET @`n` = 2;\nCALL `s`.`p`(1, @`n`, @`o`);\nSELECT @`n` AS `n`, @`o` AS `o`;\n", RoutineCall.Script("s", "p", false, p, ["1", "2", "NULL"]));
        Assert.Equal("SET @`n` = 2;\nSET @`(result)` = `s`.`p`(1, @`n`, @`o`);\nSELECT @`(result)` AS `(result)`, @`n` AS `n`, @`o` AS `o`;\n",
            RoutineCall.Script("s", "p", true, p, ["1", "2", "NULL"]));
        Assert.Equal("SELECT `s`.`f`(1);\n", RoutineCall.Script("s", "f", true, p[..1], ["1"]));
    }
}
