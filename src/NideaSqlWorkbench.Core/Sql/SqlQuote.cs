using System.Globalization;
using System.Text;
using MySqlConnector;

namespace NideaSqlWorkbench.Core.Sql;

/// <summary>Quoting names and values for generated SQL.</summary>
public static class SqlQuote
{
    public static string Identifier(string name) => "`" + name.Replace("`", "``") + "`";

    public static string Qualified(string schema, string name) =>
        string.IsNullOrEmpty(schema) ? Identifier(name) : Identifier(schema) + "." + Identifier(name);

    /// <summary>The text of a quoted string token ('it''s' → it's), backslash escapes read the server's default way.</summary>
    public static string Unquote(string token)
    {
        if (token.Length < 2 || token[0] is not ('\'' or '"') || token[^1] != token[0]) return token;
        var sb = new System.Text.StringBuilder();
        for (var i = 1; i < token.Length - 1; i++)
        {
            if (token[i] == token[0]) i++;   // doubled
            else if (token[i] == '\\' && i + 1 < token.Length - 1)
            {
                i++;
                sb.Append(token[i] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0', 'b' => '\b', 'Z' => '\x1a', var c => c });
                continue;
            }
            sb.Append(token[i]);
        }
        return sb.ToString();
    }

    /// <summary>Quotes a name only if it needs it (reserved word, odd characters), for readable generated SQL.</summary>
    public static string IdentifierIfNeeded(string name)
    {
        if (name.Length == 0) return "``";
        var plain = name.All(SqlLexer.IsWordChar) && !name.All(char.IsAsciiDigit) && !SqlKeywords.Reserved.Contains(name);
        return plain ? name : Identifier(name);
    }

    /// <summary>
    /// A string literal that can't be broken out of whatever the session's sql_mode: a quote is doubled (''), never
    /// \', which under NO_BACKSLASH_ESCAPES ends the string and lets the rest of the value run as SQL. Newlines are
    /// written as they are. Only a backslash or NUL still needs escaping (and so still reads differently under
    /// NO_BACKSLASH_ESCAPES); <see cref="Literal"/> writes such values as hex instead, which reads the same everywhere.
    /// </summary>
    public static string String(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('\'');
        foreach (var c in value)
        {
            switch (c)
            {
                case '\'': sb.Append("''"); break;
                case '\\': sb.Append("\\\\"); break;
                case '\0': sb.Append("\\0"); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('\'');
        return sb.ToString();
    }

    /// <summary>
    /// A string as a dump writes it (mysqldump's escapes: one line per row). Only for files that set their own
    /// sql_mode first, as a dump's header does: under NO_BACKSLASH_ESCAPES these escapes don't hold.
    /// </summary>
    public static string DumpString(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('\'');
        foreach (var c in value)
        {
            switch (c)
            {
                case '\'': sb.Append("\\'"); break;
                case '\\': sb.Append("\\\\"); break;
                case '\0': sb.Append("\\0"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\x1a': sb.Append("\\Z"); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('\'');
        return sb.ToString();
    }

    /// <summary>
    /// A value as an SQL literal that means the same whatever the session's sql_mode (grid edits, imports, exported
    /// INSERTs): a string with a backslash or NUL in it is written as utf8mb4 hex, the rest as <see cref="String"/>.
    /// </summary>
    public static string Literal(object? value) => LiteralCore(value, StringOrHex);

    private static string StringOrHex(string s) => s.AsSpan().IndexOfAny('\\', '\0') >= 0
        ? "_utf8mb4 0x" + Convert.ToHexString(Encoding.UTF8.GetBytes(s))
        : String(s);

    /// <summary>A value as a dump writes it (see <see cref="DumpString"/>).</summary>
    public static string DumpLiteral(object? value) => LiteralCore(value, DumpString);

    private static string LiteralCore(object? value, Func<string, string> str) => value switch
    {
        SqlExpression e => e.Text,
        null or DBNull => "NULL",
        bool b => b ? "1" : "0",
        byte[] bytes => bytes.Length == 0 ? "''" : "0x" + Convert.ToHexString(bytes),
        string s => str(s),
        DateTime d => "'" + FormatDateTime(d) + "'",
        DateTimeOffset d => "'" + FormatDateTime(d.UtcDateTime) + "'",
        MySqlDateTime md => "'" + FormatDateTime(md) + "'",
        DateOnly d => "'" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "'",
        TimeSpan t => "'" + FormatTime(t) + "'",
        TimeOnly t => "'" + t.ToString("HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture).TrimEnd('.') + "'",
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        Guid g => "'" + g + "'",
        IFormattable f when IsInteger(value) => f.ToString(null, CultureInfo.InvariantCulture),
        _ => str(Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""),
    };

    private static bool IsInteger(object v) => v is sbyte or byte or short or ushort or int or uint or long or ulong;

    public static string FormatDateTime(DateTime d) =>
        d.ToString(d.Ticks % TimeSpan.TicksPerSecond == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);

    /// <summary>A server date/time as read with AllowZeroDateTime (zero dates such as 0000-00-00 kept as they are).</summary>
    public static string FormatDateTime(MySqlDateTime md) => md.IsValidDateTime
        ? FormatDateTime(md.GetDateTime())
        : $"{md.Year:0000}-{md.Month:00}-{md.Day:00} {md.Hour:00}:{md.Minute:00}:{md.Second:00}" + (md.Microsecond > 0 ? $".{md.Microsecond:000000}" : "");

    public static string FormatTime(TimeSpan t)
    {
        var neg = t < TimeSpan.Zero;
        if (neg) t = -t;
        var s = $"{(neg ? "-" : "")}{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        var frac = t.Ticks % TimeSpan.TicksPerSecond;
        return frac == 0 ? s : s + "." + (frac / 10).ToString("000000", CultureInfo.InvariantCulture);
    }
}
