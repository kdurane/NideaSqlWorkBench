using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>The main window: menu and toolbar commands, the dock layout, the status bar.</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly Shell _shell;

    public MainWindowViewModel(Shell shell, NavigatorViewModel navigator)
    {
        _shell = shell;
        Navigator = navigator;
        Factory = shell.Factory;
        Layout = shell.Factory.Root;
        shell.PropertyChanged += OnShellChanged;
    }

    public DockFactory Factory { get; }
    public IRootDock Layout { get; }
    public NavigatorViewModel Navigator { get; }
    public AppSettings Settings => _shell.Settings;

    public string WindowTitle => _shell.ActiveConnection is { } c ? $"Nidea SQL Workbench — {c.Name}" : "Nidea SQL Workbench";

    public string StatusConnection => _shell.ActiveConnection is { } c ? $"{c.Name} · {c.Profile.Summary} · {c.Info.DisplayName} · {c.EncryptionText}" : "Not connected";
    public SqlEditorViewModel? ActiveEditor => _shell.ActiveDocument as SqlEditorViewModel;
    public bool HasConnection => _shell.ActiveConnection is not null;
    /// <summary>The active connection is marked as a live server: the window shows a red bar.</summary>
    public bool IsProduction => _shell.ActiveConnection?.Profile.IsProduction == true;
    public string ProductionText => _shell.ActiveConnection is { } c ? $"PRODUCTION — {c.Name}" : "";
    public bool IsDark => Settings.Theme == "Dark";

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(StatusConnection));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(ActiveEditor));
        OnPropertyChanged(nameof(HasConnection));
        OnPropertyChanged(nameof(IsProduction));
        OnPropertyChanged(nameof(ProductionText));
    }

    [RelayCommand]
    private Task Home() => _shell.ShowHomeAsync();

    [RelayCommand]
    private void NewQuery()
    {
        if (_shell.ActiveConnection is { } c) _shell.NewQuery(c, schema: ActiveEditor?.CurrentSchema);
        else _ = _shell.ShowHomeAsync();
    }

    [RelayCommand]
    private async Task OpenScript()
    {
        if (_shell.ActiveConnection is not { } c)
        {
            await _shell.Dialogs.ShowInfoAsync("Open SQL Script", "Connect to a server first: the script opens in an SQL editor for that connection.");
            return;
        }
        var path = await _shell.Dialogs.PickOpenFileAsync("Open SQL Script", ("SQL scripts", ["*.sql"]), ("All files", ["*"]));
        if (path is null) return;
        if (await ScriptFiles.OpenAsync(_shell.Dialogs, path) is not { } script) return;
        var (text, encoding) = script;
        _shell.NewQuery(c, text, ActiveEditor?.CurrentSchema).SetFile(path, text, encoding);
    }

    [RelayCommand]
    private Task Save() => ActiveEditor?.SaveCommand.ExecuteAsync(null) ?? Task.CompletedTask;

    [RelayCommand]
    private Task SaveAs() => ActiveEditor?.SaveAsCommand.ExecuteAsync(null) ?? Task.CompletedTask;

    [RelayCommand]
    private async Task Disconnect()
    {
        if (_shell.ActiveConnection is { } c) await _shell.DisconnectAsync(c);
    }

    [RelayCommand]
    private void Admin(string page)
    {
        if (_shell.ActiveConnection is { } c) AdminPages.Open(_shell, c, page);
    }

    [RelayCommand]
    private async Task OpenSettings() => await _shell.Dialogs.ShowDialogAsync<bool>(new Views.SettingsWindow { DataContext = new SettingsViewModel(Settings) });

    [RelayCommand]
    private void ToggleTheme()
    {
        Settings.Theme = IsDark ? "Light" : "Dark";
        Settings.Save();
        OnPropertyChanged(nameof(IsDark));
    }

    [RelayCommand]
    private void ResetLayout() => Factory.ResetLayout();

    [RelayCommand]
    private void CloseTab()
    {
        if (_shell.ActiveDocument is { } d) Factory.CloseDockable(d);
    }

    [RelayCommand]
    private async Task About() =>
        await _shell.Dialogs.ShowInfoAsync("About Nidea SQL Workbench",
            "Nidea SQL Workbench\nAn SQL editor and server administration tool for MariaDB (and MySQL).\n\nBuilt with Avalonia, Dock, AvaloniaEdit and MySqlConnector.");

    /// <summary>Asked when the window closes: every tab gets to object (unsaved scripts, running queries).</summary>
    public async Task<bool> ConfirmExitAsync()
    {
        _shell.IsShuttingDown = true;
        _shell.AutoSaver.SaveAllAndFreeze();
        async Task<bool> AllAgree()
        {
            foreach (var d in Factory.AllDocuments().ToList())
                if (!await d.ConfirmCloseAsync()) return false;
            return await _shell.ConfirmStopExportsAsync(null);
        }
        if (!await AllAgree())
        {
            _shell.IsShuttingDown = false;
            foreach (var c in _shell.Connections.Open) _shell.AutoSaver.Unfreeze(c);
            return false;
        }
        foreach (var c in _shell.Connections.Open.ToList())
        {
            try { await _shell.Connections.CloseAsync(c); }
            catch (Exception e) { Console.Error.WriteLine($"Closing {c.Name}: {e.Message}"); }
        }
        return true;
    }
}
