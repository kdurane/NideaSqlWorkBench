using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Db;

/// <summary>One row of an editable result: its values as read, as edited now, and what happened to it.</summary>
public sealed class EditRow
{
    public EditRow(object?[] original, bool inserted)
    {
        Original = inserted ? null : original;
        Current = (object?[])original.Clone();
        Modified = new bool[original.Length];
        Inserted = inserted;
    }

    public object?[]? Original { get; internal set; }
    public object?[] Current { get; }
    public bool[] Modified { get; internal set; }
    public bool Inserted { get; internal set; }
    public bool Deleted { get; internal set; }
    public bool IsModified => !Inserted && !Deleted && Modified.Any(m => m);
    public bool IsChanged => Inserted || Deleted || IsModified;
}

/// <summary>
/// A result set the user can edit, when it comes from one table whose primary key is in the result (as Workbench
/// requires). Keeps edits, new rows and deleted rows, and turns them into UPDATE / INSERT / DELETE statements that
/// find each row by its key's values as read.
/// </summary>
public sealed class EditableResult
{
    public EditableResult(QueryResult result, string? currentSchema)
    {
        Result = result;
        Columns = result.Columns;
        Rows = result.Rows.Select(r => new EditRow(r, false)).ToList();
        var table = result.SingleTable;
        if (table is null)
        {
            ReadOnlyReason = result.HasResultSet ? "Read only: the result isn't from a single table." : "No result set.";
            return;
        }
        Table = table;
        Schema = Columns[0].BaseSchema.Length > 0 ? Columns[0].BaseSchema : currentSchema ?? "";
        KeyColumns = Enumerable.Range(0, Columns.Count).Where(i => Columns[i].IsKey).ToArray();
        if (KeyColumns.Length == 0)
            ReadOnlyReason = $"Read only: no primary key of {Table} in the result.";
    }

    public QueryResult Result { get; }
    public IReadOnlyList<ResultColumn> Columns { get; }
    public List<EditRow> Rows { get; }
    public string? Table { get; }
    public string Schema { get; } = "";
    public int[] KeyColumns { get; } = [];
    public string? ReadOnlyReason { get; }
    public bool CanEdit => ReadOnlyReason is null;
    public bool HasChanges => Rows.Any(r => r.IsChanged);

    public event Action? Changed;

    public void SetValue(EditRow row, int column, object? value)
    {
        if (!CanEdit || row.Deleted) return;
        row.Current[column] = value;
        row.Modified[column] = row.Inserted || !Equals(Normalize(row.Original![column]), Normalize(value));
        Changed?.Invoke();
    }

    private static object? Normalize(object? v) => v switch
    {
        null => null,
        byte[] b => Convert.ToHexString(b),
        _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture),
    };

    public EditRow AddRow()
    {
        var row = new EditRow(new object?[Columns.Count], inserted: true);
        Rows.Add(row);
        Changed?.Invoke();
        return row;
    }

    public void Delete(EditRow row)
    {
        if (!CanEdit) return;
        if (row.Inserted) Rows.Remove(row);
        else row.Deleted = true;
        Changed?.Invoke();
    }

    public void Revert()
    {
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

    /// <summary>The statements that would save the changes, in order: deletes, updates, inserts.</summary>
    public List<string> GenerateStatements()
    {
        var list = new List<string>();
        if (!CanEdit) return list;
        var table = SqlQuote.Qualified(Schema, Table!);
        foreach (var r in Rows.Where(r => r.Deleted && !r.Inserted))
            list.Add($"DELETE FROM {table} WHERE {KeyCondition(r)} LIMIT 1");
        foreach (var r in Rows.Where(r => r.IsModified))
        {
            var sets = Enumerable.Range(0, Columns.Count).Where(c => r.Modified[c])
                .Select(c => $"{SqlQuote.Identifier(Columns[c].BaseColumn.Length > 0 ? Columns[c].BaseColumn : Columns[c].Name)} = {SqlQuote.Literal(r.Current[c])}");
            list.Add($"UPDATE {table} SET {string.Join(", ", sets)} WHERE {KeyCondition(r)} LIMIT 1");
        }
        foreach (var r in Rows.Where(r => r.Inserted && !r.Deleted))
        {
            var cols = Enumerable.Range(0, Columns.Count).Where(c => r.Modified[c]).ToList();
            if (cols.Count == 0)
                list.Add($"INSERT INTO {table} () VALUES ()");
            else
                list.Add($"INSERT INTO {table} ({string.Join(", ", cols.Select(c => SqlQuote.Identifier(ColumnName(c))))}) " +
                         $"VALUES ({string.Join(", ", cols.Select(c => SqlQuote.Literal(r.Current[c])))})");
        }
        return list;
    }

    private string ColumnName(int c) => Columns[c].BaseColumn.Length > 0 ? Columns[c].BaseColumn : Columns[c].Name;

    private string KeyCondition(EditRow r) =>
        string.Join(" AND ", KeyColumns.Select(c => r.Original![c] is null
            ? $"{SqlQuote.Identifier(ColumnName(c))} IS NULL"
            : $"{SqlQuote.Identifier(ColumnName(c))} = {SqlQuote.Literal(r.Original[c])}"));

    /// <summary>After the statements ran: the edits become the values as read.</summary>
    public void AcceptChanges(IReadOnlyList<long> insertIds)
    {
        Rows.RemoveAll(r => r.Deleted);
        var i = 0;
        foreach (var r in Rows)
        {
            if (r.Inserted)
            {
                // fill an auto-increment key the server assigned
                var auto = Enumerable.Range(0, Columns.Count).FirstOrDefault(c => Columns[c].IsAutoIncrement, -1);
                if (auto >= 0 && r.Current[auto] is null && i < insertIds.Count && insertIds[i] > 0)
                    r.Current[auto] = insertIds[i];
                i++;
                r.Inserted = false;
            }
            r.Original = (object?[])r.Current.Clone();
            Array.Clear(r.Modified);
        }
        Changed?.Invoke();
    }
}
