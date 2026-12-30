using System.Globalization;
using MySqlConnector;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Db;

/// <summary>One row of an editable result: its values as read, as edited now, and what happened to it.</summary>
public sealed class EditRow(object?[] original, bool inserted)
{
    public object?[]? Original { get; internal set; } = inserted ? null : original;
    public object?[] Current { get; } = (object?[])original.Clone();
    public bool[] Modified { get; internal set; } = new bool[original.Length];
    public bool Inserted { get; internal set; } = inserted;
    public bool Deleted { get; internal set; }
    /// <summary>Its key was saved as an expression (\func UUID()), so which row it is on the server isn't known until the query is run again.</summary>
    public bool KeyUnknown { get; internal set; }
    public bool IsModified => !Inserted && !Deleted && Modified.Any(m => m);
    public bool IsChanged => Inserted || Deleted || IsModified;
}

/// <summary>
/// A result set the user can edit, when it comes from one table whose whole primary key (or unique NOT NULL key) is in
/// the result, as Workbench requires. Keeps edits, new rows and deleted rows, and turns them into UPDATE / INSERT /
/// DELETE statements that find each row by its key's values as read.
/// </summary>
public sealed class EditableResult
{
    private readonly int[] _first;   // per column: the first result column showing the same table column

    /// <param name="keyPending">
    /// The table's key is being looked up (<see cref="SetTableKey"/> follows): read only until then, rather than trusting
    /// the column flags, which mark every part of a composite key.
    /// </param>
    public EditableResult(QueryResult result, string? currentSchema, bool keyPending = false)
    {
        Result = result;
        Columns = result.Columns;
        Rows = [.. result.Rows.Select(r => new EditRow(r, false))];
        _first = [.. Enumerable.Range(0, Columns.Count).Select(c => Enumerable.Range(0, c + 1).First(o => string.Equals(ColumnName(o), ColumnName(c), StringComparison.OrdinalIgnoreCase)))];
        Table = result.SingleTable;
        if (Table is not null)
            Schema = Columns[0].BaseSchema.Length > 0 ? Columns[0].BaseSchema : currentSchema ?? "";
        if (keyPending && Table is not null && result.TableKey is null && Columns.Any(c => c.IsKey))
            ReadOnlyReason = "Read only: checking the table's key…";
        else
            Evaluate();
    }

    /// <summary>Whether this result needs its table's key looked up before it can be edited.</summary>
    public static bool NeedsTableKey(QueryResult result) => result.SingleTable is not null && result.Columns.Any(c => c.IsKey);

    /// <summary>The table's key, looked up after the result arrived.</summary>
    public void SetTableKey(IReadOnlyList<string> key)
    {
        Result.TableKey = key;
        Evaluate();
        Changed?.Invoke();
    }

    /// <summary>The key couldn't be looked up: stays read only.</summary>
    public void SetTableKeyFailed(string message)
    {
        ReadOnlyReason = "Read only: couldn't read the table's key (" + message + ").";
        Changed?.Invoke();
    }

    private void Evaluate()
    {
        KeyColumns = [];
        ReadOnlyReason = null;
        if (Table is null)
        {
            ReadOnlyReason = Result.HasResultSet ? "Read only: the result isn't from a single table." : "No result set.";
            return;
        }
        if (Result.TableKey is { } key)
        {
            // the table's real key: every one of its columns must be in the result, or a WHERE on part of it could hit another row
            if (key.Count == 0)
            {
                ReadOnlyReason = $"Read only: {Table} has no primary key (or unique NOT NULL key), or is a view.";
                return;
            }
            var found = key.Select(k => Enumerable.Range(0, Columns.Count)
                .FirstOrDefault(c => string.Equals(ColumnName(c), k, StringComparison.OrdinalIgnoreCase), -1)).ToArray();
            var missing = key.Where((_, i) => found[i] < 0).ToList();
            if (missing.Count > 0)
            {
                ReadOnlyReason = $"Read only: key column{(missing.Count > 1 ? "s" : "")} {string.Join(", ", missing)} of {Table} not in the result.";
                return;
            }
            KeyColumns = found;
        }
        else
        {
            KeyColumns = [.. Enumerable.Range(0, Columns.Count).Where(i => Columns[i].IsKey && _first[i] == i)];
            if (KeyColumns.Length == 0)
                ReadOnlyReason = $"Read only: no primary key of {Table} in the result.";
        }
    }

    public QueryResult Result { get; }
    public IReadOnlyList<ResultColumn> Columns { get; }
    public List<EditRow> Rows { get; }
    public string? Table { get; }
    public string Schema { get; } = "";
    public int[] KeyColumns { get; private set; } = [];
    public string? ReadOnlyReason { get; private set; }
    public bool CanEdit => ReadOnlyReason is null && !IsSaving;

    /// <summary>The changes are being saved: no more edits until that's done (they'd be marked saved without being sent).</summary>
    public bool IsSaving
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Changed?.Invoke();
        }
    }

    public bool HasChanges => Rows.Any(r => r.IsChanged);

    public event Action? Changed;

    private const string KeyUnknownError = "This row's key was made by the server when it was saved: run the query again to edit it.";

    /// <summary>Sets a cell from the text typed (null = NULL), turned into the column's type. False (with why) if it doesn't fit.</summary>
    /// <param name="expressions">"\func NOW()" is an SQL expression (typed by the user; not in pasted or loaded text). "\\func " is that text itself.</param>
    public bool TrySetText(EditRow row, int column, string? text, out string? error, bool expressions = false)
    {
        error = null;
        if (row.KeyUnknown)
        {
            error = KeyUnknownError;
            return false;
        }
        if (expressions && text is not null)
        {
            if (SqlExpression.TryParse(text, out var expression, out error))
            {
                SetValue(row, column, expression);
                return true;
            }
            if (error is not null) return false;
            if (text.StartsWith('\\' + SqlExpression.Prefix, StringComparison.OrdinalIgnoreCase)) text = text[1..];
        }
        if (text is null)
        {
            SetValue(row, column, null);
            return true;
        }
        if (!TryParse(Columns[column], text, out var value, out error)) return false;
        SetValue(row, column, value);
        return true;
    }

    public void SetValue(EditRow row, int column, object? value)
    {
        if (!CanEdit || row.Deleted || row.KeyUnknown) return;
        // the same table column shown twice (SELECT id, name, name ...) changes together
        for (var c = 0; c < Columns.Count; c++)
        {
            if (_first[c] != _first[column]) continue;
            row.Current[c] = value;
            row.Modified[c] = row.Inserted || !Equals(Normalize(row.Original![c]), Normalize(value));
        }
        Changed?.Invoke();
    }

    /// <summary>Typed text as a value of the column's type, so it's sent as the right kind of literal (BIT and numbers unquoted, binary as hex).</summary>
    public static bool TryParse(ResultColumn column, string text, out object? value, out string? error)
    {
        value = text;
        error = null;
        var t = column.ClrType;
        var s = text.Trim();
        var inv = CultureInfo.InvariantCulture;
        if (t == typeof(byte[]))
        {
            // 0x... as shown in the grid is hex; anything else is the text's bytes
            if (s.Length > 2 && s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && s.Length % 2 == 0 && s.Skip(2).All(char.IsAsciiHexDigit))
                value = Convert.FromHexString(s.AsSpan(2));
            else
                value = System.Text.Encoding.UTF8.GetBytes(text);
            return true;
        }
        if (t == typeof(bool))
        {
            if (s is "1" or "0" || bool.TryParse(s, out _)) { value = s == "1" || (s != "0" && bool.Parse(s)); return true; }
            error = $"{column.Name}: enter 1 or 0.";
            return false;
        }
        if (column.TypeName == "BIT" && s.Length > 3 && s.StartsWith("b'", StringComparison.OrdinalIgnoreCase) && s.EndsWith('\''))
        {
            try { value = Convert.ToUInt64(s[2..^1], 2); return true; }
            catch (Exception e) when (e is FormatException or OverflowException) { error = $"{column.Name}: not a bit value."; return false; }
        }
        if (column.IsNumeric)
        {
            try
            {
                if (t == typeof(decimal))
                {
                    var d = decimal.Parse(s, NumberStyles.Float, inv);
                    // more digits than .NET's decimal keeps (DECIMAL goes to 65): the text, which the server stores exactly
                    value = s.Count(char.IsAsciiDigit) > 28 && !s.Contains('e', StringComparison.OrdinalIgnoreCase) ? s : d;
                }
                else if (t == typeof(double)) value = double.Parse(s, NumberStyles.Float, inv);
                else if (t == typeof(float)) value = float.Parse(s, NumberStyles.Float, inv);
                else if (t == typeof(ulong) || t == typeof(uint) || t == typeof(ushort) || t == typeof(byte))
                    value = Convert.ChangeType(ulong.Parse(s, NumberStyles.Integer, inv), t, inv);
                else
                    value = Convert.ChangeType(long.Parse(s, NumberStyles.Integer, inv), t, inv);
                return true;
            }
            catch (FormatException) { error = $"{column.Name}: not a number{(t == typeof(decimal) || t == typeof(double) || t == typeof(float) ? "" : " (whole number)")}."; }
            catch (OverflowException) { error = $"{column.Name}: out of range for {column.TypeName}."; }
            return false;
        }
        return true;   // dates, times, text, enums, JSON: the server reads the text
    }

    /// <summary>A value as compared for "changed": the literal it would be sent as, without quotes.</summary>
    private static string? Normalize(object? v)
    {
        if (v is null or string) return (string?)v;   // text as it is: its own quotes count
        if (v is SqlExpression e) return "\0" + e.Text;   // never the same as that text
        var s = SqlQuote.Literal(v);
        return s.Length >= 2 && s[0] == '\'' ? s[1..^1] : s;
    }

    public EditRow AddRow()
    {
        var row = new EditRow(new object?[Columns.Count], inserted: true);
        if (!CanEdit) return row;
        Rows.Add(row);
        Changed?.Invoke();
        return row;
    }

    public void Delete(EditRow row)
    {
        if (!CanEdit || row.KeyUnknown) return;
        if (row.Inserted) Rows.Remove(row);
        else row.Deleted = true;
        Changed?.Invoke();
    }

    /// <summary>Keeps a row that was marked for deletion after all, with the edits it had before.</summary>
    public void Undelete(EditRow row)
    {
        if (!CanEdit || !row.Deleted) return;
        row.Deleted = false;
        Changed?.Invoke();
    }

    public void Revert()
    {
        if (IsSaving) return;
        Rows.RemoveAll(r => r.Inserted);
        foreach (var r in Rows)
        {
            r.Deleted = false;
            if (r.Original is null) continue;
            Array.Copy(r.Original, r.Current, r.Current.Length);
            Array.Clear(r.Modified);
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// One statement that saves a change. <paramref name="RowExistsSql"/> (UPDATE, DELETE) finds the row it's for: if
    /// the statement affected no row, that tells "already had these values" from "the row is gone".
    /// </summary>
    public sealed record Change(string Sql, bool IsInsert, string? RowExistsSql);

    /// <summary>The statements that would save the changes, in order: deletes, updates, inserts.</summary>
    public List<Change> GenerateChanges()
    {
        var list = new List<Change>();
        if (!CanEdit) return list;
        var table = SqlQuote.Qualified(Schema, Table!);
        foreach (var r in Rows.Where(r => r.Deleted && !r.Inserted))
            list.Add(new($"DELETE FROM {table} WHERE {KeyCondition(r.Original!)} LIMIT 1", false, $"SELECT 1 FROM {table} WHERE {KeyCondition(r.Original!)}"));
        foreach (var r in Rows.Where(r => r.IsModified))
        {
            var sets = Enumerable.Range(0, Columns.Count).Where(c => r.Modified[c] && _first[c] == c)
                .Select(c => $"{SqlQuote.Identifier(ColumnName(c))} = {SqlQuote.Literal(r.Current[c])}");
            list.Add(new($"UPDATE {table} SET {string.Join(", ", sets)} WHERE {KeyCondition(r.Original!)} LIMIT 1", false, $"SELECT 1 FROM {table} WHERE {KeyCondition(r.Original!)}"));
        }
        foreach (var r in Rows.Where(r => r.Inserted && !r.Deleted))
        {
            var cols = Enumerable.Range(0, Columns.Count).Where(c => r.Modified[c] && _first[c] == c).ToList();
            list.Add(new(cols.Count == 0
                ? $"INSERT INTO {table} () VALUES ()"
                : $"INSERT INTO {table} ({string.Join(", ", cols.Select(c => SqlQuote.Identifier(ColumnName(c))))}) " +
                  $"VALUES ({string.Join(", ", cols.Select(c => SqlQuote.Literal(r.Current[c])))})", true, null));
        }
        return list;
    }

    /// <summary>The statements' SQL (see <see cref="GenerateChanges"/>).</summary>
    public List<string> GenerateStatements() => [.. GenerateChanges().Select(c => c.Sql)];

    private string ColumnName(int c) => Columns[c].BaseColumn.Length > 0 ? Columns[c].BaseColumn : Columns[c].Name;

    private string KeyCondition(object?[] values) =>
        string.Join(" AND ", KeyColumns.Select(c => values[c] is null
            ? $"{SqlQuote.Identifier(ColumnName(c))} IS NULL"
            : $"{SqlQuote.Identifier(ColumnName(c))} = {SqlQuote.Literal(values[c])}"));

    /// <summary>After the statements ran: the edits become the values as read.</summary>
    public void AcceptChanges(IReadOnlyList<long> insertIds)
    {
        Rows.RemoveAll(r => r.Deleted);
        var auto = Enumerable.Range(0, Columns.Count).FirstOrDefault(c => Columns[c].IsAutoIncrement, -1);
        var i = 0;
        foreach (var r in Rows)
        {
            if (r.Inserted)
            {
                // fill an auto-increment key the server assigned
                if (auto >= 0 && r.Current[auto] is null && i < insertIds.Count && insertIds[i] > 0)
                    r.Current[auto] = Convert.ChangeType(insertIds[i], Columns[auto].ClrType, CultureInfo.InvariantCulture);
                i++;
                r.Inserted = false;
            }
            r.Original = (object?[])r.Current.Clone();
            Array.Clear(r.Modified);
            // the same expression in a WHERE would give another value, and could find another row
            r.KeyUnknown = KeyColumns.Any(k => r.Current[k] is SqlExpression);
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Reads saved rows back, so they show what the server stored (defaults, ON UPDATE timestamps, rounding, the
    /// text typed into a date turned into a date). Rows whose key isn't known yet are left as they are.
    /// </summary>
    public async Task RefreshRowsAsync(MySqlConnection connection, IEnumerable<EditRow> rows, CancellationToken ct = default)
    {
        if (ReadOnlyReason is not null) return;
        var select = $"SELECT {string.Join(", ", Enumerable.Range(0, Columns.Count).Select(c => SqlQuote.Identifier(ColumnName(c))))} " +
                     $"FROM {SqlQuote.Qualified(Schema, Table!)} WHERE ";
        var changed = false;
        foreach (var r in rows)
        {
            if (r.Inserted || r.Deleted || r.IsModified || r.KeyUnknown || !Rows.Contains(r) || KeyColumns.Any(k => r.Current[k] is null)) continue;
            await using var cmd = new MySqlCommand(select + KeyCondition(r.Current) + " LIMIT 1", connection);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) continue;
            for (var c = 0; c < Columns.Count; c++) r.Current[c] = DbSession.ReadValue(reader, c);
            r.Original = (object?[])r.Current.Clone();
            changed = true;
        }
        if (changed) Changed?.Invoke();
    }
}
