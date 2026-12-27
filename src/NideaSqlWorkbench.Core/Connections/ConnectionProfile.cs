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

    [JsonIgnore]
    public string Summary => UseSsh ? $"{User}@{Host}:{Port} via SSH {SshHost}" : $"{User}@{Host}:{Port}";

    /// <summary>
    /// The keyring key for this connection's password: the server and user, so connections to the same account share
    /// it. Through SSH the host is as the SSH server sees it (usually 127.0.0.1:3306 for every server), so the SSH
    /// server is part of the key, or two tunnelled servers would overwrite each other's password.
    /// </summary>
    [JsonIgnore]
    public string SecretKey => UseSsh ? $"{SshUser}@{SshHost}:{SshPort}|{Host}:{Port}/{User}" : LegacySecretKey;

    /// <summary>The key used before SSH servers were part of it (read once, then saved under <see cref="SecretKey"/>).</summary>
    [JsonIgnore]
    public string LegacySecretKey => $"{Host}:{Port}/{User}";

    public ConnectionProfile Clone() => (ConnectionProfile)MemberwiseClone();
}
