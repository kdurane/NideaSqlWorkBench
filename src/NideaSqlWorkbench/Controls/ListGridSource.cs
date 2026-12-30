using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.Controls;

/// <summary>A read-only <see cref="DataGridView"/> source over rows that didn't come from a query (column details, counters).</summary>
public sealed class ListGridSource(IReadOnlyList<string> headers, IReadOnlyList<object?[]> rows) : IGridSource
{
    private object?[][] _view = [.. rows];

    public int RowCount => _view.Length;
    public int ColumnCount => headers.Count;
    public object RowKey(int row) => _view[row];
    public string ColumnHeader(int column) => headers[column];
    public string ColumnDetail(int column) => "";
    public bool IsRightAligned(int column) => rows.Count > 0 && rows.All(r => r[column] is null or long or int or double) && rows.Any(r => r[column] is not null);
    public object? GetValue(int row, int column) => _view[row][column];
    public string FormatValue(object? value) => value is long n ? n.ToString("N0") : ValueFormatter.Format(value);
    public GridRowState GetRowState(int row) => GridRowState.Normal;
    public bool IsCellModified(int row, int column) => false;
    public bool CanEdit => false;
    public bool TrySetValue(int row, int column, string? text) => false;

    public void Sort(int column, int direction)
    {
        var order = Comparer<object?>.Create((x, y) => x is null || y is null ? (x is null ? 0 : 1) - (y is null ? 0 : 1)
            : x is IComparable c && x.GetType() == y.GetType() ? c.CompareTo(y) : string.CompareOrdinal(FormatValue(x), FormatValue(y)));
        _view = direction == 0 ? [.. rows] : direction > 0 ? [.. rows.OrderBy(r => r[column], order)] : [.. rows.OrderByDescending(r => r[column], order)];
        Changed?.Invoke();
    }

    public event Action? Changed;
}
