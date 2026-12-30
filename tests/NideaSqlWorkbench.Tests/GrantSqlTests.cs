using NideaSqlWorkbench.Core.Sql;
using Xunit;

namespace NideaSqlWorkbench.Tests;

public class GrantSqlTests
{
    private const string Acc = "'u'@'%'";

    [Fact]
    public void SchemaNamesAreEscapedAndShownPlain()
    {
        Assert.Equal(@"my\_db", GrantSql.EscapeSchema("my_db"));
        Assert.Equal(@"a\%b\\c", GrantSql.EscapeSchema(@"a%b\c"));
        Assert.False(GrantSql.IsWildcard(@"my\_db"));
        Assert.True(GrantSql.IsWildcard("my_db"));
        Assert.Equal("my_db", GrantSql.DisplaySchema(@"my\_db"));
        Assert.Equal("my_db  (pattern)", GrantSql.DisplaySchema("my_db"));
    }

    [Fact]
    public void GranteeKeepsQuotesAsTheServerShowsThem()
    {
        Assert.Equal("'o'ne'@'%'", GrantSql.Grantee("o'ne", "%"));
        Assert.Equal("'o''ne'@'%'", GrantSql.Account("o'ne", "%"));
    }

    [Fact]
    public void UnchangedGrantsGiveNothing()
    {
        var cur = new Dictionary<string, HashSet<string>> { ["s"] = ["SELECT", "GRANT OPTION"] };
        var want = new Dictionary<string, HashSet<string>> { ["s"] = ["GRANT OPTION", "SELECT"] };
        Assert.Empty(GrantSql.SchemaChanges(Acc, cur, want));
    }

    [Fact]
    public void RemovingAGrantAlsoRevokesTheGrantOption()
    {
        var cur = new Dictionary<string, HashSet<string>> { [@"my\_db"] = ["SELECT", "GRANT OPTION"] };
        Assert.Equal(["REVOKE SELECT ON `my\\_db`.* FROM 'u'@'%'", "REVOKE GRANT OPTION ON `my\\_db`.* FROM 'u'@'%'"],
            GrantSql.SchemaChanges(Acc, cur, new Dictionary<string, HashSet<string>>()));
    }

    [Fact]
    public void OnlyTheDifferenceIsGranted()
    {
        var cur = new Dictionary<string, HashSet<string>> { ["s"] = ["SELECT"] };
        var want = new Dictionary<string, HashSet<string>> { ["s"] = ["SELECT", "INSERT", "GRANT OPTION"], ["t"] = ["SELECT"] };
        Assert.Equal(["GRANT INSERT ON `s`.* TO 'u'@'%' WITH GRANT OPTION", "GRANT SELECT ON `t`.* TO 'u'@'%'"],
            GrantSql.SchemaChanges(Acc, cur, want));
    }

    [Fact]
    public void GrantsComeBeforeRevokes()
    {
        var cur = new Dictionary<string, HashSet<string>> { ["old"] = ["SELECT"], ["s"] = ["SELECT", "UPDATE", "GRANT OPTION"] };
        var want = new Dictionary<string, HashSet<string>> { ["s"] = ["SELECT", "DELETE"] };
        Assert.Equal(["GRANT DELETE ON `s`.* TO 'u'@'%'", "REVOKE SELECT ON `old`.* FROM 'u'@'%'", "REVOKE UPDATE ON `s`.* FROM 'u'@'%'", "REVOKE GRANT OPTION ON `s`.* FROM 'u'@'%'"],
            GrantSql.SchemaChanges(Acc, cur, want));
    }

    [Theory]
    [InlineData("GRANT ALL PRIVILEGES ON *.* TO `root`@`%` WITH GRANT OPTION", true)]
    [InlineData("GRANT SELECT, TRIGGER, EVENT ON *.* TO `u`@`%` IDENTIFIED BY PASSWORD '*AB'", true)]
    [InlineData("GRANT SELECT, TRIGGER ON `my\\_shop`.* TO `u`@`%`", true)]
    [InlineData("GRANT TRIGGER ON `my%`.* TO `u`@`%`", true)]
    [InlineData("GRANT TRIGGER ON `my\\_sho`.* TO `u`@`%`", false)]
    [InlineData("GRANT TRIGGER ON `my_shop`.`t` TO `u`@`%`", false)]
    [InlineData("GRANT SELECT, EVENT ON `my_shop`.* TO `u`@`%`", false)]
    [InlineData("GRANT `trigger` TO `u`@`%`", false)]
    public void Covers_ReadsShowGrants(string grant, bool covered) =>
        Assert.Equal(covered, GrantSql.Covers(["GRANT USAGE ON *.* TO `u`@`%`", grant], "my_shop", "TRIGGER"));
}
