using System.Text.RegularExpressions;

namespace NideaSqlWorkbench.Core.Db;

/// <summary>
/// The server's product and version, read once on connect, and what that version can do. Code asks for a feature
/// (<see cref="UuidType"/>, <see cref="MultiEventTriggers"/>) rather than comparing numbers itself, so a new version
/// difference is one property here.
/// </summary>
/// <remarks>
/// Each "since" below was checked against real servers (podman, 10.11 / 11.8 / 12.3 / 13.0) where it matters for
/// the SQL the app writes.
/// </remarks>
public sealed partial class ServerInfo
{
    private ServerInfo(string raw, bool isMariaDb, Version version, string build)
    {
        Raw = raw;
        IsMariaDb = isMariaDb;
        Version = version;
        Build = build;
    }

    /// <summary>Not connected / unknown: every feature check says no.</summary>
    public static ServerInfo Unknown { get; } = new("", false, new Version(0, 0, 0), "");

    /// <summary>The version string as the server sent it (5.5.5-10.11.14-MariaDB-0ubuntu0.24.04.1).</summary>
    public string Raw { get; }
    public bool IsMariaDb { get; }
    /// <summary>The real version (10.11.14): MariaDB's "5.5.5-" handshake prefix and the build suffix removed.</summary>
    public Version Version { get; }
    /// <summary>What follows the version, if anything: 0ubuntu0.24.04.1, ubu2404, log.</summary>
    public string Build { get; }

    /// <summary>
    /// Reads a server version string. MariaDB 10+ sends "5.5.5-" first in the handshake (old MySQL clients and
    /// replicas read the first number as the major version and refused 10), so that's skipped.
    /// </summary>
    public static ServerInfo Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Unknown;
        var text = raw.Trim();
        var isMariaDb = text.Contains("MariaDB", StringComparison.OrdinalIgnoreCase);
        if (isMariaDb && text.StartsWith("5.5.5-", StringComparison.Ordinal)) text = text[6..];
        var m = VersionPattern().Match(text);
        if (!m.Success) return new ServerInfo(raw, isMariaDb, new Version(0, 0, 0), "");
        var version = new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
            m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
        var rest = text[(m.Index + m.Length)..].TrimStart('-');
        if (rest.StartsWith("MariaDB", StringComparison.OrdinalIgnoreCase)) rest = rest[7..].TrimStart('-');
        return new ServerInfo(raw, isMariaDb, version, rest);
    }

    [GeneratedRegex(@"(\d+)\.(\d+)(?:\.(\d+))?")]
    private static partial Regex VersionPattern();

    public bool IsKnown => Version.Major > 0;

    /// <summary>MariaDB at this version or later (false for MySQL: MariaDB version numbers mean nothing there).</summary>
    public bool MariaDbAtLeast(int major, int minor, int patch = 0) =>
        IsMariaDb && Version >= new Version(major, minor, patch);

    /// <summary>"MariaDB 10.11.14 (Ubuntu 24.04 package)": for the Output pane, status bar and Home.</summary>
    public string DisplayName
    {
        get
        {
            if (!IsKnown) return Raw;
            var name = $"{(IsMariaDb ? "MariaDB" : "MySQL")} {Version.ToString(3)}";
            var build = BuildDescription;
            return build.Length == 0 ? name : $"{name} ({build})";
        }
    }

    /// <summary>Where the server binary came from, when the suffix says: a distro package or MariaDB's own repository.</summary>
    public string BuildDescription
    {
        get
        {
            if (Build.Length == 0) return "";
            if (Regex.Match(Build, @"ubuntu[\d.]*?(\d{2}\.\d{2})") is { Success: true } u) return $"Ubuntu {u.Groups[1].Value} package";
            if (Regex.Match(Build, @"^ubu(\d{2})(\d{2})$") is { Success: true } r) return $"MariaDB repository, Ubuntu {r.Groups[1].Value}.{r.Groups[2].Value}";
            if (Regex.Match(Build, @"deb(\d+)") is { Success: true } d) return $"Debian {d.Groups[1].Value}";
            if (Regex.Match(Build, @"el(\d+)") is { Success: true } e) return $"RHEL {e.Groups[1].Value}";
            return Build == "log" ? "" : Build;
        }
    }

    // ---- features, by the MariaDB version that brought them ----

    /// <summary>INET6 column type.</summary>
    public bool Inet6Type => MariaDbAtLeast(10, 5);
    /// <summary>IGNORED / NOT IGNORED indexes (the table editor's Visible box).</summary>
    public bool IgnoredIndexes => MariaDbAtLeast(10, 6);
    /// <summary>UUID column type.</summary>
    public bool UuidType => MariaDbAtLeast(10, 7);
    /// <summary>INET4 column type.</summary>
    public bool Inet4Type => MariaDbAtLeast(10, 10);
    /// <summary>VECTOR(n) column type and VECTOR indexes. VECTOR is a reserved word from here.</summary>
    public bool VectorType => MariaDbAtLeast(11, 7);
    /// <summary>
    /// InnoDB's innodb_snapshot_isolation is on by default (off on 10.11): a REPEATABLE READ transaction that
    /// writes a row someone else changed after its snapshot fails with error 1020 instead of overwriting it.
    /// </summary>
    public bool SnapshotIsolationByDefault => MariaDbAtLeast(11, 6);
    /// <summary>XMLTYPE column type.</summary>
    public bool XmlType => MariaDbAtLeast(12, 3);
    /// <summary>
    /// One trigger for several events (BEFORE INSERT OR UPDATE): information_schema.TRIGGERS.EVENT_MANIPULATION
    /// and SHOW TRIGGERS then say "INSERT,UPDATE".
    /// </summary>
    public bool MultiEventTriggers => MariaDbAtLeast(12, 3);
    /// <summary>Foreign key names need only be unique within their table, not the whole schema.</summary>
    public bool ForeignKeyNamesPerTable => MariaDbAtLeast(12, 3);
    /// <summary>UPDATE ... RETURNING (INSERT/DELETE ... RETURNING are older): an UPDATE can give a result set.</summary>
    public bool UpdateReturning => MariaDbAtLeast(13, 0);
    /// <summary>information_schema.SYSTEM_VARIABLES has IS_DEPRECATED and DEPRECATED_REPLACEMENT.</summary>
    public bool VariableDeprecationInfo => MariaDbAtLeast(13, 0);

    /// <summary>Column types for the table editor's type list that this server has (the common ones plus newer types).</summary>
    public IReadOnlyList<string> ColumnTypes(IEnumerable<string> common)
    {
        var list = common.ToList();
        if (Inet6Type) list.Add("inet6");
        if (UuidType) list.Add("uuid");
        if (Inet4Type) list.Add("inet4");
        if (VectorType) list.Add("vector(1536)");
        if (XmlType) list.Add("xmltype");
        return list;
    }

    public override string ToString() => DisplayName;
}
