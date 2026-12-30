using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>One field of the record in the form.</summary>
public sealed partial class FormField(ResultSetViewModel result, EditRow row, int column, bool editable) : ObservableObject
{
    public int Column => column;
    public string Name => result.ColumnHeader(column);
    public string Detail => result.ColumnDetail(column);
    private object? Value => row.Current[column];

    /// <summary>A blob shown by its size isn't editable as text: that text would replace its content.</summary>
    public bool IsReadOnly => !editable || row.Deleted || row.KeyUnknown || (Value is byte[] b && !ValueFormatter.ShowsContent(b));

    public bool CanBeNull => !IsReadOnly && Value is not null;
    public string Placeholder => Value is null ? "NULL" : "";
    public bool IsLong => Value is string s && (s.Length > 80 || s.Contains('\n'));

    /// <summary>The value as text; setting it (on leaving the box) changes the cell as typing in the grid does.</summary>
    public string Text
    {
        get => Value is null ? "" : ValueFormatter.Format(Value);
        set
        {
            if (value is null || IsReadOnly || value == Text) return;   // a NULL left empty stays NULL
            result.TrySetValue(row, column, value, typed: true);
            Refresh();
        }
    }

    [RelayCommand]
    private void SetNull()
    {
        result.TrySetValue(row, column, null);
        Refresh();
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(CanBeNull));
    }
}

/// <summary>The form editor: one record of the result at a time, a line per column.</summary>
public sealed partial class ResultFormViewModel : ObservableObject, IDisposable
{
    private readonly ResultSetViewModel _result;
    private EditRow? _row;

    public ResultFormViewModel(ResultSetViewModel result, int row)
    {
        _result = result;
        result.Changed += OnChanged;
        MoveTo(row);
    }

    [ObservableProperty]
    public partial IReadOnlyList<FormField> Fields { get; set; } = [];

    /// <summary>The record's place in the grid as it's sorted and filtered now; -1 when there are none.</summary>
    [ObservableProperty]
    public partial int Row { get; set; } = -1;

    [ObservableProperty]
    public partial string Position { get; set; } = "";

    public void MoveTo(int row)
    {
        Row = _result.RowCount == 0 ? -1 : Math.Clamp(row, 0, _result.RowCount - 1);
        _row = Row < 0 ? null : _result.RowAt(Row);
        Show();
    }

    private void Show()
    {
        Position = _row is null ? "No rows" : $"{Row + 1} of {_result.RowCount}" + (_row.Deleted ? " (to be deleted)" : _row.Inserted ? " (new)" : _row.IsModified ? " (changed)" : "");
        Fields = _row is { } r ? [.. Enumerable.Range(0, _result.ColumnCount).Select(c => new FormField(_result, r, c, _result.CanEdit))] : [];
    }

    private void OnChanged()
    {
        // stay on the record, wherever it went; its own edits show through its fields
        var at = _row is null ? -1 : Enumerable.Range(0, _result.RowCount).FirstOrDefault(i => _result.RowAt(i) == _row, -1);
        if (at < 0) { MoveTo(Row); return; }
        var state = (_row!.Deleted, _result.CanEdit);
        Row = at;
        if (state != _state) Show();
        else Position = $"{Row + 1} of {_result.RowCount}" + (_row.Inserted ? " (new)" : _row.IsModified ? " (changed)" : "");
        _state = state;
    }

    private (bool, bool) _state;

    [RelayCommand]
    private void First() => MoveTo(0);

    [RelayCommand]
    private void Previous() => MoveTo(Row - 1);

    [RelayCommand]
    private void Next() => MoveTo(Row + 1);

    [RelayCommand]
    private void Last() => MoveTo(_result.RowCount - 1);

    public void Dispose() => _result.Changed -= OnChanged;
}
