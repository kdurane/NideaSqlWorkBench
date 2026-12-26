using NideaSqlWorkbench.Core.Sql;
using Xunit;

namespace NideaSqlWorkbench.Tests;

public class PasswordMaskTests
{
    [Theory]
    [InlineData("CREATE USER 'a'@'%' IDENTIFIED BY 'se''cr\\'et'", "CREATE USER 'a'@'%' IDENTIFIED BY '********'")]
    [InlineData("ALTER USER a IDENTIFIED BY PASSWORD '*ABCDEF'", "ALTER USER a IDENTIFIED BY PASSWORD '********'")]
    [InlineData("ALTER USER a IDENTIFIED VIA ed25519 USING PASSWORD('pw')", "ALTER USER a IDENTIFIED VIA ed25519 USING PASSWORD('********')")]
    [InlineData("SET PASSWORD FOR 'a'@'%' = PASSWORD(\"pw\")", "SET PASSWORD FOR 'a'@'%' = PASSWORD('********')")]
    [InlineData("SET PASSWORD = 'hash'", "SET PASSWORD = '********'")]
    [InlineData("SELECT 'IDENTIFIED' FROM t WHERE password = 'x'", "SELECT 'IDENTIFIED' FROM t WHERE password = 'x'")]
    public void Masks(string sql, string expected) => Assert.Equal(expected, PasswordMask.Apply(sql));
}
