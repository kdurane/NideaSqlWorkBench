using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Services;
using NideaSqlWorkbench.Views;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>A connection tile on the home screen.</summary>
public sealed partial class ConnectionTile(ConnectionProfile profile, bool isOpen) : ObservableObject
{
    public ConnectionProfile Profile { get; } = profile;
    public string Name => Profile.Name;
    public string Summary => Profile.Summary;
    public string? Version => Profile.LastServerVersion.Length > 0 ? Core.Db.ServerInfo.Parse(Profile.LastServerVersion).DisplayName : null;
    public bool IsProduction => Profile.IsProduction;
    public string LastUsed => Profile.LastConnected is { } t ? "Last used " + t.ToLocalTime().ToString("g") : "Never connected";
    public bool IsOpen { get; } = isOpen;
}

public sealed class ConnectionGroup(string name, IEnumerable<ConnectionTile> tiles)
{
    public string Name { get; } = name;
    public bool HasName => Name.Length > 0;
    public List<ConnectionTile> Tiles { get; } = [.. tiles];
}

/// <summary>
/// The start window's content: the saved connections as tiles (click to connect), with add/edit/remove and the
/// Workbench import. Shown at startup, and from the main window to open another connection.
/// </summary>
public sealed partial class HomeViewModel : ObservableObject
{
    private readonly Shell _shell;

    public HomeViewModel(Shell shell)
    {
        _shell = shell;
        shell.Connections.Store.Changed += Rebuild;
        shell.Connections.Opened += _ => Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
        shell.Connections.Closed += _ => Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
        Rebuild();
    }

    public ObservableCollection<ConnectionGroup> Groups { get; } = [];

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial bool WorkbenchFileExists { get; set; } = File.Exists(WorkbenchImporter.DefaultPath);

    partial void OnFilterChanged(string value) => Rebuild();

    private void Rebuild()
    {
        Groups.Clear();
        var open = _shell.Connections.Open.Select(c => c.Profile.Id).ToHashSet();
        var list = _shell.Connections.Store.Connections
            .Where(c => Filter.Length == 0 || c.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase) || c.Host.Contains(Filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.Group).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var g in list.GroupBy(c => c.Group))
            Groups.Add(new ConnectionGroup(g.Key, g.Select(p => new ConnectionTile(p, open.Contains(p.Id)))));
        IsEmpty = _shell.Connections.Store.Connections.Count == 0;
    }

    /// <summary>A connection opened from here: the start window hands over to the main window.</summary>
    public event Action<ServerConnection>? Connected;

    [ObservableProperty]
    public partial bool IsConnecting { get; set; }

    [RelayCommand]
    private async Task Connect(ConnectionTile? tile)
    {
        if (tile is null || IsConnecting) return;
        IsConnecting = true;
        try
        {
            if (await _shell.ConnectAsync(tile.Profile) is { } conn) Connected?.Invoke(conn);
        }
        finally { IsConnecting = false; }
    }

    [RelayCommand]
    private async Task NewConnection()
    {
        var vm = new ConnectionEditorViewModel(new ConnectionProfile(), _shell.Connections, isNew: true);
        if (await _shell.Dialogs.ShowDialogAsync<bool>(new ConnectionEditorWindow { DataContext = vm }))
            _shell.Connections.Store.AddOrUpdate(vm.Result!);
    }

    [RelayCommand]
    private async Task Edit(ConnectionTile? tile)
    {
        if (tile is null) return;
        var vm = new ConnectionEditorViewModel(tile.Profile.Clone(), _shell.Connections, isNew: false);
        if (await _shell.Dialogs.ShowDialogAsync<bool>(new ConnectionEditorWindow { DataContext = vm }))
            _shell.Connections.Store.AddOrUpdate(vm.Result!);
    }

    [RelayCommand]
    private void Duplicate(ConnectionTile? tile)
    {
        if (tile is null) return;
        var copy = tile.Profile.Clone();
        copy.Id = Guid.NewGuid().ToString();
        copy.Name += " (copy)";
        copy.LastConnected = null;
        _shell.Connections.Store.AddOrUpdate(copy);
    }

    [RelayCommand]
    private async Task Delete(ConnectionTile? tile)
    {
        if (tile is null) return;
        if (!await _shell.Dialogs.ConfirmAsync("Delete connection", $"Delete the connection \"{tile.Name}\"? Its saved password is removed too.", "Delete"))
            return;
        await _shell.Connections.ForgetPasswordAsync(tile.Profile);
        await _shell.Connections.ForgetSshSecretAsync(tile.Profile);   // keyed by this connection alone
        _shell.Connections.Store.Remove(tile.Profile);
    }

    [RelayCommand]
    private async Task ImportWorkbench()
    {
        var path = WorkbenchImporter.DefaultPath;
        if (!File.Exists(path))
        {
            path = await _shell.Dialogs.PickOpenFileAsync("Workbench connections.xml", ("Workbench connections", ["connections.xml"]), ("XML", ["*.xml"])) ?? "";
            if (path.Length == 0) return;
        }
        try
        {
            var imported = WorkbenchImporter.Read(path);
            var store = _shell.Connections.Store;
            var fresh = imported.Where(i => store.Find(i.Profile.Id) is null &&
                                            !store.Connections.Any(c => c.Socket == i.Profile.Socket && c.Host == i.Profile.Host && c.Port == i.Profile.Port && c.User == i.Profile.User)).ToList();
            foreach (var i in fresh) store.Connections.Add(i.Profile);
            store.Save();
            var passwords = await WorkbenchImporter.CopyPasswordsAsync(fresh, _shell.Connections.Secrets);
            await _shell.Dialogs.ShowInfoAsync("Import from Workbench",
                $"Found {imported.Count} connection(s); added {fresh.Count}" +
                (imported.Count > fresh.Count ? $" ({imported.Count - fresh.Count} already here)" : "") +
                $". Saved passwords copied: {passwords}.");
        }
        catch (Exception e)
        {
            await _shell.Dialogs.ShowErrorAsync("Import from Workbench", e.Message);
        }
    }

    [RelayCommand]
    private async Task BackupConnections()
    {
        var store = _shell.Connections.Store;
        var path = await _shell.Dialogs.PickSaveFileAsync("Back up connections", "connections-backup.json", ("Connections backup", ["*.json"]));
        if (path is null) return;
        try
        {
            AppPaths.WriteAtomic(path, ConnectionBackup.Write(store.Connections));
            await _shell.Dialogs.ShowInfoAsync("Back up connections", $"{store.Connections.Count} connection(s) saved. Passwords aren't in the file: they stay in this computer's keyring.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await _shell.Dialogs.ShowErrorAsync("Back up connections", e.Message); }
    }

    [RelayCommand]
    private async Task RestoreConnections()
    {
        var path = await _shell.Dialogs.PickOpenFileAsync("Restore connections", ("Connections backup", ["*.json"]));
        if (path is null) return;
        try
        {
            var store = _shell.Connections.Store;
            var read = ConnectionBackup.Read(await File.ReadAllTextAsync(path));
            var fresh = read.Where(p => store.Find(p.Id) is null).ToList();   // the ones here are never overwritten
            store.Connections.AddRange(fresh);
            store.Save();
            await _shell.Dialogs.ShowInfoAsync("Restore connections", $"Added {fresh.Count} connection(s)" +
                (read.Count > fresh.Count ? $"; {read.Count - fresh.Count} are already here and were left as they are" : "") + ". You'll be asked for passwords when connecting.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { await _shell.Dialogs.ShowErrorAsync("Restore connections", e.Message); }
    }

    public void Detach() => _shell.Connections.Store.Changed -= Rebuild;
}
