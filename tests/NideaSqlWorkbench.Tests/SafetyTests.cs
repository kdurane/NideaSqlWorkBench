using System.Text;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Core.Text;
using NideaSqlWorkbench.Core.Transfer;
using Xunit;

namespace NideaSqlWorkbench.Tests;

public class SafetyTests
{
    [Theory]
    [InlineData("DROP TABLE t", true)]
    [InlineData("/*!40000 DROP DATABASE x */", true)]
    [InlineData("DROP TEMPORARY TABLE t", false)]
    [InlineData("DELETE FROM t", true)]
    [InlineData("DELETE FROM t WHERE id = 1", false)]
    [InlineData("UPDATE t SET a = (SELECT 1 FROM b WHERE b.id = 1)", true)]
    [InlineData("UPDATE t SET a = 1 WHERE id = 2", false)]
    [InlineData("WITH x AS (SELECT 1 WHERE 1) DELETE FROM t", true)]
    [InlineData("-- hi\nTRUNCATE t", true)]
    [InlineData("SELECT 'DROP TABLE t'", false)]
    [InlineData("SET GLOBAL max_connections = 5", true)]
    [InlineData("SET @x = 5", false)]
    [InlineData("INSERT INTO t VALUES (1)", false)]
    public void DangerousStatements(string sql, bool dangerous) =>
        Assert.Equal(dangerous, Dangerous.Why(SqlScript.Split(sql)[0]) is not null);

    [Theory]
    [InlineData("CREATE USER `r`@`localhost` IDENTIFIED VIA mysql_native_password USING 'invalid' OR unix_socket", "ALTER USER a IDENTIFIED VIA mysql_native_password USING PASSWORD('x') OR unix_socket")]
    [InlineData("CREATE USER `r`@`%` IDENTIFIED BY PASSWORD '*AB' REQUIRE SSL", "ALTER USER a IDENTIFIED BY 'x'")]
    [InlineData("CREATE USER `r`@`%` IDENTIFIED VIA ed25519 USING 'abc' PASSWORD EXPIRE NEVER", "ALTER USER a IDENTIFIED VIA ed25519 USING PASSWORD('x')")]
    [InlineData("CREATE USER `r`@`%` IDENTIFIED VIA unix_socket REQUIRE SSL", "ALTER USER a IDENTIFIED VIA unix_socket OR mysql_native_password USING PASSWORD('x')")]
    [InlineData("CREATE USER `r`@`%` IDENTIFIED VIA pam USING 'mariadb' ACCOUNT LOCK", "ALTER USER a IDENTIFIED VIA pam USING 'mariadb' OR mysql_native_password USING PASSWORD('x')")]
    [InlineData("CREATE USER `r`@`%`", "ALTER USER a IDENTIFIED BY 'x'")]
    [InlineData("", "ALTER USER a IDENTIFIED BY 'x'")]
    public void PasswordKeepsOtherLogins(string create, string expected) => Assert.Equal(expected, AuthMethods.SetPassword("a", create, "x"));

    [Theory]
    [InlineData("CREATE USER `r`@`%`", true)]
    [InlineData("CREATE USER `r`@`%` REQUIRE SSL", true)]
    [InlineData("CREATE USER `r`@`%` IDENTIFIED BY PASSWORD '*AB'", false)]
    [InlineData("CREATE USER `r`@`%` IDENTIFIED VIA unix_socket", false)]
    [InlineData("CREATE USER `r`@`%` IDENTIFIED VIA unix_socket OR mysql_native_password", true)]
    public void Passwordless(string create, bool none) => Assert.Equal(none, AuthMethods.IsPasswordless(create));

    [Theory]
    [InlineData("SET NAMES latin1", true)]
    [InlineData("/*!40101 SET NAMES utf8mb4 */", true)]
    [InlineData("/*!40101 SET character_set_client = @saved_cs_client */", true)]
    [InlineData("/*!50003 SET sql_mode = 'X' */", false)]
    [InlineData("/*!40101 SET @saved_cs_client     = @@character_set_client */", false)]
    [InlineData("INSERT INTO t VALUES ('SET NAMES x')", false)]
    public void CharsetSets(string sql, bool sets) => Assert.Equal(sets, DumpRestorer.SetsCharset(sql));

    [Fact]
    public void TextFilesKeepTheirBytes()
    {
        var path = Path.GetTempFileName();
        try
        {
            byte[][] files = [[0xE9, 0x41, 0x80], [0xEF, 0xBB, 0xBF, 0x41], [0xFF, 0xFE, 0x41, 0], [0xFE, 0xFF, 0, 0x41], [0xC3, 0xA9]];
            foreach (var bytes in files)
            {
                var e = TextFile.Detect(bytes) ?? new FileEncoding("windows-1252", false);
                TextFile.Write(path, TextFile.Decode(bytes, e), e);
                Assert.Equal(bytes, File.ReadAllBytes(path));
            }
            Assert.Throws<EncoderFallbackException>(() => TextFile.Write(path, "😀", new FileEncoding("windows-1252", false)));
            Assert.Equal(files[^1], File.ReadAllBytes(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void DataFolderIsPrivate()
    {
        if (OperatingSystem.IsWindows()) return;
        var before = AppPaths.DataFolder;
        var root = Directory.CreateTempSubdirectory("nsw-test-").FullName;
        try
        {
            AppPaths.DataFolder = Path.Combine(root, "data");
            var old = Path.Combine(AppPaths.DataFolder, "history", "x.sql");
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            var outside = Path.Combine(root, "outside");
            File.WriteAllText(outside, "");
            foreach (var f in new[] { old }) File.WriteAllText(f, "");
            File.SetUnixFileMode(old, (UnixFileMode)0b110_100_100);
            File.SetUnixFileMode(outside, (UnixFileMode)0b110_100_100);
            File.CreateSymbolicLink(Path.Combine(AppPaths.DataFolder, "link"), outside);
            AppPaths.MakePrivate();
            Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(AppPaths.DataFolder));
            Assert.Equal((UnixFileMode)0b110_000_000, File.GetUnixFileMode(old));
            Assert.Equal((UnixFileMode)0b110_100_100, File.GetUnixFileMode(outside));
        }
        finally
        {
            AppPaths.DataFolder = before;
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void OneCopyPerDataFolder()
    {
        var before = AppPaths.DataFolder;
        var root = Directory.CreateTempSubdirectory("nsw-test-").FullName;
        try
        {
            AppPaths.DataFolder = Path.Combine(root, "data");
            using (var first = SingleInstance.Acquire("nsw-test"))
            {
                Assert.True(first.IsFirst);
                using var second = SingleInstance.Acquire("nsw-test");
                Assert.False(second.IsFirst);
            }
            using var next = SingleInstance.Acquire("nsw-test");   // the lock file left behind holds nobody up
            Assert.True(next.IsFirst);
        }
        finally
        {
            AppPaths.DataFolder = before;
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ConnectionBackupRoundTrips()
    {
        var p = new ConnectionProfile { Name = "a", Socket = "/run/x.sock", IsProduction = true, AllowLocalInfile = true };
        var back = ConnectionBackup.Read(ConnectionBackup.Write([p]))[0];
        Assert.Equal((p.Id, "/run/x.sock", true, false), (back.Id, back.Socket, back.IsProduction, back.AllowLocalInfile));
        Assert.Throws<InvalidDataException>(() => ConnectionBackup.Read("{}"));
        Assert.Throws<InvalidDataException>(() => ConnectionBackup.Read("nope"));
    }
}
