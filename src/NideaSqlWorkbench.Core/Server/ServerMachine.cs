using System.Diagnostics;
using System.Text;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Core.Server;

public sealed record ShellResult(int ExitCode, byte[] Output, string Error)
{
    public bool Ok => ExitCode == 0;
    public string Text => Encoding.UTF8.GetString(Output);
}

/// <summary>Runs a command line with sh on the computer the database server runs on.</summary>
public interface IShell : IAsyncDisposable
{
    string Name { get; }
    Task<ShellResult> RunAsync(string command, byte[]? input, CancellationToken ct);
}

/// <summary>This computer.</summary>
public sealed class LocalShell : IShell
{
    public string Name => "this computer";

    public async Task<ShellResult> RunAsync(string command, byte[]? input, CancellationToken ct)
    {
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(command);
        start.Environment["LC_ALL"] = "C";
        using var p = Process.Start(start) ?? throw new InvalidOperationException("Couldn't start /bin/sh.");
        using var output = new MemoryStream();
        var reading = p.StandardOutput.BaseStream.CopyToAsync(output, ct);
        var errors = p.StandardError.ReadToEndAsync(ct);
        try
        {
            if (input is not null) await p.StandardInput.BaseStream.WriteAsync(input, ct);
            p.StandardInput.Close();
        }
        catch (IOException) { }   // it ended without reading everything
        try
        {
            await Task.WhenAll(reading, errors);
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        return new(p.ExitCode, output.ToArray(), await errors);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// The database server's computer: its log and options files, and starting and stopping it. As the login user where
/// that's enough, else with sudo, asking for its password once (kept only while the page is open, given to sudo on its
/// input, never on a command line).
/// </summary>
public sealed class ServerMachine(IShell shell, Func<string, Task<string?>> askPassword) : IAsyncDisposable
{
    private string? _password;

    public string Name => shell.Name;

    /// <summary>A value as one word of a sh command, whatever is in it.</summary>
    public static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    /// <summary>Runs a command as root: without a password if sudo allows that (or this is root already), else asking.</summary>
    /// <exception cref="OperationCanceledException">The user didn't give a password.</exception>
    public async Task<ShellResult> RunAsRootAsync(string command, CancellationToken ct = default)
    {
        var quoted = Quote(command);
        if ((await shell.RunAsync("[ \"$(id -u)\" = 0 ]", null, ct)).Ok) return await shell.RunAsync(command, null, ct);
        if ((await shell.RunAsync("sudo -n true", null, ct)).Ok) return await shell.RunAsync($"sudo -n sh -c {quoted}", null, ct);
        for (var tries = 0; ; tries++)
        {
            _password ??= await askPassword(tries == 0 ? $"The sudo password on {Name}:" : "That password wasn't accepted. The sudo password:");
            if (_password is null) throw new OperationCanceledException("No password was given.");
            // -k: always reads the password, so it can't be left over for the command to read
            if ((await shell.RunAsync("sudo -k -S -p '' true", Encoding.UTF8.GetBytes(_password + "\n"), ct)).Ok) break;
            _password = null;
            if (tries == 2) return new(1, [], "sudo didn't accept the password.");
        }
        return await shell.RunAsync($"sudo -k -S -p '' sh -c {quoted}", Encoding.UTF8.GetBytes(_password + "\n"), ct);
    }

    /// <summary>As the login user first; as root if that isn't allowed.</summary>
    public async Task<ShellResult> RunAsync(string command, CancellationToken ct = default)
    {
        var r = await shell.RunAsync(command, null, ct);
        return r.Ok || !r.Error.Contains("ermission denied", StringComparison.Ordinal) ? r : await RunAsRootAsync(command, ct);
    }

    /// <summary>The computer's name, as the server's @@hostname has it.</summary>
    public async Task<string> HostNameAsync(CancellationToken ct = default) => (await shell.RunAsync("hostname 2>/dev/null || uname -n", null, ct)).Text.Trim();

    /// <summary>The service the server runs as, or null if systemd has none. By its file too: without D-Bus only root can ask systemd.</summary>
    public async Task<string?> ServiceAsync(CancellationToken ct = default)
    {
        var r = await shell.RunAsync("for u in mariadb mysql mysqld; do { systemctl cat \"$u\" || ls /etc/systemd/system/$u.service || ls /usr/lib/systemd/system/$u.service || ls /lib/systemd/system/$u.service; } >/dev/null 2>&1 && echo \"$u\" && break; done; true", null, ct);
        return r.Text.Trim() is { Length: > 0 } unit ? unit : null;
    }

    /// <summary>The end of a file, from the start of a line.</summary>
    public async Task<string> TailAsync(string path, int bytes, CancellationToken ct = default)
    {
        var r = await RunAsync($"tail -c {bytes} -- {Quote(path)}", ct);
        if (!r.Ok) throw new IOException(Problem(r));
        var text = r.Text;
        return r.Output.Length >= bytes && text.IndexOf('\n') is var nl and >= 0 ? text[(nl + 1)..] : text;
    }

    /// <summary>The service's own messages, for a server that logs to the system journal.</summary>
    public async Task<string> JournalAsync(string unit, int lines, CancellationToken ct = default)
    {
        var command = $"journalctl --no-pager -n {lines} -u {Quote(unit)}";
        var r = await shell.RunAsync(command, null, ct);
        if (!r.Ok || r.Text.Contains("No entries", StringComparison.Ordinal) || r.Output.Length == 0) r = await RunAsRootAsync(command, ct);
        return r.Ok ? r.Text : throw new IOException(Problem(r));
    }

    /// <summary>The options files there are, in the order the server reads them.</summary>
    public async Task<List<string>> OptionFilesAsync(CancellationToken ct = default)
    {
        const string places = "/etc/my.cnf /etc/mysql/my.cnf /etc/mysql/mariadb.cnf /etc/my.cnf.d/*.cnf /etc/mysql/conf.d/*.cnf /etc/mysql/mariadb.conf.d/*.cnf /usr/local/etc/my.cnf /opt/homebrew/etc/my.cnf /opt/homebrew/etc/my.cnf.d/*.cnf";
        // one per file, whatever links lead to it
        var r = await shell.RunAsync($"for f in {places}; do [ -f \"$f\" ] && readlink -f \"$f\"; done; true", null, ct);
        return [.. r.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct()];
    }

    public async Task<string> ReadAsync(string path, CancellationToken ct = default)
    {
        var r = await RunAsync($"cat -- {Quote(path)}", ct);
        return r.Ok ? new UTF8Encoding(false, true).GetString(r.Output) : throw new IOException(Problem(r));
    }

    /// <summary>
    /// Writes a file, keeping its owner and permissions, after copying it to path.nsw-DATE. Not written if it's no
    /// longer <paramref name="expected"/>. Returns the backup's path.
    /// </summary>
    public async Task<string> WriteAsync(string path, string text, string expected, CancellationToken ct = default)
    {
        if (await ReadAsync(path, ct) != expected) throw new IOException("The file has been changed by something else since it was opened. Reload it first.");
        // the content goes into a private file of the login user's first: nothing but the password is ever on sudo's input
        var temp = await shell.RunAsync("umask 077; f=$(mktemp) && cat > \"$f\" && echo \"$f\"", Encoding.UTF8.GetBytes(text), ct);
        if (!temp.Ok) throw new IOException(Problem(temp));
        var file = temp.Text.Trim();
        var backup = $"{path}.nsw-{DateTime.Now:yyyyMMdd-HHmmss}";
        try
        {
            // cat into the file: it stays the same file, with its owner, mode and security label. If the disk is full
            // half way, the copy goes back.
            var r = await RunAsync($"cp -p -- {Quote(path)} {Quote(backup)} && {{ cat -- {Quote(file)} > {Quote(path)} || {{ cat -- {Quote(backup)} > {Quote(path)}; exit 1; }}; }}", ct);
            return r.Ok ? backup : throw new IOException(Problem(r));
        }
        finally { await shell.RunAsync($"rm -f -- {Quote(file)}", null, CancellationToken.None); }
    }

    private static string Problem(ShellResult r) => r.Error.Trim() is { Length: > 0 } e ? e : $"The command failed (exit code {r.ExitCode}).";

    public ValueTask DisposeAsync()
    {
        _password = null;
        return shell.DisposeAsync();
    }
}
