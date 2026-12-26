using Avalonia.Controls;
using Avalonia.Interactivity;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class ConnectionEditorWindow : Window
{
    public ConnectionEditorWindow() => InitializeComponent();

    private async void OnOk(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ConnectionEditorViewModel vm && await vm.SaveAsync()) Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
