using System.Xml.Linq;

namespace NideaSqlWorkbench.Core.Connections;

/// <summary>
/// Reads the connections saved by MySQL Workbench (connections.xml in its user folder) into profiles, and finds
/// passwords Workbench saved in the keyring (service "Mysql@host:port", account = user name).
/// </summary>
public static class WorkbenchImporter
{
    public sealed record Imported(ConnectionProfile Profile, string WorkbenchService);

    public static string DefaultPath =>
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MySQL", "Workbench", "connections.xml")
            : OperatingSystem.IsMacOS()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "MySQL", "Workbench", "connections.xml")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mysql", "workbench", "connections.xml");

    /// <summary>Where a server on this computer listens when the connection doesn't say.</summary>
    public static string DefaultSocket =>
        OperatingSystem.IsWindows() ? "MySQL"
        : new[] { "/run/mysqld/mysqld.sock", "/var/run/mysqld/mysqld.sock", "/var/lib/mysql/mysql.sock", "/tmp/mysql.sock" }.FirstOrDefault(File.Exists) ?? "/run/mysqld/mysqld.sock";

    public static List<Imported> Read(string path)
    {
        var doc = XDocument.Load(path);
        var result = new List<Imported>();
        foreach (var conn in doc.Descendants("value").Where(v => (string?)v.Attribute("struct-name") == "db.mgmt.Connection"))
        {
            var p = conn.Elements("value").FirstOrDefault(v => (string?)v.Attribute("key") == "parameterValues");
            if (p is null) continue;
            string Param(string key) => p.Elements("value").FirstOrDefault(v => (string?)v.Attribute("key") == key)?.Value ?? "";
            var driver = conn.Elements("link").FirstOrDefault(v => (string?)v.Attribute("key") == "driver")?.Value ?? "";
            var socket = driver.Contains("socket", StringComparison.OrdinalIgnoreCase);
            var ssh = driver.Contains("ssh", StringComparison.OrdinalIgnoreCase);

            var fullName = conn.Elements("value").FirstOrDefault(v => (string?)v.Attribute("key") == "name")?.Value ?? "Imported";
            var slash = fullName.IndexOf('/');
            var profile = new ConnectionProfile
            {
                Id = (string?)conn.Attribute("id") ?? Guid.NewGuid().ToString(),
                Name = slash > 0 ? fullName[(slash + 1)..] : fullName,
                Group = slash > 0 ? fullName[..slash] : "",
                Host = Param("hostName") is { Length: > 0 } h ? h : "127.0.0.1",
                Port = int.TryParse(Param("port"), out var port) ? port : 3306,
                Socket = !socket ? "" : Param("socket") is { Length: > 0 } sock ? sock : DefaultSocket,
                User = Param("userName"),
                DefaultSchema = Param("schema"),
                LastSchema = Param("DbSqlEditor:LastDefaultSchema"),
                SqlMode = Param("SQL_MODE"),
                SslCa = Param("sslCA"),
                SslCert = Param("sslCert"),
                SslKey = Param("sslKey"),
                LastServerVersion = Param("serverVersion"),
                Ssl = Param("useSSL") switch
                {
                    "0" => SslMode.None,
                    "2" => SslMode.Required,
                    "3" => SslMode.VerifyCA,
                    "4" => SslMode.VerifyFull,
                    _ => SslMode.Preferred,
                },
                UseSsh = ssh,
                SshHost = Param("sshHost") is { Length: > 0 } sh ? sh.Split(':')[0] : "",
                SshPort = Param("sshHost") is { } shp && shp.Contains(':') && int.TryParse(shp.Split(':')[1], out var sp) ? sp : 22,
                SshUser = Param("sshUserName"),
                SshKeyFile = Param("sshKeyFile"),
            };
            if (long.TryParse(Param("lastConnected"), out var unix) && unix > 0)
                profile.LastConnected = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
            result.Add(new Imported(profile, socket ? $"Mysql@local:{Param("socket")}" : $"Mysql@{profile.Host}:{profile.Port}"));
        }
        return result;
    }

    /// <summary>Copies Workbench's saved password for each profile into our keyring entry. Returns how many were found.</summary>
    public static async Task<int> CopyPasswordsAsync(IEnumerable<Imported> imported, ISecretStore secrets)
    {
        var found = 0;
        foreach (var item in imported)
        {
            var pw = await secrets.GetAsync(item.WorkbenchService, item.Profile.User);
            if (pw is null) continue;
            await secrets.SetAsync(SecretStores.AppService, item.Profile.SecretKey, pw, $"Nidea SQL Workbench: {item.Profile.Name}");
            found++;
        }
        return found;
    }
}
