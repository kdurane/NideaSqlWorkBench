using Avalonia.Controls;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class VariablesView : UserControl
{
    public VariablesView()
    {
        InitializeComponent();
        SystemGrid.DataGrid.CurrentCellChanged += () =>
        {
            if (DataContext is VariablesViewModel vm && SystemGrid.DataContext is ResultSetViewModel r && SystemGrid.DataGrid.CurrentRow >= 0 && r.ColumnCount >= 2)
                vm.SelectedVariable = (r.GetValue(SystemGrid.DataGrid.CurrentRow, 0)?.ToString() ?? "", r.GetValue(SystemGrid.DataGrid.CurrentRow, 1)?.ToString() ?? "");
        };
    }
}
