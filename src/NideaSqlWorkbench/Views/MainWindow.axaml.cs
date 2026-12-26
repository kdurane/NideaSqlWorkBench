using Avalonia.Controls;
using Avalonia.Interactivity;
using NideaSqlWorkbench.Services;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class MainWindow : Window
{
    private bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
    }

    /// <summary>
    /// Saves the layout, lets every tab object (unsaved script, running query), closes the connections, then closes.
    /// Nothing that goes wrong on the way (a failed save, a connection that won't close) may keep the window open.
    /// </summary>
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || DataContext is not MainWindowViewModel vm) return;
        e.Cancel = true;
        try
        {
            LayoutStore.Save(new SavedLayout { Root = vm.Factory.Capture(), Window = Placement() });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Couldn't save the layout: " + ex.Message);
        }
        try
        {
            if (!await vm.ConfirmExitAsync()) return;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Error while closing: " + ex);
        }
        _closeConfirmed = true;
        Close();
    }

    private void OnExit(object? sender, RoutedEventArgs e) => Close();

    private WindowPlacement Placement()
    {
        var maximized = WindowState == WindowState.Maximized;
        return new WindowPlacement(Position.X, Position.Y, _normalSize.Width, _normalSize.Height, maximized);
    }

    private Avalonia.Size _normalSize = new(1400, 900);

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // the size to come back to: what it had when not maximized
        if (change.Property == ClientSizeProperty && WindowState == WindowState.Normal) _normalSize = ClientSize;
    }

    /// <summary>Puts the window where it was last time (if that's still on a screen).</summary>
    public void ApplyPlacement(WindowPlacement? p)
    {
        if (p is null || p.Width < 400 || p.Height < 300) return;
        Width = p.Width;
        Height = p.Height;
        _normalSize = new Avalonia.Size(p.Width, p.Height);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new Avalonia.PixelPoint(p.X, p.Y);
        Opened += (_, _) =>
        {
            var onScreen = Screens.All.Any(s => s.WorkingArea.Contains(new Avalonia.PixelPoint(p.X + 50, p.Y + 20)));
            if (!onScreen)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                Position = Screens.Primary is { } sc ? new Avalonia.PixelPoint(sc.WorkingArea.X + 40, sc.WorkingArea.Y + 40) : default;
            }
            if (p.Maximized) WindowState = WindowState.Maximized;
        };
    }
}
