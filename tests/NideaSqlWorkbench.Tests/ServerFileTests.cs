using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Server;

namespace NideaSqlWorkbench.Tests;

public class ServerFileTests
{
    private const string Cnf = "# main\n[client]\nport=3306\n\n[mysqld]\nmax_connections = 100 # default\nskip-networking\n# old\nmax-connections=150\npid-file=\"/run/my #1.pid\"\n\n!includedir /etc/my.cnf.d\n";

    [Fact]
    public void Options_are_read_as_the_server_does()
    {
        var f = OptionFile.Parse(Cnf);
        Assert.Equal(["client", "mysqld"], f.Sections);
        Assert.Equal("150", f.Get("mysqld", "max_connections"));   // the last one, - and _ alike
        Assert.Equal("/run/my #1.pid", f.Get("mysqld", "pid_file"));
        Assert.Contains(("skip-networking", null), f.Options("mysqld"));
        Assert.Equal(Cnf, f.ToString());
    }

    [Fact]
    public void Only_the_changed_lines_change()
    {
        var f = OptionFile.Parse(Cnf);
        f.Set("mysqld", "max_connections", "200");
        f.Set("mysqld", "slow_query_log", "1");
        f.Remove("mysqld", "skip_networking");
        Assert.Equal(Cnf.Replace("max-connections=150", "max_connections = 200").Replace("\nskip-networking", "\n#skip-networking")
            .Replace("#1.pid\"\n", "#1.pid\"\nslow_query_log = 1\n"), f.ToString());
        f.Set("mariadb", "log_error", "/var/log/a b.log");
        Assert.EndsWith("!includedir /etc/my.cnf.d\n\n[mariadb]\nlog_error = /var/log/a b.log\n", f.ToString());
        Assert.Throws<ArgumentException>(() => f.Set("mysqld", "a", "1\nplugin_load=evil"));
        f.Set("mysqld", "init_connect", @"SET a='x\y' # z");
        Assert.Equal(@"SET a='x\y' # z", f.Get("mysqld", "init_connect"));
    }

    [Theory]
    [InlineData("SELECT * FORM t", "'FORM t' at line 1", "FORM", 9)]
    [InlineData("SELECT 1,\n  FROM t\nWHERE", "'FROM t\nWHERE' at line 2", "FROM", 12)]
    public void A_syntax_error_is_found_in_the_text(string sql, string near, string word, int start)
    {
        var e = SyntaxChecker.Locate(sql, "You have an error in your SQL syntax; … right syntax to use near " + near);
        Assert.Equal((start, word), (e.Start, sql.Substring(e.Start, e.Length)));
    }

    [Fact]
    public void A_statement_cut_off_is_marked_at_its_end() =>
        Assert.Equal(12, SyntaxChecker.Locate("SELECT * FROM ", "syntax to use near '' at line 1").Start);

    [Fact]
    public async Task Files_are_written_whole_with_a_backup()
    {
        if (OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("nsw-test-");
        try
        {
            var path = Path.Combine(folder.FullName, "it's $(a) file.cnf");
            File.WriteAllText(path, Cnf);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            await using var m = new ServerMachine(new LocalShell(), _ => Task.FromResult<string?>(null));
            Assert.Equal("!includedir /etc/my.cnf.d\n", await m.TailAsync(path, 27));
            var backup = await m.WriteAsync(path, "new\n", Cnf);
            Assert.Equal(("new\n", Cnf), (File.ReadAllText(path), File.ReadAllText(backup)));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(path));
            await Assert.ThrowsAsync<IOException>(() => m.WriteAsync(path, "x", Cnf));   // changed meanwhile
            await Assert.ThrowsAsync<IOException>(() => m.ReadAsync(Path.Combine(folder.FullName, "none")));
        }
        finally { folder.Delete(true); }
    }
}
