using Avalonia.Controls;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class TableEditorView : UserControl
{
    public TableEditorView()
    {
        InitializeComponent();
        TriggerGrid.DoubleTapped += (_, _) =>
        {
            if (DataContext is TableEditorViewModel vm) vm.EditTriggerCommand.Execute(vm.SelectedTrigger);
        };
    }
}
