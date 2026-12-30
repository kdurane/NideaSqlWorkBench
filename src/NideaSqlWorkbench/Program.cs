using Avalonia;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppPaths.MoveOldDataFolder();   // before the lock below creates the new folder
        // one copy per user: a second launch asks the running one to come to the front, then exits. It never starts
        // a second copy, and never touches the running one beyond that request.
        using var instance = SingleInstance.Acquire("NideaSqlWorkbench");
        if (!instance.IsFirst)
        {
            instance.SignalFirst(TimeSpan.FromSeconds(2));
            return;
        }
        instance.Listen(() => Avalonia.Threading.Dispatcher.UIThread.Post(App.BringToFront));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
