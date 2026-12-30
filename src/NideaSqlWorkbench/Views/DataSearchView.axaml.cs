using Avalonia.Controls;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class DataSearchView : UserControl
{
    public DataSearchView()
    {
        InitializeComponent();
        Hits.DoubleTapped += (_, _) => (DataContext as DataSearchViewModel)?.OpenRowCommand.Execute(null);
    }
}
