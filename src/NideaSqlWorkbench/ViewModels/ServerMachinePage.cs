using CommunityToolkit.Mvvm.ComponentModel;
using NideaSqlWorkbench.Core.Server;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>
/// Base for the pages that work on the server's own computer (its logs, options files, service): this computer if the
/// server runs here, else the connection's SSH login.
/// </summary>
public abstract partial class ServerMachinePage(ServerConnection connection, Shell shell, string page) : AdminPageViewModel(connection, shell, page)
{
    private ServerMachine? _machine;
    private readonly CancellationTokenSource _closed = new();

    protected CancellationToken ClosedToken => _closed.Token;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBusy { get; set; }

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    public const string HowToReach =
        "This needs to work on the server's own computer. The server isn't running on this one, and the connection has no SSH login: " +
        "edit the connection and fill in the SSH tab (tick “Use this login for the server's logs, options file and starting / stopping it”), then connect again.";

    /// <summary>The server's computer, logging in the first time. Throws <see cref="InvalidOperationException"/> with what's in the way.</summary>
    /// <param name="same">It has to be the very computer (or container) the server says it runs on, not only one that can reach it.</param>
    protected async Task<ServerMachine> MachineAsync(bool same = true)
    {
        if (_machine is null)
        {
            IShell shell;
            if (Conn.Profile.HasSshLogin)
                shell = await Shell.Connections.OpenShellAsync(Conn.Profile, ClosedToken) ?? throw new OperationCanceledException("The SSH login was cancelled.");
            else if (OperatingSystem.IsWindows() && IsThisComputer)
                throw new InvalidOperationException("This page works with servers on Linux, macOS or another Unix; this one runs on this Windows computer.");
            else if (IsThisComputer || (!same && Conn.Profile.Host is "localhost" or "127.0.0.1" or "::1" && !OperatingSystem.IsWindows())) shell = new LocalShell();
            else throw new InvalidOperationException(HowToReach);
            _machine = new ServerMachine(shell, async message =>
                await Shell.Dialogs.AskSecretAsync("Administrator Password", message, "sudo", "Password", "OK") is { } answer ? answer.Secret : null);
        }
        if (same && Conn.HostName.Length > 0 && await _machine.HostNameAsync(ClosedToken) is { Length: > 0 } name && !SameHost(name, Conn.HostName))
            throw new InvalidOperationException($"{_machine.Name} is the computer {name}, but the server says it runs on {Conn.HostName} (another computer, or a container). " +
                "Its files aren't on this one, so they can't be shown or changed here.");
        return _machine;
    }

    private bool IsThisComputer => Conn.HostName.Length > 0 && SameHost(Environment.MachineName, Conn.HostName);

    /// <summary>With or without the domain.</summary>
    private static bool SameHost(string a, string b) => a.Split('.')[0].Equals(b.Split('.')[0], StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs a page's work, one at a time, showing what goes wrong.</summary>
    protected async Task WorkAsync(string what, Func<Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        Error = "";
        Status = what;
        try
        {
            await work();
            if (Status == what) Status = "";
        }
        catch (OperationCanceledException e)
        {
            Status = "";
            Error = e.Message;
        }
        catch (Exception e)
        {
            Status = "";
            Error = e.Message;
        }
        finally { IsBusy = false; }
    }

    public override void Closed()
    {
        _closed.Cancel();
        if (_machine is { } m) _ = m.DisposeAsync().AsTask();
    }
}
