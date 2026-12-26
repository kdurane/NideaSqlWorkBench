using Avalonia.Controls;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class HistoryView : UserControl
{
    public HistoryView()
    {
        InitializeComponent();
        List.DoubleTapped += (_, _) => (DataContext as HistoryViewModel)?.SendToEditorCommand.Execute(null);
    }
}
