using Avalonia.Controls;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class ClientConnectionsView : UserControl
{
    public ClientConnectionsView()
    {
        InitializeComponent();
        Grid.DataGrid.CurrentCellChanged += () =>
        {
            if (DataContext is ClientConnectionsViewModel vm && Grid.DataContext is ResultSetViewModel r && Grid.DataGrid.CurrentRow >= 0 && r.ColumnCount > 0)
                vm.SelectedId = r.GetValue(Grid.DataGrid.CurrentRow, 0) is { } id ? Convert.ToInt64(id) : null;
        };
    }
}
