using System.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Controls;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>
/// One result tab under an SQL editor: the rows (sorted/filtered for display), edits when the result is editable,
/// and the toolbar actions (filter, add/delete row, apply, revert, export).
/// </summary>
public sealed partial class ResultSetViewModel : ObservableObject, IGridSource
{
    private readonly Func<ResultSetViewModel, Task> _apply;
    private EditRow[] _view;   // the rows as shown: sorted and filtered
    private int _rowCount;     // Data.Rows.Count when _view was made
    private int _sortColumn = -1;
    private int _sortDirection;

    public ResultSetViewModel(QueryResult result, int number, string? currentSchema, Func<ResultSetViewModel, Task> apply, bool keyPending = false)
    {
        Result = result;
        Number = number;
        _currentSchema = currentSchema;
        Data = new EditableResult(result, currentSchema, keyPending);
        _apply = apply;
        _view = [.. Data.Rows];
        _rowCount = _view.Length;
        Data.Changed += OnDataChanged;
    }

    /// <summary>
    /// The connection's id when column widths the user sets should be remembered (SQL editor results); null for the
    /// admin pages' grids.
    /// </summary>
    public string? WidthScope { get; init; }

    private readonly string? _currentSchema;

    private string? WidthKey(int column)
    {
        if (WidthScope is null || column >= Data.Columns.Count) return null;
        var c = Data.Columns[column];
        if (c.BaseTable.Length == 0 || c.BaseColumn.Length == 0) return null;   // computed: no real column to tie it to
        var schema = c.BaseSchema.Length > 0 ? c.BaseSchema : _currentSchema ?? "";
        return ColumnWidthStore.Key(WidthScope, schema, c.BaseTable, c.BaseColumn);
    }

    public double? SavedColumnWidth(int column) => WidthKey(column) is { } k ? ColumnWidthStore.Get(k) : null;

    public void ColumnWidthChanged(int column, double width)
    {
        if (WidthKey(column) is { } k) ColumnWidthStore.Set(k, width);
    }

    public QueryResult Result { get; }
    public EditableResult Data { get; }
    public int Number { get; }
    public string Title => $"Result {Number}";
    public string Sql => Result.Sql;

    [ObservableProperty]
    public partial string FilterText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasChanges { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    public string ReadOnlyReason => Data.ReadOnlyReason ?? "";
    public bool IsReadOnly => Data.ReadOnlyReason is not null;
    public string RowCountText => _view.Length == Data.Rows.Count ? $"{Data.Rows.Count} rows" : $"{_view.Length} of {Data.Rows.Count} rows";
    public string Timing => $"{ValueFormatter.FormatDuration(Result.Duration)} / {ValueFormatter.FormatDuration(Result.FetchDuration)}";

    public event Action? Changed;

    partial void OnFilterTextChanged(string value) => RebuildView();

    private void OnDataChanged()
    {
        KeepView();
        HasChanges = Data.HasChanges;
        // the table's key arrives after the result: editable (or not) from then
        OnPropertyChanged(nameof(ReadOnlyReason));
        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(CanEdit));
    }

    /// <summary>
    /// After an edit the rows stay where they are, even if the new value sorts elsewhere or no longer matches the
    /// filter: moving them would put another record under the cursor, and the next cell typed would change that one.
    /// Only rows that went or were added change the list. Sorting or filtering again puts everything in its place.
    /// </summary>
    private void KeepView()
    {
        if (Data.Rows.Count != _rowCount)
        {
            var present = Data.Rows.ToHashSet();
            var shown = _view.ToHashSet();
            _view = [.. _view.Where(present.Contains), .. Data.Rows.Where(r => r.Inserted && !shown.Contains(r))];
            _rowCount = Data.Rows.Count;
            OnPropertyChanged(nameof(RowCountText));
        }
        Changed?.Invoke();
    }

    private void RebuildView()
    {
        // rows added in the grid stay at the bottom, outside sorting and filtering, so they don't jump away while typed in
        var rows = Data.Rows.Where(r => !r.Inserted);
        var filter = FilterText.Trim();
        if (filter.Length > 0)
            rows = rows.Where(r => r.Current.Any(v => v is not null && ValueFormatter.Format(v).Contains(filter, StringComparison.OrdinalIgnoreCase)));
        if (_sortColumn >= 0 && _sortDirection != 0 && _sortColumn < Data.Columns.Count)
        {
            var c = _sortColumn;
            var cmp = new ValueComparer();
            rows = _sortDirection > 0
                ? rows.OrderBy(r => r.Current[c], cmp)
                : rows.OrderByDescending(r => r.Current[c], cmp);
        }
        _view = [.. rows, .. Data.Rows.Where(r => r.Inserted)];
        _rowCount = Data.Rows.Count;
        OnPropertyChanged(nameof(RowCountText));
        Changed?.Invoke();
    }

    public EditRow RowAt(int viewRow) => _view[viewRow];

    // ---------------------------------------------------------------- IGridSource

    public int RowCount => _view.Length;
    public object RowKey(int row) => RowAt(row);
    public int ColumnCount => Data.Columns.Count;
    public string ColumnHeader(int column) => Data.Columns[column].Name;

    public string ColumnDetail(int column)
    {
        var c = Data.Columns[column];
        return $"{c.TypeName}{(c.IsKey ? " · PK" : "")}{(c.BaseTable.Length > 0 ? $" · {c.BaseTable}" : "")}";
    }

    public bool IsRightAligned(int column) => Data.Columns[column].IsNumeric;
    public object? GetValue(int row, int column) => RowAt(row).Current[column];
    public string FormatValue(object? value) => ValueFormatter.Format(value);

    public GridRowState GetRowState(int row)
    {
        var r = RowAt(row);
        return r.Deleted ? GridRowState.Deleted : r.Inserted ? GridRowState.Inserted : r.IsModified ? GridRowState.Modified : GridRowState.Normal;
    }

    public bool IsCellModified(int row, int column) => RowAt(row).Modified[column];
    public bool CanEdit => Data.CanEdit;

    /// <summary>Not a blob shown as "BLOB 2 KiB": editing that text would save it in place of the content.</summary>
    public bool CanEditInCell(int row, int column) => GetValue(row, column) is not byte[] b || ValueFormatter.ShowsContent(b);

    public bool TrySetValue(int row, int column, string? text) => TrySetValue(RowAt(row), column, text);

    public bool TrySetValue(EditRow row, int column, string? text)
    {
        if (!Data.TrySetText(row, column, text, out var error))
        {
            Status = error ?? "";
            return false;
        }
        Status = "";
        return true;
    }

    public void Sort(int column, int direction)
    {
        _sortColumn = column;
        _sortDirection = direction;
        RebuildView();
    }

    // ---------------------------------------------------------------- actions

    [RelayCommand]
    private void AddRow()
    {
        if (!Data.CanEdit) return;
        FilterText = "";
        Data.AddRow();
    }

    /// <summary>Deletes the given (view) rows; the view passes the grid's selection.</summary>
    public void DeleteRows(IEnumerable<int> viewRows)
    {
        foreach (var r in viewRows.Select(RowAt).ToList()) Data.Delete(r);
    }

    [RelayCommand]
    private void Revert()
    {
        Status = "";
        Data.Revert();
    }

    [RelayCommand]
    private Task Apply() => _apply(this);

    private sealed class ValueComparer : IComparer<object?>
    {
        public int Compare(object? x, object? y)
        {
            if (x is null) return y is null ? 0 : -1;
            if (y is null) return 1;
            if (x.GetType() == y.GetType() && x is IComparable cx) return cx.CompareTo(y);
            if (IsNumber(x) && IsNumber(y)) return Convert.ToDecimal(x).CompareTo(Convert.ToDecimal(y));
            return Comparer.DefaultInvariant.Compare(ValueFormatter.Format(x), ValueFormatter.Format(y));
        }

        private static bool IsNumber(object o) => o is int or long or short or sbyte or byte or uint or ulong or ushort or decimal or double or float;
    }
}
