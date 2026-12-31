using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Tests;

public class FormatterTests
{
    [Fact]
    public void FormatsSelect()
    {
        var f = SqlFormatter.Format("select a, b.c, count(*) from t join u on u.id = t.uid and u.x = 1 where a > 1 and b between 1 and 2 group by a order by b desc limit 10;");
        Assert.Equal("""
            SELECT
                a,
                b.c,
                COUNT(*)
            FROM t
            JOIN u
                ON u.id = t.uid
                AND u.x = 1
            WHERE a > 1
                AND b BETWEEN 1 AND 2
            GROUP BY a
            ORDER BY b DESC
            LIMIT 10;
            """, f);
    }

    [Fact]
    public void IndentsSubquery()
    {
        var f = SqlFormatter.Format("select * from (select id from t where x = 'a b') s");
        Assert.Equal("""
            SELECT *
            FROM (
                SELECT id
                FROM t
                WHERE x = 'a b'
            ) s
            """, f);
    }

    [Fact]
    public void InsertValues()
    {
        var f = SqlFormatter.Format("insert into t (a, b) values (1, 'x')");
        Assert.Equal("INSERT INTO t (a, b)\nVALUES (1, 'x')", f);
    }

    [Fact]
    public void KeepsComments()
    {
        var f = SqlFormatter.Format("select 1 -- one\n, 2");
        Assert.Contains("-- one", f);
    }

    [Fact]
    public void Routine_comment_inside_a_statement_keeps_its_line()
    {
        var f = RoutineFormatter.Format("""
            begin
            select a.id as id,
              -- a.box as box,
              ceiling(sum(b.q)) as box -- the last one
            from a where a.id = p;
            end
            """);
        Assert.Equal("""
            BEGIN
                SELECT
                    a.id AS id,
                    -- a.box as box,
                    CEILING(SUM(b.q)) AS box -- the last one
                FROM a
                WHERE a.id = p;
            END
            """, f);
    }

    [Theory]
    [InlineData("begin select 1 -- c\n; select 2; end")]
    [InlineData("begin if a > 1 -- c\n and b then select 1; end if; end")]
    [InlineData("begin if a > 1 -- c\n then select 1; elseif b # d\n then select 2; else -- e\n select 3; end if; end")]
    [InlineData("begin while a -- c\n do set a = 0; end while -- d\n; end")]
    [InlineData("begin case x -- c\n when 1 -- d\n then select 1; end case; end")]
    [InlineData("begin repeat set a = 1; until a -- c\n end repeat; end")]
    [InlineData("begin l: -- c\n loop leave l; end loop l; end")]
    [InlineData("begin set a = 'one\n  two\nthree'; if a = 'x\ny' then select 1; end if; end")]
    [InlineData("begin select 1 /* one\n two */, 2; end -- done")]
    public void Routine_layout_changes_only_spacing(string sql)
    {
        var f = RoutineFormatter.Format(sql);
        Assert.NotEqual(sql, f);   // laid out, not given up on
        Assert.True(SqlFormatter.SameCode(sql, f), f);
        Assert.Equal(f, RoutineFormatter.Format(f));
    }
}

public class ObjectScriptTests
{
    [Fact]
    public void ViewDisplayLikeWorkbench()
    {
        var d = ObjectScript.ForDisplay("CREATE ALGORITHM=UNDEFINED DEFINER=`appuser`@`%` SQL SECURITY DEFINER VIEW `shop`.`v` AS select `a`.`x` AS `x`,`a`.`y` AS `y` from `shop`.`t` `a`", "VIEW", "shop");
        Assert.Equal("""
            CREATE
                ALGORITHM = UNDEFINED
                DEFINER = `appuser`@`%`
                SQL SECURITY DEFINER
            VIEW `v` AS
                SELECT
                    `a`.`x` AS `x`,
                    `a`.`y` AS `y`
                FROM `t` `a`
            """, d);
        Assert.Equal("v", ObjectScript.ParseName(d, "VIEW"));
    }

    [Theory]
    [InlineData("stock_view")]
    [InlineData("actionmessagebuttons_view")]
    [InlineData("View_Of_Things")]
    [InlineData("has as in it")]
    public void ViewNameKeptExactly(string name)
    {
        // a text replace of "view" → "VIEW" once renamed `stock_view` to `stock_VIEW`: Apply then created the new name
        // and dropped the original
        var q = "`" + name + "`";
        var d = ObjectScript.ForDisplay($"CREATE ALGORITHM=UNDEFINED DEFINER=`appuser`@`%` SQL SECURITY DEFINER VIEW `shop`.{q} AS select 1 AS `a`", "VIEW", "shop");
        Assert.Contains($"VIEW {q} AS", d);
        Assert.Equal(name, ObjectScript.ParseName(d, "VIEW"));
        var apply = ObjectScript.ForApply(d, "VIEW", name, mariaDb: true);
        Assert.Single(apply);   // no DROP of a "renamed" original
        Assert.DoesNotContain("DROP", apply[0]);
    }

    [Fact]
    public void RoutineAndTriggerBodiesKeptExactly()
    {
        // the user's code, schema-qualified name included: Apply of an unchanged one must put back the same text
        var trigger = "CREATE DEFINER=`appuser`@`%` TRIGGER `shop_test`.`bom_AFTER_INSERT` AFTER INSERT ON `bom` FOR EACH ROW\n" +
                      "BEGIN\ninsert into `shop_test`.log (a) values ('`shop_test`.x');\nEND";
        Assert.Equal(trigger, ObjectScript.ForDisplay(trigger, "TRIGGER", "shop_test"));
        Assert.Equal("bom_AFTER_INSERT", ObjectScript.ParseName(trigger, "TRIGGER"));
        Assert.Equal(("AFTER", "INSERT"), ObjectScript.ParseTriggerTiming(trigger));
        var proc = "CREATE DEFINER=`appuser`@`%` PROCEDURE `p`()\nBEGIN\nUPDATE `shop_test`.`inventory` SET qty = 0;\nEND";
        Assert.Equal(proc, ObjectScript.ForDisplay(proc, "PROCEDURE", "shop_test"));
    }

    [Fact]
    public void TriggerTimingReadFromDdl()
    {
        Assert.Equal(("AFTER", "UPDATE"), ObjectScript.ParseTriggerTiming(
            "CREATE DEFINER=`appuser`@`%` TRIGGER `shop_main`.`stock_AFTER_UPDATE` after update ON `stock` FOR EACH ROW\nBEGIN\nEND"));
        Assert.Equal(("BEFORE", "DELETE"), ObjectScript.ParseTriggerTiming("CREATE TRIGGER IF NOT EXISTS t BEFORE DELETE ON x FOR EACH ROW SET @a = 1"));
        Assert.Null(ObjectScript.ParseTriggerTiming("CREATE TRIGGER `t` BEF"));
        var ddl = ObjectScript.TriggerTemplate("orders_AFTER_INSERT", "orders", "AFTER", "INSERT");
        Assert.Equal(("AFTER", "INSERT"), ObjectScript.ParseTriggerTiming(ddl));
        Assert.Equal("orders_AFTER_INSERT", ObjectScript.ParseName(ddl, "TRIGGER"));
    }

    [Fact]
    public void ApplyUsesOrReplaceOnMariaDb()
    {
        var s = ObjectScript.ForApply("CREATE DEFINER=`root`@`%` PROCEDURE `p`()\nBEGIN SELECT 1; END", "PROCEDURE", "p", mariaDb: true);
        Assert.Equal(["CREATE OR REPLACE DEFINER=`root`@`%` PROCEDURE `p`()\nBEGIN SELECT 1; END"], s);
    }

    [Fact]
    public void ApplyRenameDropsOldAfterCreatingNew()
    {
        var s = ObjectScript.ForApply("CREATE VIEW `v2` AS SELECT 1", "VIEW", "v1", mariaDb: true);
        Assert.Equal(["CREATE VIEW `v2` AS SELECT 1", "DROP VIEW IF EXISTS `v1`"], s);
    }

    [Theory]
    [InlineData("PROCEDURE", "CREATE PROCEDURE `myproc`() SELECT 1")]
    [InlineData("EVENT", "CREATE EVENT `myproc` ON SCHEDULE EVERY 1 DAY DO SELECT 1")]
    public void ApplyCaseOnlyRenameNeverDrops(string type, string ddl)
    {
        // the same object to the server: a DROP of the old spelling removed the one just created
        Assert.Equal(["CREATE OR REPLACE" + ddl[6..]], ObjectScript.ForApply(ddl, type, "MyProc", mariaDb: true));
        Assert.Equal(["DROP " + type + " IF EXISTS `MyProc`", ddl], ObjectScript.ForApply(ddl, type, "MyProc", mariaDb: false));
    }

    [Fact]
    public void ApplyNewObjectDoesNotReplaceOneWithItsName()
    {
        var ddl = "CREATE PROCEDURE `p`() SELECT 1";
        Assert.Equal([ddl], ObjectScript.ForApply(ddl, "PROCEDURE", null, mariaDb: true));
        // asked for in so many words
        Assert.Equal(["CREATE OR REPLACE PROCEDURE p() SELECT 1"], ObjectScript.ForApply("CREATE OR REPLACE PROCEDURE p() SELECT 1", "PROCEDURE", null, mariaDb: true));
    }

    [Fact]
    public void ApplyRenameIgnoresTypedOrReplace() =>
        Assert.Equal(["-- note\nCREATE VIEW `v2` AS SELECT 1", "DROP VIEW IF EXISTS `v1`"],
            ObjectScript.ForApply("-- note\nCREATE  or replace VIEW `v2` AS SELECT 1", "VIEW", "v1", mariaDb: true));

    [Fact]
    public void ApplyOnMySqlDropsRoutineFirst()
    {
        var s = ObjectScript.ForApply("CREATE PROCEDURE `p`() SELECT 1", "PROCEDURE", "p", mariaDb: false);
        Assert.Equal(["DROP PROCEDURE IF EXISTS `p`", "CREATE PROCEDURE `p`() SELECT 1"], s);
    }
}

public class RoutineLayoutTests
{
    [Fact]
    public void LaysOutOneLineProcedure()
    {
        var create = "CREATE DEFINER=`root`@`%` PROCEDURE `p`(IN x INT) BEGIN DECLARE n INT DEFAULT 0; IF x > 1 THEN UPDATE t SET a = 1 WHERE id = x; ELSEIF x = 0 THEN SET n = 2; ELSE SELECT 1; END IF; WHILE n < 3 DO SET n = n + 1; END WHILE; END";
        var s = ObjectScript.Layout(create, "PROCEDURE");
        Assert.Equal("""
            CREATE DEFINER=`root`@`%` PROCEDURE `p`(IN x INT)
            BEGIN
                DECLARE n INT DEFAULT 0;
                IF x > 1 THEN
                    UPDATE t
                    SET a = 1
                    WHERE id = x;
                ELSEIF x = 0 THEN
                    SET n = 2;
                ELSE
                    SELECT 1;
                END IF;
                WHILE n < 3 DO
                    SET n = n + 1;
                END WHILE;
            END
            """, s);
    }

    [Fact]
    public void KeepsWrittenLayout()
    {
        var create = "CREATE PROCEDURE p()\nBEGIN\n  SELECT 1;\nEND";
        Assert.Equal(create, ObjectScript.Layout(create, "PROCEDURE"));
    }

    [Fact]
    public void LaysOutView()
    {
        var s = ObjectScript.Layout("CREATE ALGORITHM=UNDEFINED DEFINER=`root`@`localhost` SQL SECURITY DEFINER VIEW `v` AS select `o`.`id` AS `id`,`c`.`name` AS `name` from (`orders` `o` join `customers` `c` on(`c`.`id` = `o`.`customer_id`)) where `o`.`total` > 0", "VIEW");
        Assert.Contains("VIEW `v` AS\n    SELECT\n        `o`.`id` AS `id`,", s);
        Assert.Contains("\n    WHERE `o`.`total` > 0", s);
    }
}
