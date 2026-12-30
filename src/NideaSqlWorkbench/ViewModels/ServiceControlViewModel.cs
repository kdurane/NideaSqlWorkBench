using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Server;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>
/// Startup / Shutdown: the state of the server's service, and starting, stopping and restarting it with systemctl or
/// the connection's own commands. Each is confirmed first, showing the command.
/// </summary>
public sealed partial class ServiceControlViewModel : ServerMachinePage
{
    public ServiceControlViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Startup / Shutdown") => _ = Refresh();

    [ObservableProperty]
    public partial string State { get; set; } = "";

    [ObservableProperty]
    public partial bool IsUp { get; set; }

    [ObservableProperty]
    public partial string Details { get; set; } = "";

    [ObservableProperty]
    public partial bool CanControl { get; set; }

    private bool HasOwnCommands => Conn.Profile is { StartCommand.Length: > 0, StopCommand.Length: > 0 };

    /// <summary>The commands, and whether they need root (the user's own run as the login user first).</summary>
    private async Task<(string Status, string Start, string Stop, string Restart, bool Root)> CommandsAsync(ServerMachine machine)
    {
        var p = Conn.Profile;
        if (HasOwnCommands) return (p.StatusCommand, p.StartCommand, p.StopCommand, $"{p.StopCommand} && {p.StartCommand}", false);
        var unit = await machine.ServiceAsync(ClosedToken) ?? throw new InvalidOperationException(
            $"The server doesn't run as a systemd service on {machine.Name}. Put the commands that start and stop it in the connection's SSH tab.");
        return ($"systemctl status --no-pager {unit}", $"systemctl start {unit}", $"systemctl stop {unit}", $"systemctl restart {unit}", true);
    }

    [RelayCommand]
    private Task Refresh() => WorkAsync("Looking…", LoadAsync);

    private async Task LoadAsync()
    {
        CanControl = false;
        // what counts is whether it answers
        try
        {
            await using var session = Conn.NewDetachedSession();
            await session.OpenAsync(ClosedToken);
            var up = TimeSpan.FromSeconds(Convert.ToInt64(await session.QueryAsync("SHOW GLOBAL STATUS LIKE 'Uptime'") is [var row, ..] ? row[1] : 0));
            IsUp = true;
            State = $"Running, for {(up.TotalDays >= 1 ? $"{(int)up.TotalDays} d " : "")}{up:hh\\:mm\\:ss}";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            IsUp = false;
            State = "Not answering: " + e.Message;
        }
        var machine = await MachineAsync(same: !HasOwnCommands);
        var commands = await CommandsAsync(machine);
        CanControl = true;
        if (commands.Status.Length > 0)
        {
            var r = await machine.RunAsync(commands.Status, ClosedToken);
            Details = (r.Text + "\n" + r.Error).Trim();
        }
        Status = $"On {machine.Name}";
    }

    [RelayCommand]
    private Task Start() => ControlAsync("Start");

    [RelayCommand]
    private Task StopServer() => ControlAsync("Stop");

    [RelayCommand]
    private Task Restart() => ControlAsync("Restart");

    private async Task ControlAsync(string verb)
    {
        if (IsBusy) return;
        var ran = false;
        await WorkAsync($"{verb}…", async () =>
        {
            var machine = await MachineAsync(same: !HasOwnCommands);
            var c = await CommandsAsync(machine);
            var command = verb switch { "Start" => c.Start, "Stop" => c.Stop, _ => c.Restart };
            var others = 0L;
            if (verb != "Start")
                try { others = Convert.ToInt64(await Conn.Meta.ScalarAsync("SELECT COUNT(DISTINCT USER, HOST) FROM information_schema.PROCESSLIST WHERE ID <> CONNECTION_ID() AND COMMAND NOT IN ('Daemon', 'Binlog Dump') AND USER NOT IN ('system user', 'event_scheduler')", ClosedToken) ?? 0); }
                catch (Exception e) when (e is not OperationCanceledException) { }
            var warn = verb == "Start" ? "" : $"\n\nEvery client is disconnected and what they haven't committed is rolled back{(others > 0 ? $" ({others} client address(es) connected now, this program's own among them)" : "")}." +
                (verb == "Stop" ? " Nobody can use the server until it's started again." : "");
            if (!await Shell.Dialogs.ConfirmAsync($"{verb} Server", $"{verb} {Conn.Where}?{warn}\n\nRun on {machine.Name}{(c.Root ? " as root" : "")}:", verb + " Server", command)) return;
            ran = true;
            var entry = Shell.Output.Add(Conn.Name, command, "Running…", OutputStatus.Running);
            var r = c.Root ? await machine.RunAsRootAsync(command, ClosedToken) : await machine.RunAsync(command, ClosedToken);
            entry.Status = r.Ok ? OutputStatus.Ok : OutputStatus.Error;
            entry.Message = r.Ok ? "OK" : r.Error.Trim() is { Length: > 0 } e2 ? e2 : $"Exit code {r.ExitCode}";
            if (!r.Ok) throw new InvalidOperationException($"{command}: {entry.Message}");
        });
        if (!ran) return;
        var failed = Error;
        if (verb != "Stop" && failed.Length == 0) await Task.Delay(1500);   // it takes a moment to answer
        await Refresh();
        if (failed.Length > 0) Error = failed;
    }

    protected override string? RunningWork => IsBusy ? "Starting or stopping the server" : null;
}
