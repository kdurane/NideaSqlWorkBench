using System.Text.RegularExpressions;

namespace NideaSqlWorkbench.Core.Sql;

/// <summary>
/// Building GRANT/REVOKE for schema privileges, and the forms MariaDB uses for grantees and schema names.
/// A schema name in a grant is a LIKE pattern: '_' and '%' are wildcards unless escaped with '\', so a grant picked
/// from the schema list is escaped (GRANT ON `my_db` would also cover `myXdb`). Grants read back from the server keep
/// the stored pattern, so they're revoked exactly as they are.
/// </summary>
public static partial class GrantSql
{
    /// <summary>The GRANTEE value in information_schema: 'user'@'host', with quotes inside left as they are.</summary>
    public static string Grantee(string user, string host) => $"'{user}'@'{host}'";

    /// <summary>The account as SQL: 'user'@'host' with the parts quoted.</summary>
    public static string Account(string user, string host) => $"{SqlQuote.String(user)}@{SqlQuote.String(host)}";

    /// <summary>A schema name as a grant pattern that matches only that schema.</summary>
    public static string EscapeSchema(string schema) =>
        schema.Replace("\\", "\\\\").Replace("_", "\\_").Replace("%", "\\%");

    /// <summary>True when the pattern has an unescaped '_' or '%' (it covers more than one name).</summary>
    public static bool IsWildcard(string pattern)
    {
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '\\') i++;
            else if (pattern[i] is '_' or '%') return true;
        }
        return false;
    }

    /// <summary>The pattern as a person reads it: the schema name, or the pattern marked as one.</summary>
    public static string DisplaySchema(string pattern)
    {
        if (IsWildcard(pattern)) return pattern + "  (pattern)";
        var sb = new System.Text.StringBuilder(pattern.Length);
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '\\' && i + 1 < pattern.Length) i++;
            sb.Append(pattern[i]);
        }
        return sb.ToString();
    }

    /// <summary>
    /// The statements that turn the current schema grants into the wanted ones, per schema pattern: only the difference,
    /// and grants before revokes. An account in use never loses, even for a moment, a privilege it is meant to keep (and
    /// if a statement fails part way, it has too much rather than nothing).
    /// "GRANT OPTION" in a set means WITH GRANT OPTION.
    /// </summary>
    public static List<string> SchemaChanges(string account, IReadOnlyDictionary<string, HashSet<string>> current,
        IReadOnlyDictionary<string, HashSet<string>> wanted)
    {
        var grants = new List<string>();
        var revokes = new List<string>();
        foreach (var pattern in current.Keys.Union(wanted.Keys))
            Changes($"{SqlQuote.Identifier(pattern)}.*", account, current.GetValueOrDefault(pattern) ?? [], wanted.GetValueOrDefault(pattern) ?? [], grants, revokes);
        return [.. grants, .. revokes];
    }

    /// <summary>The GRANT and REVOKE that take one object's privileges (<paramref name="on"/>: `db`.*, `db`.`table`...) from have to want.</summary>
    public static void Changes(string on, string account, IReadOnlySet<string> have, IReadOnlySet<string> want, List<string> grants, List<string> revokes)
    {
        const string option = "GRANT OPTION";
        var add = want.Where(p => !have.Contains(p) && p != option).ToList();
        var addOption = want.Contains(option) && !have.Contains(option);
        if (add.Count > 0 || addOption)
            grants.Add($"GRANT {(add.Count == 0 ? "USAGE" : string.Join(", ", add))} ON {on} TO {account}" + (addOption ? " WITH GRANT OPTION" : ""));
        var remove = have.Where(p => !want.Contains(p) && p != option).ToList();
        if (remove.Count > 0) revokes.Add($"REVOKE {string.Join(", ", remove)} ON {on} FROM {account}");
        if (have.Contains(option) && !want.Contains(option)) revokes.Add($"REVOKE GRANT OPTION ON {on} FROM {account}");
    }

    /// <summary>
    /// Whether SHOW GRANTS lines give any of these privileges on the whole schema (on *.* or a pattern matching it).
    /// </summary>
    public static bool Covers(IEnumerable<string> grants, string schema, params string[] privileges) => grants.Any(g =>
    {
        var m = GrantLine().Match(g);
        if (!m.Success) return false;
        var on = m.Groups[2].Value;
        if (on != "*" && !MatchesPattern(schema, on[1..^1].Replace("``", "`"))) return false;
        return m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries)
            .Any(p => p.Equals("ALL PRIVILEGES", StringComparison.OrdinalIgnoreCase) || privileges.Contains(p, StringComparer.OrdinalIgnoreCase));
    });

    [GeneratedRegex(@"^GRANT\s+(.+?)\s+ON\s+(\*|`(?:[^`]|``)+`)\.\*\s+TO\s", RegexOptions.IgnoreCase)]
    private static partial Regex GrantLine();

    /// <summary>A schema name against a grant's pattern ('_' and '%' wildcards, '\' before a literal one).</summary>
    private static bool MatchesPattern(string schema, string pattern)
    {
        var re = new System.Text.StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '\\' && i + 1 < pattern.Length) re.Append(Regex.Escape(pattern[++i].ToString()));
            else re.Append(pattern[i] switch { '_' => ".", '%' => ".*", var c => Regex.Escape(c.ToString()) });
        }
        return Regex.IsMatch(schema, re.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.Singleline);
    }

    public static string Grant(string pattern, IEnumerable<string> privileges, string account)
    {
        var privs = privileges.ToList();
        var withGrant = privs.Remove("GRANT OPTION");
        var list = privs.Count == 0 ? "USAGE" : string.Join(", ", privs);
        return $"GRANT {list} ON {SqlQuote.Identifier(pattern)}.* TO {account}" + (withGrant ? " WITH GRANT OPTION" : "");
    }
}
