using System.Collections.ObjectModel;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Services;

/// <summary>The saved connections and the ones open right now.</summary>
public sealed class ConnectionManager(ConnectionStore store, ISecretStore secrets, IDialogService dialogs, AppSettings settings)
{
    public ConnectionStore Store { get; } = store;
    public ISecretStore Secrets { get; } = secrets;
    public IDialogService Dialogs { get; } = dialogs;
    public ObservableCollection<ServerConnection> Open { get; } = [];

    public event Action<ServerConnection>? Opened;
    public event Action<ServerConnection>? Closed;

    public async Task<string?> GetSavedPasswordAsync(ConnectionProfile p)
    {
        if (!p.SavePassword) return null;
        var pw = await Secrets.GetAsync(SecretStores.AppService, p.SecretKey);
        if (pw is not null) return pw;
        if (p.SecretKey != p.LegacySecretKey)
        {
            // a tunnelled connection's password saved under the old shared key: copy it to its own key (the old one
            // may belong to another connection too, so it stays)
            pw = await Secrets.GetAsync(SecretStores.AppService, p.LegacySecretKey);
            if (pw is not null)
            {
                await Secrets.SetAsync(SecretStores.AppService, p.SecretKey, pw, $"Nidea SQL Workbench: {p.Name}");
                return pw;
            }
        }
        // saved before the rename: move it to the new name
        pw = await Secrets.GetAsync(SecretStores.OldAppService, p.SecretKey);
        if (pw is not null && await Secrets.SetAsync(SecretStores.AppService, p.SecretKey, pw, $"Nidea SQL Workbench: {p.Name}"))
            await Secrets.RemoveAsync(SecretStores.OldAppService, p.SecretKey);
        return pw;
    }

    public Task SavePasswordAsync(ConnectionProfile p, string password) =>
        Secrets.SetAsync(SecretStores.AppService, p.SecretKey, password, $"Nidea SQL Workbench: {p.Name}");

    /// <summary>Removes the saved password, unless another saved connection uses the same keyring entry (a duplicate).</summary>
    public Task ForgetPasswordAsync(ConnectionProfile p) =>
        Store.Connections.Any(c => c.Id != p.Id && c.SecretKey == p.SecretKey)
            ? Task.CompletedTask
            : Secrets.RemoveAsync(SecretStores.AppService, p.SecretKey);

    /// <summary>
    /// Opens the connection (or returns it if it's already open): the saved password, else asks; asks again if the
    /// server turns the password down. Null if the user cancels; throws on other connection errors.
    /// </summary>
    public async Task<ServerConnection?> ConnectAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        var existing = Open.FirstOrDefault(c => c.Profile.Id == profile.Id);
        if (existing is not null) return existing;

        SshTunnel? tunnel;
        try
        {
            tunnel = await OpenTunnelAsync(profile, null, ct);
        }
        catch (SshCancelledException)
        {
            return null;
        }
        var opened = false;
        try
        {
            var conn = await LoginAsync(profile, tunnel, ct);
            if (conn is null) return null;
            conn.OwnsTunnel = true;
            opened = true;
            return conn;
        }
        finally
        {
            if (!opened && tunnel is not null) await tunnel.DisposeAsync();
        }
    }

    /// <summary>The password loop: saved password, else ask; ask again when the server turns it down.</summary>
    private async Task<ServerConnection?> LoginAsync(ConnectionProfile profile, SshTunnel? tunnel, CancellationToken ct)
    {
        var password = await GetSavedPasswordAsync(profile);
        var asked = false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (password is null)
            {
                var answer = await Dialogs.AskPasswordAsync(profile, attempt > 0);
                if (answer is null) return null;
                password = answer.Value.Password;
                asked = true;
                if (answer.Value.Save) profile.SavePassword = true;
            }

            var conn = new ServerConnection(profile, password, settings, tunnel);
            try
            {
                await conn.OpenAsync(ct);
            }
            catch (MySqlConnector.MySqlException e) when (e.ErrorCode == MySqlConnector.MySqlErrorCode.AccessDenied)
            {
                await conn.DisposeAsync();
                password = null;   // ask again
                continue;
            }
            catch
            {
                await conn.DisposeAsync();
                throw;
            }

            if (asked && profile.SavePassword) await SavePasswordAsync(profile, password);
            profile.LastConnected = DateTime.UtcNow;
            profile.LastServerVersion = conn.ServerVersion;
            if (Store.Find(profile.Id) is not null) Store.AddOrUpdate(profile);
            Open.Add(conn);
            Opened?.Invoke(conn);
            return conn;
        }
        return null;
    }

    public async Task CloseAsync(ServerConnection conn)
    {
        Open.Remove(conn);
        Closed?.Invoke(conn);
        await conn.DisposeAsync();
    }

    /// <summary>Tries a profile with a password (connection dialog's Test button), through its SSH tunnel if it has
    /// one. Returns the server version.</summary>
    public async Task<string> TestAsync(ConnectionProfile profile, string? password, string? sshSecret, CancellationToken ct = default)
    {
        var tunnel = await OpenTunnelAsync(profile, sshSecret, ct);   // SshCancelledException: the caller says so
        try
        {
            await using var s = tunnel is null ? new Core.Db.DbSession(profile, password) : new Core.Db.DbSession(profile, password, SshTunnel.LocalHost, tunnel.LocalPort);
            await s.OpenAsync(ct);
            return tunnel is null ? s.ServerVersion : $"{s.ServerVersion} (through SSH {profile.SshHost})";
        }
        finally
        {
            if (tunnel is not null) await tunnel.DisposeAsync();
        }
    }

    public Task<string?> GetSshSecretAsync(ConnectionProfile p) => Secrets.GetAsync(SecretStores.AppService, SshTunnel.SecretKey(p));

    public Task SaveSshSecretAsync(ConnectionProfile p, string secret) =>
        Secrets.SetAsync(SecretStores.AppService, SshTunnel.SecretKey(p), secret, $"Nidea SQL Workbench SSH: {p.Name}");

    public Task ForgetSshSecretAsync(ConnectionProfile p) => Secrets.RemoveAsync(SecretStores.AppService, SshTunnel.SecretKey(p));

    /// <summary>The profile's SSH login, to run commands on the server's computer with. Null if the user cancels.</summary>
    public async Task<Core.Server.IShell?> OpenShellAsync(ConnectionProfile profile, CancellationToken ct)
    {
        var secret = await GetSshSecretAsync(profile);
        var prompts = new SshPrompts(Dialogs);
        string? used = null;
        try
        {
            var shell = await Task.Run(() => SshTunnel.OpenShellAsync(profile, secret, prompts, s => used = s, ct), ct);
            if (used is not null && prompts.Save) await SaveSshSecretAsync(profile, used);
            return shell;
        }
        catch (SshCancelledException) { return null; }
    }

    /// <summary>
    /// The profile's SSH tunnel (null without SSH), logging in with its key or the saved (else asked) password. Runs off
    /// the UI thread: SSH.NET asks about host keys on its own thread and waits for the answer.
    /// </summary>
    public async Task<SshTunnel?> OpenTunnelAsync(ConnectionProfile profile, string? secret, CancellationToken ct)
    {
        if (!profile.UseSsh) return null;
        secret ??= await GetSshSecretAsync(profile);
        var prompts = new SshPrompts(Dialogs);
        string? used = null;
        var tunnel = await Task.Run(() => SshTunnel.OpenAsync(profile, secret, prompts, s => used = s, ct), ct);
        if (used is not null && prompts.Save) await SaveSshSecretAsync(profile, used);
        return tunnel;
    }
}
