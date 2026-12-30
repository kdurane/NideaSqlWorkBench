using Avalonia.Controls;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class SnippetsView : UserControl
{
    public SnippetsView()
    {
        InitializeComponent();
        List.DoubleTapped += (_, _) => (DataContext as SnippetsViewModel)?.InsertCommand.Execute(null);
    }
}
