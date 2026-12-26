using Avalonia.Controls;
using Avalonia.Interactivity;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as SettingsViewModel)?.Settings.Save();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(true);
    private void OnResetSizes(object? sender, RoutedEventArgs e) => (DataContext as SettingsViewModel)?.ResetTextSizes();
}
