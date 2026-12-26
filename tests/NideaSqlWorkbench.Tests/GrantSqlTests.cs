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
        Assert.Equal("'o\\'ne'@'%'", GrantSql.Account("o'ne", "%"));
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
        Assert.Equal(["REVOKE ALL PRIVILEGES ON `my\\_db`.* FROM 'u'@'%'", "REVOKE GRANT OPTION ON `my\\_db`.* FROM 'u'@'%'"],
            GrantSql.SchemaChanges(Acc, cur, new Dictionary<string, HashSet<string>>()));
    }

    [Fact]
    public void ChangedGrantIsRevokedAndGrantedAgain()
    {
        var cur = new Dictionary<string, HashSet<string>> { ["s"] = ["SELECT"] };
        var want = new Dictionary<string, HashSet<string>> { ["s"] = ["SELECT", "INSERT", "GRANT OPTION"], ["t"] = ["SELECT"] };
        Assert.Equal(["REVOKE ALL PRIVILEGES ON `s`.* FROM 'u'@'%'", "GRANT SELECT, INSERT ON `s`.* TO 'u'@'%' WITH GRANT OPTION", "GRANT SELECT ON `t`.* TO 'u'@'%'"],
            GrantSql.SchemaChanges(Acc, cur, want));
    }
}
