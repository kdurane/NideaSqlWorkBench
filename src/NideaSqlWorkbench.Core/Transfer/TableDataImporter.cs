using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Sql;
using MySqlConnector;

namespace NideaSqlWorkbench.Core.Transfer;

public enum DuplicateHandling { Error, Skip, Replace }

/// <summary>A file column going into a table column.</summary>
public sealed record ImportMapping(int Source, string Target);

public sealed class TableImportOptions
{
    public required string Schema { get; init; }
    public required string Table { get; init; }
    /// <summary>A new table: its CREATE TABLE for a given qualified name; null to import into an existing table.</summary>
    public Func<string, string>? CreateTable { get; init; }
    /// <summary>With <see cref="CreateTable"/>: replace a table of that name (only once every row has gone in).</summary>
    public bool DropExisting { get; init; }
    /// <summary>Delete the table's rows first (inside the import's transaction, so a failed import keeps them).</summary>
    public bool DeleteExistingRows { get; init; }
    public required IReadOnlyList<ImportMapping> Columns { get; init; }
    public static readonly string[] DefaultNullMarkers = ["NULL", "\\N"];
    /// <summary>Empty fields go in as NULL (otherwise as '').</summary>
    public bool EmptyAsNull { get; init; } = true;
    /// <summary>Text that means NULL ("NULL", "\N"); compared exactly.</summary>
    public IReadOnlyList<string> NullMarkers { get; init; } = DefaultNullMarkers;
    public DuplicateHandling Duplicates { get; init; } = DuplicateHandling.Error;
    /// <summary>Values that don't fit the column are errors, not silently cut or zeroed (strict sql_mode for the import).</summary>
    public bool Strict { get; init; } = true;
    public int MaxStatementBytes { get; init; } = 1024 * 1024;
}

public sealed record TableImportProgress(long Rows, double Fraction);

/// <summary>
/// Loads a <see cref="TabularReader"/>'s rows into a table with multi-row INSERTs, all in one transaction: if anything
/// fails the table is left as it was. A new table is filled under a scratch name and renamed into place at the end, so
/// a failed import leaves no half-made table behind and doesn't replace the old one.
/// </summary>
public sealed partial class TableDataImporter(DbEndpoint endpoint)
{
    public async Task<long> ImportAsync(TabularReader reader, TableImportOptions o, IProgress<TableImportProgress>? progress, CancellationToken ct)
    {
        if (o.Columns.Count == 0) throw new InvalidOperationException("No columns to import.");
        await endpoint.PrepareAsync(ct);
        await using var conn = new MySqlConnection(endpoint.Build(o.Schema).ConnectionString);
        await conn.OpenAsync(ct);
        if (o.Strict) await Exec(conn, "SET SESSION sql_mode = CONCAT_WS(',', NULLIF(@@sql_mode, ''), 'STRICT_ALL_TABLES')", ct);

        var final = SqlQuote.Qualified(o.Schema, o.Table);
        string? scratch = null;
        if (o.CreateTable is not null)
        {
            var name = (o.Table.Length > 48 ? o.Table[..48] : o.Table) + "__nsw_import";
            scratch = SqlQuote.Qualified(o.Schema, name);
            await Exec(conn, $"DROP TABLE IF EXISTS {scratch}", ct);
            await Exec(conn, o.CreateTable(scratch), ct);
        }
        try
        {
            var rows = await InsertAsync(conn, reader, o, scratch ?? final, progress, ct);
            if (scratch is not null)
            {
                // the old table goes only now; FK checks off so tables referencing it by name pick up the new one
                await Exec(conn, "SET SESSION foreign_key_checks = 0", ct);
                if (o.DropExisting) await Exec(conn, $"DROP TABLE IF EXISTS {final}", ct);
                await Exec(conn, $"RENAME TABLE {scratch} TO {final}", ct);
                await Exec(conn, "SET SESSION foreign_key_checks = 1", ct);
                scratch = null;
            }
            return rows;
        }
        finally
        {
            if (scratch is not null)
                try { await Exec(conn, $"DROP TABLE IF EXISTS {scratch}", CancellationToken.None); }
                catch (MySqlException) { /* the connection's gone: nothing more to do */ }
        }
    }

    private static async Task<long> InsertAsync(MySqlConnection conn, TabularReader reader, TableImportOptions o, string table,
        IProgress<TableImportProgress>? progress, CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (o.DeleteExistingRows) await Exec(conn, $"DELETE FROM {table}", ct, tx);

        var verb = o.Duplicates == DuplicateHandling.Skip ? "INSERT IGNORE" : "INSERT";
        var prefix = $"{verb} INTO {table} ({string.Join(", ", o.Columns.Select(c => SqlQuote.Identifier(c.Target)))}) VALUES ";
        var suffix = o.Duplicates == DuplicateHandling.Replace
            ? " ON DUPLICATE KEY UPDATE " + string.Join(", ", o.Columns.Select(c => $"{SqlQuote.Identifier(c.Target)} = VALUES({SqlQuote.Identifier(c.Target)})"))
            : "";
        var nulls = new HashSet<string>(o.NullMarkers, StringComparer.Ordinal);

        var sb = new StringBuilder();
        long rows = 0, batchFirstRow = 1;
        var lastReport = Environment.TickCount64;

        async Task Flush()
        {
            if (sb.Length == 0) return;
            sb.Append(suffix);
            try
            {
                await Exec(conn, sb.ToString(), ct, tx);
            }
            catch (MySqlException e)
            {
                throw new TableImportException(Describe(e.Message, batchFirstRow, o.Columns), e);
            }
            sb.Clear();
        }

        foreach (var row in reader.ReadRows())
        {
            ct.ThrowIfCancellationRequested();
            if (sb.Length == 0)
            {
                sb.Append(prefix);
                batchFirstRow = rows + 1;
            }
            else sb.Append(',');
            sb.Append('(');
            for (var i = 0; i < o.Columns.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var src = o.Columns[i].Source;
                var v = src < row.Length ? row[src] : null;
                if (v is null || nulls.Contains(v) || (o.EmptyAsNull && v.Length == 0)) sb.Append("NULL");
                else sb.Append(SqlQuote.String(v));
            }
            sb.Append(')');
            rows++;
            if (sb.Length >= o.MaxStatementBytes) await Flush();
            if (Environment.TickCount64 - lastReport > 200)
            {
                progress?.Report(new TableImportProgress(rows, reader.Progress));
                lastReport = Environment.TickCount64;
            }
        }
        await Flush();
        await tx.CommitAsync(ct);
        progress?.Report(new TableImportProgress(rows, 1));
        return rows;
    }

    /// <summary>The server says "at row N" of the INSERT: turn that into the file's data row.</summary>
    internal static string Describe(string message, long batchFirstRow, IReadOnlyList<ImportMapping> columns)
    {
        var m = AtRow().Match(message);
        if (!m.Success || !long.TryParse(m.Groups[1].Value, out var n)) return $"{message} (in the rows from data row {batchFirstRow:N0})";
        return AtRow().Replace(message, $"at data row {batchFirstRow + n - 1:N0}");
    }

    [GeneratedRegex(@"at row (\d+)")]
    private static partial Regex AtRow();

    private static async Task Exec(MySqlConnection conn, string sql, CancellationToken ct, MySqlTransaction? tx = null)
    {
        await using var cmd = new MySqlCommand(sql, conn, tx) { CommandTimeout = 0 };
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

public sealed class TableImportException(string message, Exception inner) : Exception(message, inner);

/// <summary>Picks a column type for a new table from sample values (as text).</summary>
public sealed class ColumnTypeGuess
{
    private bool _any, _int = true, _bigint = true, _decimal = true, _double = true, _date = true, _datetime = true;
    private int _maxLen, _intDigits, _scale;

    public bool HasNulls { get; private set; }

    /// <summary>An empty field that goes in as '' (not NULL): only a text column takes that.</summary>
    public void AddEmptyText()
    {
        _any = true;
        _int = _bigint = _decimal = _double = _date = _datetime = false;
    }

    public void Add(string? value)
    {
        if (value is null || value.Length == 0) { HasNulls = true; return; }
        _any = true;
        _maxLen = Math.Max(_maxLen, value.Length);
        var v = value.Trim();
        if (_int || _bigint)
        {
            var isLong = long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l) && !HasLeadingZero(v);
            if (!isLong) _int = _bigint = false;
            else if (l is < int.MinValue or > int.MaxValue) _int = false;
        }
        if (_decimal)
        {
            if (decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _) && !HasLeadingZero(v))
            {
                var unsigned = v.TrimStart('-', '+');
                var dot = unsigned.IndexOf('.');
                _intDigits = Math.Max(_intDigits, dot < 0 ? unsigned.Length : dot);
                _scale = Math.Max(_scale, dot < 0 ? 0 : unsigned.Length - dot - 1);
            }
            else _decimal = false;
        }
        if (_double && (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _) || HasLeadingZero(v))) _double = false;
        if (_date && !DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) _date = false;
        if (_datetime && !DateTime.TryParseExact(v, ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFF", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF", "yyyy-MM-dd"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) _datetime = false;
    }

    /// <summary>"007" is a code, not the number 7: keep it as text.</summary>
    private static bool HasLeadingZero(string v)
    {
        var s = v.TrimStart('-', '+');
        return s.Length > 1 && s[0] == '0' && s[1] != '.';
    }

    public string SqlType
    {
        get
        {
            if (!_any) return "varchar(255)";
            if (_int) return "int";
            if (_bigint) return "bigint";
            // room for bigger numbers than the sample's: at least 10 digits before the point
            if (_decimal && _intDigits + _scale <= 65 && _scale <= 30) return $"decimal({Math.Min(65, Math.Max(10, _intDigits) + _scale)},{_scale})";
            if (_double) return "double";
            if (_date) return "date";
            if (_datetime) return "datetime";
            if (_maxLen <= 255) return $"varchar({Math.Max(16, RoundUp(_maxLen))})";
            if (_maxLen <= 16000) return "text";
            return "mediumtext";
        }
    }

    private static int RoundUp(int n)
    {
        var p = 16;
        while (p < n) p *= 2;
        return Math.Min(p, 255);
    }
}
