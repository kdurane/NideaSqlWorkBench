using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Tests;

public class SessionStateTests
{
    private static bool Leaves(string sql, bool autoCommitOff = false) => SessionState.LeavesState(SqlScript.Split(sql)[0], autoCommitOff);

    [Theory]
    [InlineData("SET @x = 1")]
    [InlineData("set session sql_mode = ''")]
    [InlineData("SET NAMES utf8mb4")]
    [InlineData("SET @@session.wait_timeout = 10")]
    [InlineData("/* c */ CREATE TEMPORARY TABLE t (a int)")]
    [InlineData("CREATE OR REPLACE TEMPORARY TABLE t (a int)")]
    [InlineData("START TRANSACTION")]
    [InlineData("begin")]
    [InlineData("BEGIN WORK")]
    [InlineData("LOCK TABLES t WRITE")]
    [InlineData("PREPARE s FROM 'select 1'")]
    [InlineData("SELECT COUNT(*) INTO @n FROM t")]
    [InlineData("SELECT @r := @r + 1 FROM t")]
    public void StatementsThatLeaveSomethingInTheSession(string sql) => Assert.True(Leaves(sql));

    [Theory]
    [InlineData("SELECT * FROM t")]
    [InlineData("SELECT @x, @@version")]
    [InlineData("SET GLOBAL max_connections = 200")]
    [InlineData("SET @@global.max_connections = 200")]
    [InlineData("SET PASSWORD FOR u = PASSWORD('x')")]
    [InlineData("SET STATEMENT max_statement_time = 1 FOR SELECT 1")]
    [InlineData("CREATE TABLE t (a int)")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("BEGIN NOT ATOMIC SELECT 1; END")]
    [InlineData("SELECT 'SET @x = 1'")]
    public void StatementsThatDont(string sql) => Assert.False(Leaves(sql));

    [Fact]
    public void ChangesWithAutocommitOffAreAnOpenTransaction()
    {
        Assert.True(Leaves("UPDATE t SET a = 1", autoCommitOff: true));
        Assert.False(Leaves("SELECT * FROM t", autoCommitOff: true));
    }
}
