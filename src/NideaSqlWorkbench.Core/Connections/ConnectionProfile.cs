using System.Text.Json.Serialization;

namespace NideaSqlWorkbench.Core.Connections;

public enum SslMode { None, Preferred, Required, VerifyCA, VerifyFull }

/// <summary>A saved connection: where the server is and how to log in. The password is kept in the system keyring, never here.</summary>
public sealed class ConnectionProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "New Connection";
    /// <summary>Optional group the home screen files it under (Workbench's "Group/Name" names become this).</summary>
    public string Group { get; set; } = "";
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 3306;
    /// <summary>A Unix socket (or, on Windows, a named pipe) to connect through instead of <see cref="Host"/> and <see cref="Port"/>; empty: TCP.</summary>
    public string Socket { get; set; } = "";
    public string User { get; set; } = "root";
    public string DefaultSchema { get; set; } = "";
    public SslMode Ssl { get; set; } = SslMode.Preferred;
    public string SslCa { get; set; } = "";
    public string SslCert { get; set; } = "";
    public string SslKey { get; set; } = "";
    /// <summary>Remember the password in the keyring (otherwise asked on each connect).</summary>
    public bool SavePassword { get; set; } = true;
    public int ConnectTimeoutSeconds { get; set; } = 15;
    public string SqlMode { get; set; } = "";
    /// <summary>
    /// Let the server read client files (LOAD DATA LOCAL INFILE). Off by default: with it on, the server, or anyone who
    /// controls it, can ask for any file this user can read, in reply to any query.
    /// </summary>
    public bool AllowLocalInfile { get; set; }
    /// <summary>A live server: marked in red wherever it shows, and dangerous statements ask first.</summary>
    public bool IsProduction { get; set; }
    public string Notes { get; set; } = "";
    public DateTime? LastConnected { get; set; }
    public string LastServerVersion { get; set; } = "";
    /// <summary>The schema last used in the SQL editor, to reopen there.</summary>
    public string LastSchema { get; set; } = "";

    // SSH tunnel: Host/Port above are then as the SSH server sees them (often 127.0.0.1:3306)
    public bool UseSsh { get; set; }
    public string SshHost { get; set; } = "";
    public int SshPort { get; set; } = 22;
    public string SshUser { get; set; } = "";
    public string SshKeyFile { get; set; } = "";

    /// <summary>Use the SSH login for the server's log and options files and starting and stopping it, even without a tunnel.</summary>
    public bool SshForServer { get; set; }
    /// <summary>What starts, stops and reports on the server on its own computer (empty: systemctl … mariadb).</summary>
    public string StartCommand { get; set; } = "";
    public string StopCommand { get; set; } = "";
    public string StatusCommand { get; set; } = "";

    [JsonIgnore]
    public bool HasSshLogin => (UseSsh || SshForServer) && SshHost.Trim().Length > 0;

    [JsonIgnore]
    public bool UsesSocket => Socket.Length > 0 && !UseSsh;

    [JsonIgnore]
    public string Summary => UseSsh ? $"{User}@{Host}:{Port} via SSH {SshHost}" : UsesSocket ? $"{User}@{Socket}" : $"{User}@{Host}:{Port}";

    /// <summary>
    /// The keyring key for this connection's password: the server and user, so connections to the same account share
    /// it. Through SSH the host is as the SSH server sees it (usually 127.0.0.1:3306 for every server), so the SSH
    /// server is part of the key, or two tunnelled servers would overwrite each other's password.
    /// </summary>
    [JsonIgnore]
    public string SecretKey => UseSsh ? $"{SshUser}@{SshHost}:{SshPort}|{Host}:{Port}/{User}" : LegacySecretKey;

    /// <summary>The key used before SSH servers were part of it (read once, then saved under <see cref="SecretKey"/>).</summary>
    [JsonIgnore]
    public string LegacySecretKey => UsesSocket ? $"socket:{Socket}/{User}" : $"{Host}:{Port}/{User}";

    public ConnectionProfile Clone() => (ConnectionProfile)MemberwiseClone();
}
