using NideaSqlWorkbench.Core.Connections;
using MySqlConnector;

namespace NideaSqlWorkbench.Core.Db;

/// <summary>Builds connection strings from profiles.</summary>
public static class ConnectionFactory
{
    public static MySqlConnectionStringBuilder Build(ConnectionProfile p, string? password, string? database = null, string? hostOverride = null, int? portOverride = null)
    {
        var b = new MySqlConnectionStringBuilder
        {
            Server = hostOverride ?? p.Host,
            Port = (uint)(portOverride ?? p.Port),
            UserID = p.User,
            Password = password ?? "",
            Database = database ?? p.DefaultSchema,
            ConnectionTimeout = (uint)Math.Max(1, p.ConnectTimeoutSeconds),
            DefaultCommandTimeout = 0,          // no timeout: the user cancels
            AllowUserVariables = true,          // scripts use @vars
            AllowZeroDateTime = true,           // show 0000-00-00 as it is
            TreatTinyAsBoolean = false,         // show tinyint(1) as 0/1, like the server does
            GuidFormat = MySqlGuidFormat.None,  // char(36)/binary(16) stay text/bytes
            AllowLoadLocalInfile = p.AllowLocalInfile,   // off unless the profile asks: the server could read any of our files
            UseAffectedRows = true,             // "rows affected" like the mysql client, not "rows matched"
            Pooling = false,
            InteractiveSession = true,
            ApplicationName = "Nidea SQL Workbench",
            SslMode = p.Ssl switch
            {
                SslMode.None => MySqlSslMode.None,
                SslMode.Required => MySqlSslMode.Required,
                SslMode.VerifyCA => MySqlSslMode.VerifyCA,
                SslMode.VerifyFull => MySqlSslMode.VerifyFull,
                _ => MySqlSslMode.Preferred,
            },
        };
        if (p.UsesSocket && hostOverride is null)
        {
            if (OperatingSystem.IsWindows())
            {
                b.Server = ".";
                b.ConnectionProtocol = MySqlConnectionProtocol.NamedPipe;
                b.PipeName = p.Socket;
            }
            else
            {
                b.Server = p.Socket;
                b.ConnectionProtocol = MySqlConnectionProtocol.UnixSocket;
            }
        }
        if (p.SslCa.Length > 0) b.SslCa = p.SslCa;
        if (p.SslCert.Length > 0) b.SslCert = p.SslCert;
        if (p.SslKey.Length > 0) b.SslKey = p.SslKey;
        return b;
    }
}
