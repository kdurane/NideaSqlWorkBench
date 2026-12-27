using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Tests;

/// <summary>Server version parsing and the per-version rules (checked against real 10.11 / 11.8 / 12.3 / 13.0 servers).</summary>
public class ServerVersionTests
{
    [Fact]
    public void ReadsUbuntuPackageVersionWithHandshakePrefix()
    {
        // what the user's production server sends: MariaDB's "5.5.5-" prefix, then the Ubuntu package suffix
        var s = ServerInfo.Parse("5.5.5-10.11.14-MariaDB-0ubuntu0.24.04.1");
        Assert.True(s.IsMariaDb);
        Assert.Equal(new Version(10, 11, 14), s.Version);
        Assert.Equal("0ubuntu0.24.04.1", s.Build);
        Assert.Equal("MariaDB 10.11.14 (Ubuntu 24.04 package)", s.DisplayName);
    }

    [Theory]
    [InlineData("10.11.14-MariaDB-0ubuntu0.24.04.1", "MariaDB 10.11.14 (Ubuntu 24.04 package)")]   // Workbench's saved form
    [InlineData("11.8.10-MariaDB-ubu2404", "MariaDB 11.8.10 (MariaDB repository, Ubuntu 24.04)")]
    [InlineData("12.3.4-MariaDB", "MariaDB 12.3.4")]
    [InlineData("10.6.18-MariaDB-log", "MariaDB 10.6.18")]
    [InlineData("10.11.6-MariaDB-0+deb12u1", "MariaDB 10.11.6 (Debian 12)")]
    [InlineData("8.0.36-0ubuntu0.22.04.1", "MySQL 8.0.36 (Ubuntu 22.04 package)")]
    public void DisplayNames(string raw, string expected) => Assert.Equal(expected, ServerInfo.Parse(raw).DisplayName);

    [Fact]
    public void UnknownVersionHasNoFeatures()
    {
        var s = ServerInfo.Parse("");
        Assert.False(s.IsKnown);
        Assert.False(s.IgnoredIndexes);
        Assert.False(ServerInfo.Parse("garbage").UuidType);
    }

    [Fact]
    public void FeaturesFollowTheVersion()
    {
        var prod = ServerInfo.Parse("5.5.5-10.11.14-MariaDB-0ubuntu0.24.04.1");
        Assert.True(prod.IgnoredIndexes);
        Assert.True(prod.UuidType);
        Assert.True(prod.Inet4Type);
        Assert.False(prod.VectorType);
        Assert.False(prod.SnapshotIsolationByDefault);
        Assert.False(prod.MultiEventTriggers);

        var lts118 = ServerInfo.Parse("11.8.10-MariaDB-ubu2404");
        Assert.True(lts118.VectorType);
        Assert.True(lts118.SnapshotIsolationByDefault);
        Assert.False(lts118.XmlType);

        var lts123 = ServerInfo.Parse("12.3.4-MariaDB-ubu2404");
        Assert.True(lts123.XmlType);
        Assert.True(lts123.MultiEventTriggers);
        Assert.False(lts123.UpdateReturning);

        Assert.True(ServerInfo.Parse("13.0.2-MariaDB-ubu2604").UpdateReturning);

        // MariaDB version numbers mean nothing for MySQL
        Assert.False(ServerInfo.Parse("8.0.36").IgnoredIndexes);
        // the handshake prefix must not be read as version 5.5
        Assert.True(ServerInfo.Parse("5.5.5-10.6.1-MariaDB").IgnoredIndexes);
    }

    [Fact]
    public void TypeListHasOnlyTheServersTypes()
    {
        var prod = ServerInfo.Parse("10.11.14-MariaDB").ColumnTypes(["int"]);
        Assert.Contains("uuid", prod);
        Assert.Contains("inet4", prod);
        Assert.DoesNotContain(prod, t => t.StartsWith("vector"));
        Assert.DoesNotContain("xmltype", prod);
        Assert.Contains("xmltype", ServerInfo.Parse("12.3.4-MariaDB").ColumnTypes(["int"]));
    }

    [Theory]
    [InlineData("conversion")]   // reserved from 12.3
    [InlineData("current_path")]
    [InlineData("to_date")]      // reserved from 13.0
    [InlineData("vector")]       // reserved from 11.8
    public void NewlyReservedWordsAreQuoted(string name) => Assert.Equal($"`{name}`", SqlQuote.IdentifierIfNeeded(name));

    [Fact]
    public void MultiEventTriggerTiming()
    {
        Assert.Equal(("BEFORE", "INSERT,UPDATE"), ObjectScript.ParseTriggerTiming("CREATE TRIGGER tr BEFORE INSERT OR UPDATE ON t FOR EACH ROW SET @a = 1"));
        // written in any order, given in information_schema's order (INSERT, UPDATE, DELETE)
        Assert.Equal(("AFTER", "INSERT,DELETE"), ObjectScript.ParseTriggerTiming("CREATE TRIGGER tr AFTER DELETE OR INSERT ON t FOR EACH ROW SET @a = 1"));
        Assert.Equal(("AFTER", "UPDATE,DELETE"), ObjectScript.ParseTriggerTiming(
            "CREATE DEFINER=`root`@`localhost` TRIGGER tr_of AFTER DELETE OR UPDATE OF `conversion`, pid ON t FOR EACH ROW SET @a=1"));
        Assert.Equal(("AFTER", "UPDATE"), ObjectScript.ParseTriggerTiming("CREATE TRIGGER tr AFTER UPDATE OF a, b ON t FOR EACH ROW SET @a = 1"));
        Assert.Null(ObjectScript.ParseTriggerTiming("CREATE TRIGGER tr AFTER INSERT OR FOO ON t FOR EACH ROW SET @a = 1"));
        Assert.Equal("INSERT OR UPDATE", ObjectScript.TriggerEventDisplay("INSERT,UPDATE"));
        Assert.Equal("INSERT", ObjectScript.FirstTriggerEvent("INSERT,UPDATE"));
    }

    [Fact]
    public void CompletionStartsWithFunctionsEveryServerHas()
    {
        Assert.Contains("CONCAT", SqlKeywords.CommonFunctions);
        Assert.DoesNotContain("VEC_DISTANCE", SqlKeywords.CommonFunctions);   // 11.7+: only when the server lists it
        Assert.True(SqlKeywords.Functions.Contains("VEC_DISTANCE"));          // but always coloured
    }

    [Fact]
    public void RestoreIntoAnotherSchemaRetargetsTriggerHeaderOnly()
    {
        // Workbench-style: schema-qualified name; the body's own schema reference is left alone
        var wb = "CREATE DEFINER=`SYSUSER`@`%` TRIGGER `MariaDB_practice`.`bom_AFTER_INSERT` AFTER INSERT ON `bom` FOR EACH ROW\n" +
                 "BEGIN\ninsert into `MariaDB_practice`.log (a) values (1);\nEND";
        Assert.Equal(wb.Replace("TRIGGER `MariaDB_practice`.", "TRIGGER `copy`."), SqlNames.RetargetTrigger(wb, "copy"));
        // unquoted, both qualified, inside the dump's /*!50003 */ wrapper, several events with UPDATE OF
        Assert.Equal("/*!50003 CREATE DEFINER=`root`@`%` TRIGGER `copy`.newer_of AFTER DELETE OR UPDATE OF `to_date`, `vector` ON `copy`.newer FOR EACH ROW SET @x = 1 */",
            SqlNames.RetargetTrigger("/*!50003 CREATE DEFINER=`root`@`%` TRIGGER vertest.newer_of AFTER DELETE OR UPDATE OF `to_date`, `vector` ON vertest.newer FOR EACH ROW SET @x = 1 */", "copy"));
        // unqualified, and other statements: unchanged
        const string plain = "CREATE TRIGGER t_ai AFTER INSERT ON t FOR EACH ROW SET @a = 1";
        Assert.Equal(plain, SqlNames.RetargetTrigger(plain, "copy"));
        const string view = "CREATE VIEW `db`.`v` AS SELECT 1 AS `trigger`";
        Assert.Equal(view, SqlNames.RetargetTrigger(view, "copy"));
        const string proc = "CREATE PROCEDURE `p`() BEGIN CREATE TRIGGER `db`.`x` AFTER INSERT ON `db`.`t` FOR EACH ROW SET @a = 1; END";
        Assert.Equal(proc, SqlNames.RetargetTrigger(proc, "copy"));
    }
}
