namespace NideaSqlWorkbench.Controls;

public enum GridRowState : byte { Normal, Modified, Inserted, Deleted }

/// <summary>What a <see cref="DataGridView"/> shows: rows (already sorted/filtered by the source) of cells.</summary>
public interface IGridSource
{
    int RowCount { get; }
    int ColumnCount { get; }
    /// <summary>What identifies the record at a row, whatever its place: a sort or filter may move it while a cell is being edited.</summary>
    object RowKey(int row) => row;
    string ColumnHeader(int column);
    /// <summary>Shown under the name in the header tooltip (type, table).</summary>
    string ColumnDetail(int column);
    bool IsRightAligned(int column);
    object? GetValue(int row, int column);
    string FormatValue(object? value);
    GridRowState GetRowState(int row);
    bool IsCellModified(int row, int column);

    bool CanEdit { get; }
    /// <summary>Whether the cell's text is its whole value, so it can be edited in place (else in a window: <see cref="DataGridView.EditInWindow"/>).</summary>
    bool CanEditInCell(int row, int column) => true;
    /// <summary>Sets a cell from the text typed (or null for NULL). Returns false if the text isn't valid.</summary>
    bool TrySetValue(int row, int column, string? text);

    /// <summary>Sorts by a column: +1 ascending, -1 descending, 0 back to the original order.</summary>
    void Sort(int column, int direction);

    /// <summary>A width the user set for this column before (in an earlier result), or null to measure it.</summary>
    double? SavedColumnWidth(int column) => null;

    /// <summary>The user resized a column (drag or double-click fit).</summary>
    void ColumnWidthChanged(int column, double width) { }

    /// <summary>Raised when rows or cells change; the grid redraws.</summary>
    event Action? Changed;
}
