using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class OutputView : UserControl
{
    public OutputView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is OutputViewModel vm)
                vm.Entries.CollectionChanged += OnEntriesChanged;
        };
    }

    // keep the newest line in view
    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems?[0] is { } item)
            Dispatcher.UIThread.Post(() => Log.ScrollIntoView(item), DispatcherPriority.Background);
    }

    private async void OnCopyAction(object? sender, RoutedEventArgs e)
    {
        if (DataContext is OutputViewModel { Selected: { } s }) await App.CopyToClipboardAsync(s.Action);
    }

    private async void OnCopyMessage(object? sender, RoutedEventArgs e)
    {
        if (DataContext is OutputViewModel { Selected: { } s }) await App.CopyToClipboardAsync(s.Message);
    }
}
