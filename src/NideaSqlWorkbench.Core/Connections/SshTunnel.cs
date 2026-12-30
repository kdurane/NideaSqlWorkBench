using System.Text.Json;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace NideaSqlWorkbench.Core.Connections;

/// <summary>What the tunnel needs from the user, asked only when it's needed.</summary>
public interface ISshPrompts
{
    /// <summary>The SSH password (retry: the last one was turned down). Null = cancel.</summary>
    Task<string?> PasswordAsync(ConnectionProfile profile, bool retry);
    /// <summary>The passphrase of an encrypted key file. Null = cancel.</summary>
    Task<string?> PassphraseAsync(ConnectionProfile profile, string keyFile, bool retry);
    /// <summary>A server we haven't seen before: trust this host key? (A changed key is refused without asking.)</summary>
    Task<bool> TrustHostKeyAsync(ConnectionProfile profile, string algorithm, string fingerprint);
}

public sealed class SshCancelledException() : Exception("Cancelled.");

/// <summary>
/// An SSH connection forwarding a local port (127.0.0.1, picked by the system) to the profile's MySQL host and port,
/// as the SSH server sees them. Connections to the server then go to <see cref="LocalPort"/>. Logs in with the key file
/// (or the usual ~/.ssh keys) and then a password; host keys are remembered in known_hosts.json. If the SSH session
/// drops, <see cref="EnsureConnectedAsync"/> logs in again and forwards the same local port, so reconnects just work.
/// </summary>
public sealed class SshTunnel : IAsyncDisposable
{
    private readonly ConnectionInfo _info;
    private readonly HostKeyCheck _trust;
    private readonly string _remoteHost;
    private readonly uint _remotePort;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SshClient _client;
    private ForwardedPortLocal _forward;
    private bool _disposed;

    private SshTunnel(ConnectionInfo info, HostKeyCheck trust, string remoteHost, uint remotePort, SshClient client, ForwardedPortLocal forward)
    {
        _info = info;
        _trust = trust;
        _remoteHost = remoteHost;
        _remotePort = remotePort;
        _client = client;
        _forward = forward;
        LocalPort = (int)forward.BoundPort;
    }

    public const string LocalHost = "127.0.0.1";
    public int LocalPort { get; }
    public bool IsConnected => _client.IsConnected && _forward.IsStarted;

    /// <summary>The keyring account of the profile's SSH password or key passphrase (per profile: several profiles
    /// through one bastion don't share, or delete, each other's).</summary>
    public static string SecretKey(ConnectionProfile p) => $"ssh:{p.Id}";

    /// <summary>Opens the tunnel. <paramref name="savedSecret"/> is the keyring's SSH password/passphrase, if any;
    /// <paramref name="secretUsed"/> gets the one that worked (to save).</summary>
    public static async Task<SshTunnel> OpenAsync(ConnectionProfile p, string? savedSecret, ISshPrompts prompts,
        Action<string>? secretUsed, CancellationToken ct)
    {
        var (client, info, trust) = await LoginAsync(p, savedSecret, prompts, secretUsed, ct);
        return new SshTunnel(info, trust, p.Host, (uint)p.Port, client, StartForward(client, 0, p.Host, (uint)p.Port));
    }

    /// <summary>A login to run commands with (Server Logs, Options File, Startup / Shutdown), apart from any tunnel.</summary>
    public static async Task<Server.IShell> OpenShellAsync(ConnectionProfile p, string? savedSecret, ISshPrompts prompts, Action<string>? secretUsed, CancellationToken ct)
    {
        var (client, info, _) = await LoginAsync(p, savedSecret, prompts, secretUsed, ct);
        return new Shell(client, $"{info.Username}@{info.Host}");
    }

    private sealed class Shell(SshClient client, string name) : Server.IShell
    {
        public string Name => name;

        public async Task<Server.ShellResult> RunAsync(string command, byte[]? input, CancellationToken ct)
        {
            if (!client.IsConnected) await client.ConnectAsync(ct);
            // sh, whatever the login shell is
            using var cmd = client.CreateCommand("LC_ALL=C exec /bin/sh -c " + Server.ServerMachine.Quote(command));
            var running = cmd.ExecuteAsync(ct);
            await using (var stdin = cmd.CreateInputStream())
                if (input is not null) await stdin.WriteAsync(input, ct);
            using var output = new MemoryStream();
            await cmd.OutputStream.CopyToAsync(output, ct);
            await running;
            return new(cmd.ExitStatus ?? -1, output.ToArray(), cmd.Error);
        }

        public ValueTask DisposeAsync()
        {
            client.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<(SshClient Client, ConnectionInfo Info, HostKeyCheck Trust)> LoginAsync(ConnectionProfile p, string? savedSecret,
        ISshPrompts prompts, Action<string>? secretUsed, CancellationToken ct)
    {
        if (p.SshHost.Trim().Length == 0) throw new InvalidOperationException("The connection uses SSH but has no SSH host.");
        var user = p.SshUser.Trim().Length > 0 ? p.SshUser.Trim() : Environment.UserName;
        var secret = savedSecret;
        var trust = new HostKeyCheck(p, prompts);   // one answer for all attempts
        var askPassword = false;                    // the server turned the keys/password down: ask

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var (methods, keyNeedsPassphrase) = Methods(p, user, secret);
            if (keyNeedsPassphrase is not null)
            {
                // the key file is locked and we have no (right) passphrase
                secret = await prompts.PassphraseAsync(p, keyNeedsPassphrase, secret is not null) ?? throw new SshCancelledException();
                continue;
            }
            if (askPassword || methods.Count == 0)
            {
                secret = await prompts.PasswordAsync(p, askPassword) ?? throw new SshCancelledException();
                (methods, _) = Methods(p, user, secret);
            }

            var info = new ConnectionInfo(p.SshHost.Trim(), p.SshPort, user, [.. methods])
            {
                Timeout = TimeSpan.FromSeconds(Math.Max(5, p.ConnectTimeoutSeconds)),
            };
            SshClient client;
            try
            {
                client = await ConnectAsync(info, trust, ct);
            }
            catch (SshAuthenticationException) when (attempt < 3)
            {
                secret = null;
                askPassword = true;
                continue;
            }
            await trust.SaveIfNewAsync();
            if (secret is not null && secret != savedSecret) secretUsed?.Invoke(secret);
            return (client, info, trust);
        }
        throw new InvalidOperationException("SSH login failed.");
    }

    private static async Task<SshClient> ConnectAsync(ConnectionInfo info, HostKeyCheck trust, CancellationToken ct)
    {
        var client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
        string? hostKeyProblem = null;
        client.HostKeyReceived += (_, e) => e.CanTrust = trust.Check(e.HostKeyName, e.FingerPrintSHA256, out hostKeyProblem);
        try
        {
            await client.ConnectAsync(ct);
            return client;
        }
        catch (SshConnectionException) when (hostKeyProblem is not null)
        {
            client.Dispose();
            throw new InvalidOperationException(hostKeyProblem);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static ForwardedPortLocal StartForward(SshClient client, uint localPort, string host, uint port)
    {
        var forward = new ForwardedPortLocal(LocalHost, localPort, host, port);
        client.AddForwardedPort(forward);
        try
        {
            forward.Start();
            return forward;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Logs in again (same credentials, same local port) if the SSH session has dropped. Called before each
    /// new MySQL connection through the tunnel.</summary>
    public async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (IsConnected || _disposed) return;
        await _gate.WaitAsync(ct);
        try
        {
            if (IsConnected || _disposed) return;
            Close(_client, _forward);
            var client = await ConnectAsync(_info, _trust, ct);
            _forward = StartForward(client, (uint)LocalPort, _remoteHost, _remotePort);
            _client = client;
        }
        finally { _gate.Release(); }
    }

    private static void Close(SshClient client, ForwardedPortLocal forward)
    {
        try
        {
            if (forward.IsStarted) forward.Stop();
            if (client.IsConnected) client.Disconnect();
        }
        catch (Exception) { /* already gone */ }
        forward.Dispose();
        client.Dispose();
    }

    /// <summary>
    /// Ways to log in: the key file (or the default ~/.ssh keys when none is set), then the password. Returns the key
    /// file that needs a passphrase we don't have, if that's what's missing.
    /// </summary>
    private static (List<AuthenticationMethod> Methods, string? KeyNeedsPassphrase) Methods(ConnectionProfile p, string user, string? secret)
    {
        var methods = new List<AuthenticationMethod>();
        var keys = new List<IPrivateKeySource>();
        string? needsPassphrase = null;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var keyFiles = p.SshKeyFile.Trim().Length > 0
            ? [ExpandHome(p.SshKeyFile.Trim(), home)]
            : new[] { "id_ed25519", "id_ecdsa", "id_rsa" }.Select(k => Path.Combine(home, ".ssh", k)).Where(File.Exists).ToList();
        foreach (var file in keyFiles)
        {
            if (!File.Exists(file)) throw new FileNotFoundException($"SSH key file not found: {file}");
            try
            {
                keys.Add(new PrivateKeyFile(file));
            }
            catch (SshPassPhraseNullOrEmptyException)
            {
                var chosen = p.SshKeyFile.Trim().Length > 0;
                if (secret is null) { if (chosen) needsPassphrase ??= file; continue; }
                try { keys.Add(new PrivateKeyFile(file, secret)); }
                catch (SshException)
                {
                    // wrong passphrase: ask again for the chosen key; a default key with another passphrase is skipped
                    if (chosen) needsPassphrase ??= file;
                }
            }
        }
        if (keys.Count > 0) methods.Add(new PrivateKeyAuthenticationMethod(user, [.. keys]));
        if (secret is not null && needsPassphrase is null)
        {
            methods.Add(new PasswordAuthenticationMethod(user, secret));
            var kbd = new KeyboardInteractiveAuthenticationMethod(user);
            kbd.AuthenticationPrompt += (_, e) =>
            {
                foreach (var prompt in e.Prompts) prompt.Response = secret;
            };
            methods.Add(kbd);
        }
        return (methods, needsPassphrase);
    }

    private static string ExpandHome(string path, string home) =>
        path.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(home, path[2..]) : path;

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        Close(_client, _forward);
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Host keys we've accepted (known_hosts.json: "host:port" → "algorithm SHA256:…"). An unknown host is asked about;
    /// a host whose key has changed is refused (it may not be the server it claims to be).
    /// </summary>
    private sealed class HostKeyCheck(ConnectionProfile p, ISshPrompts prompts)
    {
        private static readonly string FilePath = Path.Combine(AppPaths.DataFolder, "known_hosts.json");
        private string? _newEntry;
        private string Host => $"{p.SshHost.Trim()}:{p.SshPort}";

        public bool Check(string algorithm, string fingerprint, out string? problem)
        {
            problem = null;
            var entry = $"{algorithm} SHA256:{fingerprint}";
            if (entry == _newEntry) return true;   // trusted on an earlier attempt
            var known = Load();
            if (known.TryGetValue(Host, out var saved))
            {
                if (saved == entry) return true;
                problem = $"The SSH host key of {Host} has changed (now {entry}, was {saved}). This can mean someone is " +
                          $"intercepting the connection. If the server was reinstalled, remove its line from {FilePath}.";
                return false;
            }
            // HostKeyReceived is raised on SSH.NET's own thread: waiting here for the answer is what it expects
            var ok = prompts.TrustHostKeyAsync(p, algorithm, "SHA256:" + fingerprint).GetAwaiter().GetResult();
            if (!ok)
            {
                problem = "The SSH host key wasn't trusted.";
                return false;
            }
            _newEntry = entry;
            return true;
        }

        public async Task SaveIfNewAsync()
        {
            if (_newEntry is null) return;
            var known = Load();
            known[Host] = _newEntry;
            Directory.CreateDirectory(AppPaths.DataFolder);
            await File.WriteAllTextAsync(FilePath, JsonSerializer.Serialize(known, new JsonSerializerOptions { WriteIndented = true }));
        }

        private static Dictionary<string, string> Load()
        {
            try
            {
                return File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? []
                    : [];
            }
            catch (JsonException) { return []; }
        }
    }
}
