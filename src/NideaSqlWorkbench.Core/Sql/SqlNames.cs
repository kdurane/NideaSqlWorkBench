using System.Text;

namespace NideaSqlWorkbench.Core.Sql;

public static class SqlNames
{
    /// <summary>
    /// Removes `schema`. in front of names of that schema (MariaDB's SHOW CREATE VIEW qualifies everything), so a
    /// definition reads plainly and can be loaded into a schema of another name. Only quoted names followed by a dot.
    /// </summary>
    public static string StripSchema(string sql, string schema)
    {
        var quoted = SqlQuote.Identifier(schema);
        var tokens = SqlLexer.Tokenize(sql);
        var sb = new StringBuilder(sql.Length);
        var pos = 0;
        for (var i = 0; i < tokens.Count - 1; i++)
        {
            var t = tokens[i];
            if (t.Kind == SqlTokenKind.QuotedIdentifier && tokens[i + 1].Kind == SqlTokenKind.Dot &&
                string.Equals(t.Text(sql), quoted, StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(sql, pos, t.Start - pos);
                pos = tokens[i + 1].End;
                i++;
            }
        }
        sb.Append(sql, pos, sql.Length - pos);
        return sb.ToString();
    }

    private static readonly HashSet<string> ObjectWords = new(StringComparer.OrdinalIgnoreCase)
        { "VIEW", "PROCEDURE", "FUNCTION", "TRIGGER", "EVENT", "TABLE" };

    /// <summary>
    /// Removes the "DEFINER=user@host" clause from a CREATE statement's header, so it loads on a server without that
    /// account (the object is then owned by whoever loads it). SQL SECURITY DEFINER is left alone.
    /// </summary>
    public static string StripDefiner(string sql)
    {
        var tokens = SqlLexer.Tokenize(sql);
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind != SqlTokenKind.Word) continue;
            var word = t.Text(sql);
            if (ObjectWords.Contains(word)) return sql;   // past the header: no definer
            if (!word.Equals("DEFINER", StringComparison.OrdinalIgnoreCase)) continue;

            var j = i + 1;
            while (j < tokens.Count && tokens[j].IsTrivia) j++;
            if (j >= tokens.Count || tokens[j].Text(sql) != "=") continue;   // SQL SECURITY DEFINER
            j++;
            while (j < tokens.Count && tokens[j].IsTrivia) j++;
            if (j >= tokens.Count) return sql;
            // the account is the run of tokens with no space between: `u`@`h`, 'u'@'h', u@h, CURRENT_USER(), …
            var end = j;
            while (end + 1 < tokens.Count && !tokens[end + 1].IsTrivia && tokens[end + 1].Start == tokens[end].End) end++;
            var stop = tokens[end].End;
            while (stop < sql.Length && sql[stop] is ' ' or '\t') stop++;
            return string.Concat(sql.AsSpan(0, t.Start), sql.AsSpan(stop));
        }
        return sql;
    }
}
