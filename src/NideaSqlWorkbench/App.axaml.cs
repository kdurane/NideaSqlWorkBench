using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Controls.Recycling;
using Dock.Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Services;
using NideaSqlWorkbench.ViewModels;
using NideaSqlWorkbench.Views;

namespace NideaSqlWorkbench;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;

    /// <summary>For test harnesses: replaces services (e.g. a fake keyring) after the defaults are registered.</summary>
    public static Action<IServiceCollection>? ServiceOverrides { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Views.DockChrome.Register();
        AppPaths.MoveOldDataFolder();
        var settings = AppSettings.Load();
        ApplySettings(settings);
        settings.PropertyChanged += (_, _) => ApplySettings(settings);

        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddSingleton<ConnectionStore>();
        services.AddSingleton(SecretStores.ForThisOs());
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<ConnectionManager>();
        services.AddSingleton<HistoryService>();
        services.AddSingleton<OutputViewModel>();
        services.AddSingleton<DockFactory>();
        services.AddSingleton<Shell>();
        services.AddSingleton<NavigatorViewModel>();
        services.AddSingleton<InformationViewModel>();
        services.AddSingleton<HistoryViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<DockViewCache>();
        ServiceOverrides?.Invoke(services);
        var provider = services.BuildServiceProvider();
        Services = provider;

        var factory = provider.GetRequiredService<DockFactory>();
        // torn-off tabs get windows with our title bar too (Styles/WindowStyles.axaml)
        factory.DefaultHostWindowLocator = CreateFloatingWindow;
        factory.HostWindowLocator = new Dictionary<string, Func<Dock.Model.Core.IHostWindow?>> { [nameof(Dock.Model.Core.IDockWindow)] = CreateFloatingWindow };
        var root = factory.CreateLayout();
        factory.InitLayout(root);
        // the arrangement saved on the last exit (panels moved, resized), if it can be rebuilt
        var savedLayout = LayoutStore.Load();
        if (savedLayout?.Root is { } savedRoot && !factory.TryRestore(savedRoot))
            LayoutStore.Reset();
        var shell = provider.GetRequiredService<Shell>();
        shell.HomeFactory = () => new HomeViewModel(shell);
        shell.AutoSaver = new TabAutoSaver(shell, settings);
        SqlEditorViewModel.Navigator = provider.GetRequiredService<NavigatorViewModel>();
        _ = provider.GetRequiredService<InformationViewModel>();
        WireCloseConfirmation(factory);
        var cache = provider.GetRequiredService<DockViewCache>();
        factory.DocumentClosed += cache.Forget;

        // tab contents come from the view cache (one view per tab, kept as the tab moves between windows)
        Styles.Add(new Style(x => x.OfType<DockControl>())
        {
            Setters = { new Setter(ControlRecyclingDataTemplate.ControlRecyclingProperty, provider.GetRequiredService<DockViewCache>()) },
        });

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The start window is the main window until a connection opens; then the real main window takes over.
            // Closing it without connecting quits (ShutdownMode.OnMainWindowClose).
            var home = shell.HomeFactory();
            var start = new StartWindow { DataContext = home };
            desktop.MainWindow = start;
            home.Connected += _ =>
            {
                home.Detach();
                var main = new MainWindow { DataContext = provider.GetRequiredService<MainWindowViewModel>() };
                main.ApplyPlacement(savedLayout?.Window);
                desktop.MainWindow = main;
                main.Show();      // before the start window closes, or the app would think its last window had gone
                start.Close();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static Dock.Model.Core.IHostWindow CreateFloatingWindow()
    {
        var window = new FloatingWindow { ToolChromeControlsWholeWindow = false };
        window.Classes.Add("customChrome");
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("AppWindowBackgroundBrush"));
        return window;
    }

    /// <summary>Dock closes tabs synchronously; tabs that need to ask (unsaved, running) ask first and close themselves after.</summary>
    private static void WireCloseConfirmation(DockFactory factory)
    {
        var confirmed = new HashSet<WorkbenchDocument>();
        factory.CanCloseDocument = doc =>
        {
            if (confirmed.Remove(doc)) return true;
            var ask = doc.ConfirmCloseAsync();
            if (ask.IsCompleted) return ask.Result;
            _ = Finish();
            return false;

            async Task Finish()
            {
                if (!await ask) return;
                confirmed.Add(doc);
                factory.CloseDockable(doc);
            }
        };
    }

    /// <summary>Theme and the per-area text sizes, as resources the views use (UiFontSize, NavigatorFontSize...).</summary>
    public static void ApplySettings(AppSettings s)
    {
        ApplyTheme(s.Theme);
        if (Current is not { } app) return;
        app.Resources["UiFontSize"] = s.UiFontSize;
        app.Resources["EditorFontSize"] = s.EditorFontSize;
        app.Resources["GridFontSize"] = s.GridFontSize;
        app.Resources["NavigatorFontSize"] = s.NavigatorFontSize;
        app.Resources["OutputFontSize"] = s.OutputFontSize;
        app.Resources["EditorFontFamily"] = new Avalonia.Media.FontFamily(s.EditorFontFamily);
    }

    public static void ApplyTheme(string theme)
    {
        if (Current is { } app) app.RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
    }

    public static async Task CopyToClipboardAsync(string text)
    {
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } w } && w.Clipboard is { } c)
            await c.SetTextAsync(text);
    }
}
