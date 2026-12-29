using System.Text;

namespace NideaSqlWorkbench.Core.Sql;

public static class SqlNames
{
    /// <summary>
    /// Removes `schema`. in front of names of that schema (MariaDB's SHOW CREATE VIEW qualifies everything), so a
    /// definition reads plainly and can be loaded into a schema of another name. Only quoted names followed by a dot.
    /// Where a table or alias has the schema's name too, `x`.`id` may be that table's column, and stays.
    /// </summary>
    public static string StripSchema(string sql, string schema)
    {
        var quoted = SqlQuote.Identifier(schema);
        var tokens = SqlLexer.Tokenize(sql);
        bool Is(int i, SqlTokenKind kind) => i >= 0 && i < tokens.Count && tokens[i].Kind == kind;
        bool IsName(int i) => Is(i, SqlTokenKind.QuotedIdentifier) && string.Equals(tokens[i].Text(sql), quoted, StringComparison.OrdinalIgnoreCase);
        var ambiguous = Enumerable.Range(0, tokens.Count).Any(i => IsName(i) && (Is(i - 1, SqlTokenKind.Dot) || !Is(i + 1, SqlTokenKind.Dot)));
        bool IsSchema(int i)
        {
            if (Is(i - 1, SqlTokenKind.Dot)) return false;   // the table in `schema`.`table`.`column`
            if (!ambiguous || Is(i + 3, SqlTokenKind.Dot) || Is(i + 3, SqlTokenKind.OpenParen)) return true;   // three parts, or a function
            // two parts: a table (or the view itself) after these words, else a column
            var before = i - 1;
            while (before >= 0 && (tokens[before].IsTrivia || tokens[before].Kind == SqlTokenKind.OpenParen)) before--;
            return Is(before, SqlTokenKind.Word) && tokens[before].Text(sql).ToUpperInvariant() is "FROM" or "JOIN" or "STRAIGHT_JOIN" or "VIEW";
        }
        var sb = new StringBuilder(sql.Length);
        var pos = 0;
        for (var i = 0; i < tokens.Count - 1; i++)
        {
            var t = tokens[i];
            if (IsName(i) && Is(i + 1, SqlTokenKind.Dot) && IsSchema(i))
            {
                sb.Append(sql, pos, t.Start - pos);
                pos = tokens[i + 1].End;
                i++;
            }
        }
        sb.Append(sql, pos, sql.Length - pos);
        return sb.ToString();
    }

    /// <summary>
    /// Points a CREATE TRIGGER at another schema: a schema in front of the trigger's own name or its ON table becomes
    /// <paramref name="targetSchema"/>. SHOW CREATE TRIGGER keeps the text as written, so a trigger created as
    /// `db`.`t_ai` ... ON `db`.`t` would otherwise be put back into db when a dump of it is loaded into a schema of
    /// another name. The body isn't touched (it's the user's code, and names there may mean that schema on purpose).
    /// Anything else, and an unqualified trigger, comes back unchanged. Handles a /*!50003 ... */ wrapper.
    /// </summary>
    public static string RetargetTrigger(string sql, string targetSchema)
    {
        var wrapped = System.Text.RegularExpressions.Regex.Match(sql, @"^(\s*/\*!\d{5}\s)(.*)(\*/\s*)$", System.Text.RegularExpressions.RegexOptions.Singleline);
        if (wrapped.Success)
            return wrapped.Groups[1].Value + RetargetTrigger(wrapped.Groups[2].Value, targetSchema) + wrapped.Groups[3].Value;

        var tokens = SqlLexer.Tokenize(sql).Where(t => !t.IsTrivia).ToList();
        bool IsWord(int i, string w) => i < tokens.Count && tokens[i].Kind == SqlTokenKind.Word && tokens[i].Text(sql).Equals(w, StringComparison.OrdinalIgnoreCase);
        bool IsName(int i) => i < tokens.Count && tokens[i].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier;
        if (!IsWord(0, "CREATE")) return sql;
        var at = -1;
        for (var i = 1; i < tokens.Count; i++)
        {
            if (IsWord(i, "TRIGGER")) { at = i; break; }
            if (tokens[i].Kind == SqlTokenKind.Word && ObjectWords.Contains(tokens[i].Text(sql))) return sql;   // another kind of object
        }
        if (at < 0) return sql;
        var schemas = new List<SqlToken>();
        var n = at + 1;
        while (IsWord(n, "IF") || IsWord(n, "NOT") || IsWord(n, "EXISTS")) n++;
        if (IsName(n) && n + 2 < tokens.Count && tokens[n + 1].Kind == SqlTokenKind.Dot && IsName(n + 2)) schemas.Add(tokens[n]);
        var on = tokens.FindIndex(n, t => t.Kind == SqlTokenKind.Word && t.Text(sql).Equals("ON", StringComparison.OrdinalIgnoreCase));
        if (on > 0 && IsName(on + 1) && on + 3 < tokens.Count && tokens[on + 2].Kind == SqlTokenKind.Dot && IsName(on + 3)) schemas.Add(tokens[on + 1]);
        var sb = new StringBuilder(sql);
        foreach (var t in schemas.OrderByDescending(t => t.Start))
            sb.Remove(t.Start, t.Length).Insert(t.Start, SqlQuote.Identifier(targetSchema));
        return sb.ToString();
    }

    private static readonly HashSet<string> ObjectWords = [with(StringComparer.OrdinalIgnoreCase), "VIEW", "PROCEDURE", "FUNCTION", "TRIGGER", "EVENT", "TABLE"];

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
