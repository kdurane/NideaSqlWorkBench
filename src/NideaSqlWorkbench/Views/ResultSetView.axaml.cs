using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

/// <summary>A result grid with its toolbar (filter, edit, export) and right-click menu.</summary>
public partial class ResultSetView : UserControl
{
    public static readonly StyledProperty<bool> ShowToolbarProperty = AvaloniaProperty.Register<ResultSetView, bool>(nameof(ShowToolbar), true);

    public ResultSetView()
    {
        InitializeComponent();
        Grid.EditInWindow += () => OnViewValue(this, new RoutedEventArgs());
    }

    public bool ShowToolbar
    {
        get => GetValue(ShowToolbarProperty);
        set => SetValue(ShowToolbarProperty, value);
    }

    public Controls.DataGridView DataGrid => Grid;

    private ResultSetViewModel? Vm => DataContext as ResultSetViewModel;

    private void OnDeleteRows(object? sender, RoutedEventArgs e) => Vm?.DeleteRows(Grid.SelectedRows);
    private async void OnCopy(object? sender, RoutedEventArgs e) => await Grid.CopyAsync();
    private async void OnCopyWithHeaders(object? sender, RoutedEventArgs e) => await Grid.CopyAsync(withHeaders: true);
    private void OnSetNull(object? sender, RoutedEventArgs e) => Grid.SetCurrentNull();

    private async void OnCopyField(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && Grid.CurrentRow >= 0 && Grid.CurrentColumn >= 0)
            await App.CopyToClipboardAsync(ValueFormatter.FormatFull(vm.GetValue(Grid.CurrentRow, Grid.CurrentColumn)));
    }

    private async void OnCopyInsert(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var table = vm.Data.Table ?? "table";
        // the table's own column names (a result may show aliases)
        var cols = string.Join(", ", Enumerable.Range(0, vm.ColumnCount).Select(c =>
            SqlQuote.Identifier(vm.Data.Columns[c].BaseColumn is { Length: > 0 } b ? b : vm.ColumnHeader(c))));
        var rows = Grid.SelectedRows.Select(r => "(" + string.Join(", ", Enumerable.Range(0, vm.ColumnCount).Select(c => SqlQuote.Literal(vm.GetValue(r, c)))) + ")");
        await App.CopyToClipboardAsync($"INSERT INTO {SqlQuote.Identifier(table)} ({cols}) VALUES\n{string.Join(",\n", rows)};");
    }

    private async void OnViewValue(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || Grid.CurrentRow < 0 || Grid.CurrentColumn < 0) return;
        var row = vm.RowAt(Grid.CurrentRow);   // the record, not its place: a filter may move it while the window is open
        var col = Grid.CurrentColumn;
        var w = new ValueViewerWindow(vm.ColumnHeader(col), row.Current[col], vm.CanEdit);
        if (TopLevel.GetTopLevel(this) is Window owner && await w.ShowDialog<bool>(owner) && vm.CanEdit)
            vm.TrySetValue(row, col, w.IsNull ? null : w.Text);
    }

    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var dialogs = (IDialogService)App.Services.GetService(typeof(IDialogService))!;
        var name = vm.Data.Table ?? "result";
        var path = await dialogs.PickSaveFileAsync("Export result", name + ".csv", ResultExporter.Filters);
        if (path is null) return;
        try
        {
            await Task.Run(() => ResultExporter.Export(vm, path));
        }
        catch (Exception ex)
        {
            await dialogs.ShowErrorAsync("Export", ex.Message);
        }
    }
}
