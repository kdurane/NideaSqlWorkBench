using System.Collections.ObjectModel;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Services;

/// <summary>The saved connections and the ones open right now.</summary>
public sealed class ConnectionManager(ConnectionStore store, ISecretStore secrets, IDialogService dialogs, AppSettings settings)
{
    public ConnectionStore Store { get; } = store;
    public ISecretStore Secrets { get; } = secrets;
    public ObservableCollection<ServerConnection> Open { get; } = [];

    public event Action<ServerConnection>? Opened;
    public event Action<ServerConnection>? Closed;

    public async Task<string?> GetSavedPasswordAsync(ConnectionProfile p)
    {
        if (!p.SavePassword) return null;
        var pw = await Secrets.GetAsync(SecretStores.AppService, p.SecretKey);
        if (pw is not null) return pw;
        // saved before the rename: move it to the new name
        pw = await Secrets.GetAsync(SecretStores.OldAppService, p.SecretKey);
        if (pw is not null && await Secrets.SetAsync(SecretStores.AppService, p.SecretKey, pw, $"Nidea SQL Workbench: {p.Name}"))
            await Secrets.RemoveAsync(SecretStores.OldAppService, p.SecretKey);
        return pw;
    }

    public Task SavePasswordAsync(ConnectionProfile p, string password) =>
        Secrets.SetAsync(SecretStores.AppService, p.SecretKey, password, $"Nidea SQL Workbench: {p.Name}");

    public Task ForgetPasswordAsync(ConnectionProfile p) => Secrets.RemoveAsync(SecretStores.AppService, p.SecretKey);

    /// <summary>
    /// Opens the connection (or returns it if it's already open): the saved password, else asks; asks again if the
    /// server turns the password down. Null if the user cancels; throws on other connection errors.
    /// </summary>
    public async Task<ServerConnection?> ConnectAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        var existing = Open.FirstOrDefault(c => c.Profile.Id == profile.Id);
        if (existing is not null) return existing;

        var password = await GetSavedPasswordAsync(profile);
        var asked = false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (password is null)
            {
                var answer = await dialogs.AskPasswordAsync(profile, attempt > 0);
                if (answer is null) return null;
                password = answer.Value.Password;
                asked = true;
                if (answer.Value.Save) profile.SavePassword = true;
            }

            var conn = new ServerConnection(profile, password, settings);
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

    /// <summary>Tries a profile with a password (connection dialog's Test button). Returns the server version.</summary>
    public static async Task<string> TestAsync(ConnectionProfile profile, string? password, CancellationToken ct = default)
    {
        await using var s = new Core.Db.DbSession(profile, password);
        await s.OpenAsync(ct);
        return s.ServerVersion;
    }
}
