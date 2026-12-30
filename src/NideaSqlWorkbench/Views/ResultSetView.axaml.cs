using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using AvaloniaEdit;
using NideaSqlWorkbench.Controls;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Text;
using NideaSqlWorkbench.Services;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

/// <summary>A result: its toolbar (view, filter, edit, export), the grid with its right-click menu, and the other views of the same rows.</summary>
public partial class ResultSetView : UserControl
{
    public static readonly StyledProperty<bool> ShowToolbarProperty = AvaloniaProperty.Register<ResultSetView, bool>(nameof(ShowToolbar), true);

    /// <summary>Rows the text views show: they hold it all as one text.</summary>
    private const int MaxTextRows = 5000;

    private ResultSetViewModel? _vm;
    private ResultViewMode _shown = ResultViewMode.Grid;

    public ResultSetView()
    {
        InitializeComponent();
        Grid.EditInWindow += () => OnViewValue(this, new RoutedEventArgs());
        Grid.KeyDown += (_, e) =>
        {
            if (Grid.IsEditing || e.Key != Key.V || !(e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))) return;
            OnPaste(this, new RoutedEventArgs());
            e.Handled = true;
        };
    }

    public bool ShowToolbar
    {
        get => GetValue(ShowToolbarProperty);
        set => SetValue(ShowToolbarProperty, value);
    }

    public DataGridView DataGrid => Grid;

    private ResultSetViewModel? Vm => DataContext as ResultSetViewModel;

    private static IDialogService Dialogs => (IDialogService)App.Services.GetService(typeof(IDialogService))!;

    // ---------------------------------------------------------------- the other views

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = Vm;
        if (_vm is not null) _vm.PropertyChanged += OnVmPropertyChanged;
        ShowView();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ResultSetViewModel.View)) ShowView();
        // the text views are made from the rows: a filter changes them
        else if (e.PropertyName == nameof(ResultSetViewModel.RowCountText) && _shown is ResultViewMode.Text or ResultViewMode.Vertical or ResultViewMode.Spatial) ShowView();
    }

    private void ShowView()
    {
        ((Other.Content as Control)?.DataContext as ResultFormViewModel)?.Dispose();
        _shown = _vm?.View.Mode ?? ResultViewMode.Grid;
        Grid.IsVisible = _shown == ResultViewMode.Grid;
        Other.IsVisible = !Grid.IsVisible;
        Other.Content = _vm is not { } vm ? null : _shown switch
        {
            ResultViewMode.Form => Form(vm),
            ResultViewMode.Text or ResultViewMode.Vertical => TextOf(vm, _shown == ResultViewMode.Vertical),
            ResultViewMode.Fields => List(FieldTypes(vm)),
            ResultViewMode.Stats => Stats(vm),
            ResultViewMode.Spatial => Spatial(vm),
            _ => null,
        };
    }

    private ResultFormView Form(ResultSetViewModel vm)
    {
        var form = new ResultFormViewModel(vm, Math.Max(0, Grid.CurrentRow));
        form.PropertyChanged += (_, e) =>
        {
            // back in the grid, the same record is current
            if (e.PropertyName == nameof(ResultFormViewModel.Row) && form.Row >= 0) Grid.SelectCell(form.Row, Math.Max(0, Grid.CurrentColumn));
        };
        return new ResultFormView { DataContext = form };
    }

    /// <summary>The rows as the mysql client prints them.</summary>
    public static string AsText(ResultSetViewModel vm, bool vertical)
    {
        var headers = Enumerable.Range(0, vm.ColumnCount).Select(vm.ColumnHeader).ToList();
        var rows = Enumerable.Range(0, Math.Min(vm.RowCount, MaxTextRows))
            .Select(r => Enumerable.Range(0, vm.ColumnCount).Select(c => vm.FormatValue(vm.GetValue(r, c))).ToArray());
        var text = vertical ? TabText.Vertical(headers, rows) : TabText.Table(headers, [.. Enumerable.Range(0, vm.ColumnCount).Select(vm.IsRightAligned)], rows);
        return text + (vm.RowCount > MaxTextRows ? $"… {vm.RowCount - MaxTextRows:N0} more rows (export the result to have them all)\n" : $"{vm.RowCount} rows\n");
    }

    private static TextEditor TextOf(ResultSetViewModel vm, bool vertical)
    {
        var text = new TextEditor
        {
            Text = AsText(vm, vertical), IsReadOnly = true, WordWrap = false, Padding = new Thickness(6, 4),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        text[!TextEditor.FontFamilyProperty] = text.GetResourceObservable("EditorFontFamily").ToBinding();
        text[!TextEditor.FontSizeProperty] = text.GetResourceObservable("GridFontSize").ToBinding();
        text[!TextEditor.ForegroundProperty] = text.GetResourceObservable("EditorForegroundBrush").ToBinding();
        text[!TextEditor.BackgroundProperty] = text.GetResourceObservable("EditorBackgroundBrush").ToBinding();
        var copy = new MenuItem { Header = "Copy", InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) };
        copy.Click += (_, _) => text.Copy();
        var all = new MenuItem { Header = "Select All", InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) };
        all.Click += (_, _) => text.SelectAll();
        text.ContextMenu = new ContextMenu { ItemsSource = new[] { copy, all } };
        return text;
    }

    private static DataGridView List(IGridSource source)
    {
        var grid = new DataGridView { Source = source };
        grid[!DataGridView.CellFontFamilyProperty] = grid.GetResourceObservable("GridFontFamily").ToBinding();
        grid[!DataGridView.CellFontSizeProperty] = grid.GetResourceObservable("GridFontSize").ToBinding();
        return grid;
    }

    public static ListGridSource FieldTypes(ResultSetViewModel vm) => new(
        ["#", "Field", "Schema", "Table", "Column", "Type", "Size", "Flags"],
        [.. vm.Data.Columns.Select((c, i) => new object?[]
        {
            i + 1, c.Name, c.BaseSchema, c.BaseTable, c.BaseColumn, c.TypeName, c.Size,
            string.Join(", ", new[] { c.IsKey ? "KEY" : "", c.IsUnique ? "UNIQUE" : "", c.AllowNull ? "" : "NOT NULL", c.IsAutoIncrement ? "AUTO_INCREMENT" : "", c.IsBinary ? "BINARY" : "" }.Where(f => f.Length > 0)),
        })]);

    private static DockPanel Stats(ResultSetViewModel vm)
    {
        var r = vm.Result;
        var notes = new List<string>
        {
            $"Server: {ValueFormatter.FormatDuration(r.Duration)}    Reading the rows: {ValueFormatter.FormatDuration(r.FetchDuration)}    Rows returned: {r.Rows.Count:N0}    Warnings: {r.WarningCount}",
        };
        long Stat(string name) => r.Stats.FirstOrDefault(s => s.Name == name).Value;
        if (r.Stats.Count == 0) notes.Add("Turn on Collect Query Stats (Query menu) and run the query again to see what the server did for it.");
        else
        {
            if (Stat("Select_scan") + Stat("Select_full_join") > 0) notes.Add("At least one table was read in full (no index used).");
            if (Stat("Created_tmp_disk_tables") > 0) notes.Add("A temporary table went to disk.");
            if (Stat("Sort_merge_passes") > 0) notes.Add("The sort didn't fit in memory (sort_buffer_size).");
        }
        var text = new SelectableTextBlock { Text = string.Join("\n", notes), Margin = new Thickness(10, 8), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        DockPanel.SetDock(text, Avalonia.Controls.Dock.Top);
        var panel = new DockPanel { Children = { text } };
        if (r.Stats.Count > 0) panel.Children.Add(List(new ListGridSource(["Counter", "Value"], [.. r.Stats.OrderBy(s => s.Name).Select(s => new object?[] { s.Name, s.Value })])));
        return panel;
    }

    private DockPanel Spatial(ResultSetViewModel vm)
    {
        var map = new GeometryMap();
        map[!GeometryMap.ShapeBrushProperty] = map.GetResourceObservable("AppAccentBrush").ToBinding();
        map[!GeometryMap.SelectedBrushProperty] = map.GetResourceObservable("AppWarningBrush").ToBinding();
        map[!GeometryMap.TextBrushProperty] = map.GetResourceObservable("AppMutedForegroundBrush").ToBinding();
        map.RowPicked += row => Grid.SelectCell(row, Math.Max(0, Grid.CurrentColumn));
        var column = new ComboBox { Classes = { "compact" }, ItemsSource = vm.GeometryColumns.Select(vm.ColumnHeader).ToList(), SelectedIndex = 0 };
        var note = new TextBlock { Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
        // a record is named by the first column that isn't a shape
        var name = Enumerable.Range(0, vm.ColumnCount).FirstOrDefault(c => !vm.GeometryColumns.Contains(c), -1);
        void Load()
        {
            var c = vm.GeometryColumns[Math.Max(0, column.SelectedIndex)];
            var shapes = new List<(int, string, Geometry)>();
            for (var r = 0; r < vm.RowCount; r++)
                if (vm.GetValue(r, c) is byte[] b && Geometry.Parse(b) is { } g)
                    shapes.Add((r, $"Row {r + 1}" + (name >= 0 ? $": {vm.FormatValue(vm.GetValue(r, name))}" : "") + $" ({g.Kind})", g));
            note.Text = $"{shapes.Count} of {vm.RowCount} rows drawn, in the values' own units. Drag to move, wheel to zoom, double-click to fit.";
            map.Show(shapes);
        }
        column.SelectionChanged += (_, _) => Load();
        Load();
        var bar = new Border
        {
            Classes = { "toolbar" },
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new TextBlock { Text = "Column:", VerticalAlignment = VerticalAlignment.Center }, column, note } },
        };
        DockPanel.SetDock(bar, Avalonia.Controls.Dock.Top);
        return new DockPanel { Children = { bar, map } };
    }

    // ---------------------------------------------------------------- the grid's menu

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        var edit = Vm?.CanEdit == true;
        foreach (var item in new[] { PasteItem, PasteRowsItem, DuplicateItem, LoadItem, NullItem }) item.IsVisible = edit;
        var rows = edit ? Grid.SelectedRows.Select(r => Vm!.RowAt(r).Deleted).ToList() : [];
        DeleteItem.IsVisible = edit && (rows.Count == 0 || rows.Contains(false));
        UndeleteItem.IsVisible = rows.Contains(true);
    }

    private void OnDeleteRows(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        // the form shows one record: that's the one to delete
        if (_shown == ResultViewMode.Form && (Other.Content as Control)?.DataContext is ResultFormViewModel { Row: >= 0 } form) vm.DeleteRows([form.Row]);
        else vm.DeleteRows(Grid.SelectedRows);
    }

    private void OnUndeleteRows(object? sender, RoutedEventArgs e) => Vm?.UndeleteRows(Grid.SelectedRows);

    private async void OnCopy(object? sender, RoutedEventArgs e) => await Grid.CopyAsync();
    private async void OnCopyWithHeaders(object? sender, RoutedEventArgs e) => await Grid.CopyAsync(withHeaders: true);
    private void OnSetNull(object? sender, RoutedEventArgs e) => Grid.SetCurrentNull();
    private void OnDuplicateRows(object? sender, RoutedEventArgs e) => Vm?.DuplicateRows(Grid.SelectedRows);

    private async void OnCopyField(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && Grid.CurrentRow >= 0 && Grid.CurrentColumn >= 0)
            await App.CopyToClipboardAsync(ValueFormatter.FormatFull(vm.GetValue(Grid.CurrentRow, Grid.CurrentColumn)));
    }

    private async void OnCopyAs(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not MenuItem { Tag: string tag }) return;
        if (RowCopier.Copy(vm, Grid.Selection, Enum.Parse<CopyFormat>(tag), out var why) is { } text) await App.CopyToClipboardAsync(text);
        else await Dialogs.ShowInfoAsync("Copy", why ?? "");
    }

    private async void OnPaste(object? sender, RoutedEventArgs e) => await PasteAsync(asNewRows: false);
    private async void OnPasteRows(object? sender, RoutedEventArgs e) => await PasteAsync(asNewRows: true);

    private async Task PasteAsync(bool asNewRows)
    {
        if (Vm is not { CanEdit: true } vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        if (await clipboard.TryGetTextAsync() is not { Length: > 0 } text) return;
        var (row, column, _, _) = Grid.Selection;
        vm.Paste(text, Math.Max(0, row), Math.Max(0, column), asNewRows || row < 0);
    }

    // ---------------------------------------------------------------- values in full

    private (EditRow Row, int Column)? CurrentCell() =>
        Vm is { } vm && Grid.CurrentRow is >= 0 and var r && Grid.CurrentColumn is >= 0 and var c ? (vm.RowAt(r), c) : null;

    private async void OnViewValue(object? sender, RoutedEventArgs e)
    {
        // the record, not its place: a filter may move it while the window is open
        if (Vm is not { } vm || CurrentCell() is not var (row, col)) return;
        var column = vm.Data.Columns[col];
        var w = new ValueViewerWindow(column.Name, row.Current[col], vm.CanEdit && !row.Deleted, column.ClrType == typeof(byte[]));
        if (TopLevel.GetTopLevel(this) is not Window owner || !await w.ShowDialog<bool>(owner) || !vm.CanEdit || !w.Changed) return;
        if (w.Bytes is { } bytes) vm.Data.SetValue(row, col, bytes);
        else vm.TrySetValue(row, col, w.IsNull ? null : w.Text);
    }

    private async void OnSaveValue(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || CurrentCell() is not var (row, col)) return;
        if (row.Current[col] is not { } value) { await Dialogs.ShowInfoAsync("Save Value", "The value is NULL."); return; }
        await SaveValueAsync(value, vm.ColumnHeader(col));
    }

    public static async Task SaveValueAsync(object value, string name)
    {
        var bytes = value as byte[] ?? System.Text.Encoding.UTF8.GetBytes(ValueFormatter.FormatFull(value));
        var path = await Dialogs.PickSaveFileAsync("Save Value", name + (value is byte[] ? ImageKind(bytes) ?? ".bin" : ".txt"), ("All files", ["*"]));
        if (path is null) return;
        try { await File.WriteAllBytesAsync(path, bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Dialogs.ShowErrorAsync("Save Value", ex.Message); }
    }

    /// <summary>The extension of the picture these bytes are, or null.</summary>
    public static string? ImageKind(byte[] b) => b switch
    {
        [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => ".png",
        [0xFF, 0xD8, 0xFF, ..] => ".jpg",
        [(byte)'G', (byte)'I', (byte)'F', (byte)'8', ..] => ".gif",
        [(byte)'B', (byte)'M', _, _, _, _, 0, 0, ..] => ".bmp",
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => ".webp",
        _ => null,
    };

    private async void OnLoadValue(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { CanEdit: true } vm || CurrentCell() is not var (row, col)) return;
        if (await LoadValueAsync(vm.Data.Columns[col].ClrType == typeof(byte[])) is not { } value || !vm.CanEdit) return;
        if (value is byte[] b) vm.Data.SetValue(row, col, b);
        else vm.TrySetValue(row, col, (string)value);
    }

    /// <summary>A file's contents for a cell: its bytes for a binary column, else its text. Null: cancelled, or can't be used.</summary>
    public static async Task<object?> LoadValueAsync(bool binary)
    {
        var path = await Dialogs.PickOpenFileAsync("Load Value", ("All files", ["*"]));
        if (path is null) return null;
        try
        {
            if (new FileInfo(path).Length > 256L * 1024 * 1024)
            {
                await Dialogs.ShowErrorAsync("Load Value", "The file is bigger than 256 MiB.");
                return null;
            }
            if (binary) return await File.ReadAllBytesAsync(path);
            return (await ScriptFiles.OpenAsync(Dialogs, path, "Load Value"))?.Text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowErrorAsync("Load Value", ex.Message);
            return null;
        }
    }

    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var name = vm.Data.Table ?? "result";
        var path = await Dialogs.PickSaveFileAsync("Export result", name + ".csv", ResultExporter.Filters);
        if (path is null) return;
        try
        {
            await Task.Run(() => ResultExporter.Export(vm, path));
        }
        catch (Exception ex)
        {
            await Dialogs.ShowErrorAsync("Export", ex.Message);
        }
    }
}
