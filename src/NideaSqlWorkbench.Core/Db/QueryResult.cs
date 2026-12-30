namespace NideaSqlWorkbench.Core.Db;

/// <summary>What a result column is, from the server's column metadata.</summary>
public sealed record ResultColumn(
    string Name,
    string TypeName,         // "VARCHAR", "INT"...
    Type ClrType,
    string BaseTable,        // "" for computed columns
    string BaseSchema,
    string BaseColumn,
    bool IsKey,
    bool IsUnique,
    bool AllowNull,
    bool IsAutoIncrement,
    bool IsBinary,
    int Size)
{
    /// <summary>The table's name in the query (its alias): tells the two sides of a self-join apart, which <see cref="BaseTable"/> doesn't.</summary>
    public string TableAlias { get; init; } = "";

    public bool IsNumeric => ClrType == typeof(int) || ClrType == typeof(long) || ClrType == typeof(decimal) || ClrType == typeof(double) ||
                             ClrType == typeof(float) || ClrType == typeof(short) || ClrType == typeof(sbyte) || ClrType == typeof(byte) ||
                             ClrType == typeof(uint) || ClrType == typeof(ulong) || ClrType == typeof(ushort);
}

/// <summary>The outcome of one statement: a result set (columns + rows) or a row count / message, or an error.</summary>
public sealed class QueryResult
{
    public required string Sql { get; init; }
    public int StatementIndex { get; init; }
    public int Line { get; init; }
    public IReadOnlyList<ResultColumn> Columns { get; init; } = [];
    public List<object?[]> Rows { get; init; } = [];
    public bool HasResultSet => Columns.Count > 0;
    public long RowsAffected { get; set; } = -1;
    public long LastInsertId { get; set; }
    public int WarningCount { get; set; }
    public List<(string Level, int Code, string Message)> Warnings { get; } = [];
    public TimeSpan Duration { get; set; }       // until the first row / the server's reply
    public TimeSpan FetchDuration { get; set; }  // reading all rows
    /// <summary>What the server did for it (Handler_read_next, Created_tmp_tables…), when <see cref="DbSession.CollectStats"/> is on.</summary>
    public IReadOnlyList<(string Name, long Value)> Stats { get; set; } = [];
    public string? Error { get; set; }
    public int ErrorCode { get; set; }
    public bool Cancelled { get; set; }
    /// <summary>The row limit was applied (LIMIT added to a SELECT that had none), so there may be more rows.</summary>
    public bool LimitApplied { get; set; }

    /// <summary>
    /// The columns that identify a row of <see cref="SingleTable"/> (its primary key, else a unique key on NOT NULL
    /// columns), looked up after the query; empty if it has none (or is a view); null if not looked up.
    /// </summary>
    public IReadOnlyList<string>? TableKey { get; set; }

    /// <summary>
    /// All columns come from one use of one base table: the grid can be edited if that table has a key in the result.
    /// A table joined to itself doesn't count: its columns are from different rows, and the key would find only one of them.
    /// </summary>
    public string? SingleTable
    {
        get
        {
            if (Columns.Count == 0) return null;
            var t = Columns[0].BaseTable;
            var s = Columns[0].BaseSchema;
            var a = Columns[0].TableAlias;
            return t.Length > 0 && Columns.All(c => c.BaseTable == t && c.BaseSchema == s && c.TableAlias == a) ? t : null;
        }
    }

    public string Summary
    {
        get
        {
            if (Error is not null) return Cancelled ? "Cancelled" : $"Error Code: {ErrorCode}. {Error}";
            if (HasResultSet) return $"{Rows.Count} row(s) returned" + (LimitApplied ? " (limited)" : "");
            return RowsAffected >= 0 ? $"{RowsAffected} row(s) affected" + (WarningCount > 0 ? $", {WarningCount} warning(s)" : "") : "OK";
        }
    }
}
