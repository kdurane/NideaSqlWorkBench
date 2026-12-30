using System.Text.RegularExpressions;

namespace NideaSqlWorkbench.Core.Sql;

/// <summary>
/// How an account logs in, from SHOW CREATE USER. MariaDB accounts can have several ways (unix_socket OR
/// mysql_native_password), and "ALTER USER … IDENTIFIED BY" throws all of them away for one native password: changing
/// root's password that way ends the server's own passwordless logins. So a new password goes into the list instead.
/// </summary>
public static partial class AuthMethods
{
    public sealed record Method(string Plugin, string? Secret)
    {
        public bool TakesPassword => Plugin.ToLowerInvariant() is "mysql_native_password" or "mysql_old_password" or "ed25519" or "parsec" or "caching_sha2_password" or "sha256_password";
    }

    /// <summary>The methods in MariaDB's "IDENTIFIED VIA a USING '…' OR b"; empty if there's just a password (or none).</summary>
    public static List<Method> Parse(string createUser)
    {
        var via = Via().Match(createUser);
        if (!via.Success) return [];
        return [.. Entry().Matches(via.Groups[1].Value).Select(m => new Method(m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : null))];
    }

    /// <summary>True if the account can log in without a password: no method at all, or a password method with nothing set.</summary>
    public static bool IsPasswordless(string createUser)
    {
        if (createUser.Contains("IDENTIFIED BY", StringComparison.OrdinalIgnoreCase) || createUser.Contains("IDENTIFIED WITH", StringComparison.OrdinalIgnoreCase)) return false;
        var methods = Parse(createUser);
        return methods.Count == 0 || methods.Any(m => m.TakesPassword && m.Secret is null or "''");
    }

    /// <summary>The ALTER USER that sets a password and keeps the account's other ways in, and its password plugin.</summary>
    public static string SetPassword(string account, string createUser, string password)
    {
        var literal = SqlQuote.Literal(password);
        // a literal with a backslash comes as hex, which IDENTIFIED BY doesn't take
        if (!literal.StartsWith('\'')) literal = SqlQuote.String(password);
        var methods = Parse(createUser);
        if (methods.Count == 0 || methods is [{ Plugin: "mysql_native_password" }]) return $"ALTER USER {account} IDENTIFIED BY {literal}";
        if (!methods.Any(m => m.TakesPassword)) methods.Add(new Method("mysql_native_password", null));
        var parts = methods.Select(m => m.TakesPassword ? $"{m.Plugin} USING PASSWORD({literal})" : m.Plugin + (m.Secret is null ? "" : $" USING {m.Secret}"));
        return $"ALTER USER {account} IDENTIFIED VIA {string.Join(" OR ", parts)}";
    }

    [GeneratedRegex(@"\bIDENTIFIED\s+VIA\s+((?:\w+(?:\s+(?:USING|AS)\s+'(?:[^'\\]|\\.|'')*')?(?:\s+OR\s+)?)+)", RegexOptions.IgnoreCase)]
    private static partial Regex Via();

    [GeneratedRegex(@"(\w+)(?:\s+(?:USING|AS)\s+('(?:[^'\\]|\\.|'')*'))?(?:\s+OR\s+|\s*$)", RegexOptions.IgnoreCase)]
    private static partial Regex Entry();
}
