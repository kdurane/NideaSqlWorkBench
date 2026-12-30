using Avalonia.Controls;
using Avalonia.Threading;

namespace NideaSqlWorkbench.Views;

public partial class ServerLogsView : UserControl
{
    public ServerLogsView()
    {
        InitializeComponent();
        // the newest lines are at the end
        LogText.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) Dispatcher.UIThread.Post(() => LogText.CaretIndex = LogText.Text?.Length ?? 0, DispatcherPriority.Background);
        };
    }
}
