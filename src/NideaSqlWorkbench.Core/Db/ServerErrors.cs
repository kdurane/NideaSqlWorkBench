using MySqlConnector;

namespace NideaSqlWorkbench.Core.Db;

/// <summary>Server error messages, with a plain explanation added for the ones that need it.</summary>
public static class ServerErrors
{
    /// <summary>ER_CHECKREAD: "Record has changed since last read in table ...".</summary>
    public const int RecordChangedSinceRead = 1020;

    /// <summary>The error's message, plus what it means and what to do for errors that are easy to misread.</summary>
    public static string Describe(Exception e)
    {
        if (e is not MySqlException m) return e.Message;
        return m.Number switch
        {
            // innodb_snapshot_isolation (on by default from MariaDB 11.6): a REPEATABLE READ transaction tried to change
            // a row that another connection changed after this transaction's snapshot was taken
            RecordChangedSinceRead => m.Message + "\n\nAnother connection changed this row after your transaction started "
                + "(innodb_snapshot_isolation stops it being overwritten). ROLLBACK, read the row again and redo the change.",
            // sql_safe_updates (Settings > SQL Editor > Safe updates)
            1175 => m.Message + "\n\nSafe updates is on: UPDATE and DELETE need a key column in WHERE, or a LIMIT. Add one, or if you do mean "
                + "every row, run SET sql_safe_updates = 0 in this tab first (Settings > SQL Editor turns it off for new tabs).",
            _ => m.Message,
        };
    }
}
