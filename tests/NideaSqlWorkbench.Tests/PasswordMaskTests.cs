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
    [InlineData("CHANGE MASTER TO MASTER_HOST='h', MASTER_USER='u', MASTER_PASSWORD='se''c', MASTER_PORT=3306", "CHANGE MASTER TO MASTER_HOST='h', MASTER_USER='u', MASTER_PASSWORD='********', MASTER_PORT=3306")]
    [InlineData("CREATE SERVER s FOREIGN DATA WRAPPER mysql OPTIONS (HOST 'h', USER 'u',\n PASSWORD 'secret', DATABASE 'd')", "CREATE SERVER s FOREIGN DATA WRAPPER mysql OPTIONS (HOST 'h', USER 'u',\n PASSWORD '********', DATABASE 'd')")]
    [InlineData("ALTER USER a IDENTIFIED VIA unix_socket OR ed25519 USING 'hash'", "ALTER USER a IDENTIFIED VIA unix_socket OR ed25519 USING '********'")]
    [InlineData("ALTER USER a IDENTIFIED VIA ed25519 USING PASSWORD('a') OR mysql_native_password USING PASSWORD('b')", "ALTER USER a IDENTIFIED VIA ed25519 USING PASSWORD('********') OR mysql_native_password USING PASSWORD('********')")]
    public void Masks(string sql, string expected) => Assert.Equal(expected, PasswordMask.Apply(sql));
}
