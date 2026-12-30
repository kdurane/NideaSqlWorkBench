using NideaSqlWorkbench.Services;
using NideaSqlWorkbench.ViewModels;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>
/// The server's computer over SSH: logs, options file, starting and stopping. Only when asked for by name, and only
/// with a throwaway container (README.md): it stops the server and changes its options. NSW_CHECK_SSH=port:user:password.
/// </summary>
internal static class SshChecks
{
    public static void Run(CheckContext c)
    {
        if (Environment.GetEnvironmentVariable("NSW_CHECK_SSH")?.Split(':') is not [var port, var user, var password])
        {
            c.Check("NSW_CHECK_SSH=port:user:password is set", false);
            return;
        }
        var p = c.Profile;
        (p.SshForServer, p.SshHost, p.SshPort, p.SshUser) = (true, "127.0.0.1", int.Parse(port), user);
        var asked = new List<string>();
        c.Dialogs.Secret = what => { asked.Add(what); return password; };

        // a container has its log in the journal (log_error empty) or a file: either way the page reads it
        var logs = new ServerLogsViewModel(c.Connection, c.Shell);
        PumpUntil(() => logs.IsIdle);
        c.Check("the host key is shown to trust, and the password asked for", asked.Count > 0 && c.Dialogs.Questions.Count > 1, string.Join(" | ", c.Dialogs.Questions));
        c.Check("the error log", logs.Error == "" && logs.Text.Contains("ready for connections"), logs.Error + logs.Where);
        c.Sql("SET GLOBAL slow_query_log = 1");
        c.Sql("SET GLOBAL long_query_time = 0.05");
        var slow = c.Endpoint.NewSession();
        Await(Task.Run(async () => { await slow.OpenAsync(); await slow.ExecuteAsync("SELECT SLEEP(0.2) AS nsw_slow"); await slow.DisposeAsync(); }));
        logs.TabIndex = 1;
        Pump(50);
        PumpUntil(() => logs.IsIdle);
        c.Check("  the slow query log's file", logs.Error == "" && logs.Text.Contains("nsw_slow"), logs.Error + logs.Where);
        logs.Closed();

        // a wrong sudo password, then the right one
        var tries = 0;
        c.Dialogs.Secret = what => what == "sudo" && tries++ == 0 ? "wrong" : password;
        var options = new OptionsFileViewModel(c.Connection, c.Shell);
        PumpUntil(() => options.IsIdle);
        c.Check("the options files", options.Error == "" && options.Files.Count > 1 && options.File!.Contains("50-server"), options.Error + options.File);
        var file = options.File!;
        var before = options.Text;
        options.Section = "mysqld";
        (options.EditName, options.EditValue) = ("max_connections", "123");
        options.SetOptionCommand.Execute(null);
        c.Dialogs.Answer = _ => false;
        Await(options.SaveCommand.ExecuteAsync(null));
        c.Check("  saving shows the change first", options.HasChanges && c.Dialogs.Details[^1].Contains("123"), c.Dialogs.Details[^1]);
        c.Dialogs.Answer = _ => true;
        Await(options.SaveCommand.ExecuteAsync(null));
        c.Check("  and saves with sudo, after a wrong password", options.Error == "" && !options.HasChanges && tries == 2 && options.Status.Contains(".nsw-"), options.Error + options.Status + tries);

        var other = new OptionsFileViewModel(c.Connection, c.Shell);
        PumpUntil(() => other.IsIdle);
        c.Check("  the file has it, and only that", OptionsFileViewModel.Changes(before, other.Text).Split('\n').All(l => l.Contains("max_connections")), OptionsFileViewModel.Changes(before, other.Text));
        other.Text += "\n# one\n";
        Await(other.SaveCommand.ExecuteAsync(null));
        options.Text += "\n# two\n";
        Await(options.SaveCommand.ExecuteAsync(null));
        c.Check("  a file changed meanwhile isn't overwritten", options.Error.Contains("changed by something else") && options.HasChanges, options.Error);

        var service = new ServiceControlViewModel(c.Connection, c.Shell);
        PumpUntil(() => service.IsIdle);
        c.Check("the service", service is { IsUp: true, CanControl: true, Error: "" } && service.Details.Contains("mariadb.service"), service.Error + service.Details);
        Await(service.RestartCommand.ExecuteAsync(null));
        var max = c.Connection.NewDetachedSession();
        Await(Task.Run(() => max.OpenAsync()));
        c.Check("  a restart brings the option in", service.IsUp && service.Error == "" && Await(Task.Run(() => max.ScalarAsync("SELECT @@max_connections")))?.ToString() == "123", service.Error + service.State);
        Await(max.DisposeAsync().AsTask());
        Await(service.StopServerCommand.ExecuteAsync(null));
        c.Check("  stop", service is { IsUp: false, CanControl: true }, service.State + service.Error);
        Await(service.StartCommand.ExecuteAsync(null));
        c.Check("  start", service.IsUp, service.State + service.Error);

        // the same login as a tunnel: the host and port are as the server's computer sees them
        var tunnelled = p.Clone();
        (tunnelled.UseSsh, tunnelled.Host, tunnelled.Port) = (true, "127.0.0.1", 3306);
        var version = Await(c.Shell.Connections.TestAsync(tunnelled, c.Endpoint.Password, password));
        c.Check("connect through an SSH tunnel", version.Contains("MariaDB", StringComparison.OrdinalIgnoreCase), version);

        // put back
        Await(other.LoadCommand.ExecuteAsync(null));
        other.File = file;
        PumpUntil(() => other.IsIdle);
        other.Text = before;
        Await(other.SaveCommand.ExecuteAsync(null));
        c.Check("the file is as it was", other.Error == "", other.Error);
        service.Closed();
        options.Closed();
        other.Closed();
        Pump(100);
        c.Reconnect();
    }
}
