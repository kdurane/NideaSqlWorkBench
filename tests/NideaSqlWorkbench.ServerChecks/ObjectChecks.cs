using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>What the object editor's Apply does to objects whose names meet.</summary>
internal static class ObjectChecks
{
    public static void Run(CheckContext c)
    {
        // as Apply: stops at the first statement the server refuses
        string Apply(string ddl, string type, string? original)
        {
            foreach (var s in ObjectScript.ForApply(ddl, type, original, mariaDb: true))
                if (c.Try(s) is { Length: > 0 } error) return error;
            return "";
        }
        string Routines() => c.Value($"SELECT GROUP_CONCAT(ROUTINE_NAME, '=', ROUTINE_DEFINITION ORDER BY ROUTINE_NAME) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = '{c.Schema}'");

        c.Sql("CREATE PROCEDURE MyProc() SELECT 1");
        Apply("CREATE PROCEDURE `myproc`() SELECT 2", "PROCEDURE", "MyProc");
        c.Same("changing only a procedure's case keeps it", "myproc=select 2", Routines().ToLowerInvariant());
        c.Sql("CREATE EVENT MyEvent ON SCHEDULE EVERY 1 DAY DO SELECT 1");
        Apply("CREATE EVENT `myevent` ON SCHEDULE EVERY 1 DAY DO SELECT 1", "EVENT", "MyEvent");
        c.Same("  and an event's", "1", c.Value($"SELECT COUNT(*) FROM information_schema.EVENTS WHERE EVENT_SCHEMA = '{c.Schema}'"));

        c.Sql("DROP PROCEDURE myproc");
        c.Sql("CREATE PROCEDURE cafe() SELECT 1");
        c.Sql("CREATE PROCEDURE other() SELECT 2");
        c.Check("a new procedure doesn't replace one with its name", Apply("CREATE PROCEDURE `cafe`() SELECT 9", "PROCEDURE", null).Contains("already exists"));
        c.Check("a rename doesn't replace another", Apply("CREATE PROCEDURE `other`() SELECT 9", "PROCEDURE", "cafe").Contains("already exists"));
        c.Check("  nor drop itself when only an accent changes", Apply("CREATE OR REPLACE PROCEDURE `café`() SELECT 9", "PROCEDURE", "cafe").Contains("already exists"));
        c.Same("  all are as they were", "cafe=SELECT 1,other=SELECT 2", Routines());
        c.Same("a rename to a free name", "cafe2=SELECT 1,other=SELECT 2", Apply("CREATE PROCEDURE `cafe2`() SELECT 1", "PROCEDURE", "cafe") + Routines());
    }
}
