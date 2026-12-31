using System.Text;

namespace NideaSqlWorkbench.Core.Sql;

/// <summary>
/// Lays SQL out readably: each main clause on its own line, select lists and AND/OR conditions one per line,
/// subqueries indented, keywords in upper (or lower) case. Comments and strings are kept as they are; DELIMITER
/// blocks (routine bodies) are left alone.
/// </summary>
public static class SqlFormatter
{
    private const string Indent = "    ";

    private static readonly HashSet<string> Clauses =
    [
        with(StringComparer.OrdinalIgnoreCase),
        "SELECT", "FROM", "WHERE", "HAVING", "LIMIT", "UNION", "EXCEPT", "INTERSECT", "VALUES", "SET", "RETURNING",
        "WINDOW", "INTO", "UPDATE", "DELETE", "INSERT", "REPLACE",
    ];

    private static readonly HashSet<string> JoinStarters = [with(StringComparer.OrdinalIgnoreCase), "JOIN", "INNER", "LEFT", "RIGHT", "CROSS", "NATURAL", "STRAIGHT_JOIN", "FULL"];

    public static string Format(string sql, bool upperKeywords = true)
    {
        // routine bodies with custom delimiters: don't touch
        if (sql.Contains("DELIMITER", StringComparison.OrdinalIgnoreCase)) return CaseOnly(sql, upperKeywords);
        var laidOut = Layout(sql, upperKeywords);
        return SameCode(sql, laidOut) ? laidOut : sql;
    }

    /// <summary>
    /// Whether only spacing and letter case differ. Checked on everything laid out, so that a mistake in the layout
    /// leaves the text as it was instead of changing what it does.
    /// </summary>
    internal static bool SameCode(string before, string after)
    {
        static IEnumerable<string> Code(string sql) => SqlLexer.Tokenize(sql).Where(t => t.Kind != SqlTokenKind.Whitespace)
            .Select(t => t.Kind == SqlTokenKind.Word ? t.Text(sql).ToUpperInvariant() : t.Text(sql).TrimEnd());
        return Code(before).SequenceEqual(Code(after));
    }

    private static string Layout(string sql, bool upperKeywords)
    {
        var tokens = SqlLexer.Tokenize(sql);
        var sb = new StringBuilder();
        var depth = 0;                       // indentation level
        var parens = new Stack<(bool Subquery, int Depth)>();
        var clause = "";                     // current clause at this level
        var lineStart = true;
        string? prevWord = null;
        string? prevPrevWord = null;   // the word before prevWord (prevWord isn't always the previous token)
        SqlToken? prev = null;

        void NewLine(int level)
        {
            TrimTrailingSpace(sb);
            if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');   // already on a new line after a comment
            for (var i = 0; i < level; i++) sb.Append(Indent);
            lineStart = true;
        }

        void Space()
        {
            if (!lineStart && sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '(' && sb[^1] != '\n') sb.Append(' ');
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            var text = t.Text(sql);
            switch (t.Kind)
            {
                case SqlTokenKind.Whitespace:
                    continue;
                case SqlTokenKind.LineComment:
                    Space();
                    sb.Append(text.TrimEnd());
                    NewLine(depth + (clause.Length > 0 ? 1 : 0));
                    prev = t;
                    continue;
                case SqlTokenKind.BlockComment or SqlTokenKind.VersionComment:
                    Space();
                    sb.Append(text);
                    lineStart = false;
                    prev = t;
                    continue;
                case SqlTokenKind.Semicolon:
                    TrimTrailingSpace(sb);
                    sb.Append(';');
                    NewLine(0);
                    sb.Append('\n');
                    depth = 0;
                    parens.Clear();
                    clause = "";
                    prevWord = null;
                    prev = t;
                    continue;
            }

            var upper = t.Kind == SqlTokenKind.Word ? text.ToUpperInvariant() : "";
            var isKeyword = t.Kind == SqlTokenKind.Word && SqlKeywords.IsKeyword(text) && !(prev is { Kind: SqlTokenKind.Dot });
            var isFunction = t.Kind == SqlTokenKind.Word && NextSignificant(tokens, i) is { Kind: SqlTokenKind.OpenParen } && SqlKeywords.Functions.Contains(text);
            var shown = isKeyword || isFunction ? (upperKeywords ? text.ToUpperInvariant() : text.ToLowerInvariant()) : text;

            if (t.Kind == SqlTokenKind.Word && isKeyword)
            {
                var isClause = Clauses.Contains(upper) && !(upper == "SET" && prevWord is "CHARACTER" or "CHARSET")
                               && !(upper is "REPLACE" or "INSERT" && NextSignificant(tokens, i) is { Kind: SqlTokenKind.OpenParen })
                               && !(upper == "INTO" && prevWord is "INSERT" or "REPLACE")
                               && !(upper == "FROM" && prevWord is "DELETE");
                var isGroupOrder = upper is "GROUP" or "ORDER" or "PARTITION" && NextWord(tokens, i, sql) == "BY" && clause != "OVER";
                var isJoin = JoinStarters.Contains(upper) && !(prevWord is not null && JoinStarters.Contains(prevWord)) && clause is "FROM" or "JOIN" or "ON";
                if (isClause || isGroupOrder || isJoin)
                {
                    if (sb.Length > 0) NewLine(depth);
                    sb.Append(shown);
                    lineStart = false;
                    clause = isJoin ? "JOIN" : isGroupOrder ? upper : upper;
                    prevWord = upper;
                    prev = t;
                    continue;
                }
                if (upper == "ON" && clause is "JOIN" or "FROM")
                {
                    NewLine(depth + 1);
                    sb.Append(shown);
                    lineStart = false;
                    clause = "ON";
                    prevWord = upper;
                    prev = t;
                    continue;
                }
                if (upper is "AND" or "OR" && clause is "WHERE" or "ON" or "HAVING" && prevWord != "BETWEEN" && !InBetween(tokens, i, sql))
                {
                    NewLine(depth + 1);
                    sb.Append(shown);
                    lineStart = false;
                    prevWord = upper;
                    prev = t;
                    continue;
                }
            }

            switch (t.Kind)
            {
                case SqlTokenKind.OpenParen:
                    {
                        var sub = NextWord(tokens, i, sql) is "SELECT" or "WITH";
                        var afterTableName = prevPrevWord is "INTO" or "TABLE" or "JOIN" or "FROM" or "UPDATE" or "EXISTS";
                        var callLike = prev is { Kind: SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier } pw &&
                                       !SqlKeywords.Reserved.Contains(pw.Span(sql)) || prev is { Kind: SqlTokenKind.Word } pf && SqlKeywords.Functions.Contains(pf.Span(sql));
                        if (prev is { Kind: SqlTokenKind.Word } pc && Clauses.Contains(pc.Text(sql))) callLike = false;   // VALUES (
                        if (!callLike || afterTableName) Space();
                        sb.Append('(');
                        lineStart = false;
                        parens.Push((sub, depth));
                        if (sub)
                        {
                            depth++;
                            clause = "";
                        }
                        break;
                    }
                case SqlTokenKind.CloseParen:
                    {
                        var (sub, d) = parens.Count > 0 ? parens.Pop() : (false, depth);
                        if (sub)
                        {
                            depth = d;
                            NewLine(depth);
                        }
                        TrimTrailingSpace(sb);
                        sb.Append(')');
                        lineStart = false;
                        if (sub) clause = "FROM";
                        break;
                    }
                case SqlTokenKind.Comma:
                    TrimTrailingSpace(sb);
                    sb.Append(',');
                    lineStart = false;
                    // one item per line in select lists, SET lists and GROUP/ORDER BY at this level
                    if ((parens.Count == 0 || parens.Peek().Subquery) && clause is "SELECT" or "SET" or "GROUP" or "ORDER" or "VALUES" or "RETURNING")
                        NewLine(depth + 1);
                    break;
                case SqlTokenKind.Dot:
                    TrimTrailingSpace(sb);
                    sb.Append('.');
                    lineStart = true;   // no space after
                    break;
                default:
                    if (prev is { Kind: SqlTokenKind.Dot }) { }
                    else if ((clause is "SELECT" or "SET" or "GROUP" or "ORDER" or "RETURNING" && prev is { Kind: SqlTokenKind.Word } p &&
                              Clauses.Contains(p.Text(sql)) || prevWord == "BY" && prev is { Kind: SqlTokenKind.Word } pb && pb.Text(sql).Equals("BY", StringComparison.OrdinalIgnoreCase) && clause is "GROUP" or "ORDER")
                             && HasListComma(tokens, i, sql))
                        NewLine(depth + 1);   // a list: one item per line; a single item stays on the clause's line
                    else Space();
                    sb.Append(shown);
                    lineStart = false;
                    break;
            }
            if (t.Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)
            {
                prevPrevWord = prev is { Kind: SqlTokenKind.Dot } ? prevPrevWord : prevWord;
                prevWord = t.Kind == SqlTokenKind.Word ? upper : "`";
            }
            prev = t;
        }
        TrimTrailingSpace(sb);
        return sb.ToString().TrimEnd('\n') + (sql.EndsWith('\n') ? "\n" : "");
    }

    /// <summary>Is there a comma at this level before the clause ends (so the clause holds a list)?</summary>
    private static bool HasListComma(List<SqlToken> tokens, int i, string sql)
    {
        var depth = 0;
        for (var j = i; j < tokens.Count; j++)
        {
            var t = tokens[j];
            switch (t.Kind)
            {
                case SqlTokenKind.OpenParen: depth++; break;
                case SqlTokenKind.CloseParen: if (--depth < 0) return false; break;
                case SqlTokenKind.Semicolon: return false;
                case SqlTokenKind.Comma when depth == 0: return true;
                case SqlTokenKind.Word when depth == 0:
                    var w = t.Text(sql).ToUpperInvariant();
                    if (Clauses.Contains(w) || w is "GROUP" or "ORDER" or "LIMIT" or "HAVING" or "UNION" or "JOIN" or "ON" or "INNER" or "LEFT" or "RIGHT") return false;
                    break;
            }
        }
        return false;
    }

    private static bool InBetween(List<SqlToken> tokens, int i, string sql)
    {
        // "x BETWEEN a AND b": the AND belongs to BETWEEN if BETWEEN came after the last AND/OR/WHERE
        for (var j = i - 1; j >= 0; j--)
        {
            if (tokens[j].Kind != SqlTokenKind.Word) continue;
            var w = tokens[j].Text(sql).ToUpperInvariant();
            if (w == "BETWEEN") return true;
            if (w is "AND" or "OR" or "WHERE" or "ON" or "HAVING") return false;
        }
        return false;
    }

    private static SqlToken? NextSignificant(List<SqlToken> tokens, int i)
    {
        for (var j = i + 1; j < tokens.Count; j++)
            if (!tokens[j].IsTrivia) return tokens[j];
        return null;
    }

    private static string? NextWord(List<SqlToken> tokens, int i, string sql) =>
        NextSignificant(tokens, i) is { Kind: SqlTokenKind.Word } t ? t.Text(sql).ToUpperInvariant() : null;

    private static void TrimTrailingSpace(StringBuilder sb)
    {
        while (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
    }

    /// <summary>Changes keyword case only (for scripts the formatter leaves alone).</summary>
    public static string CaseOnly(string sql, bool upper)
    {
        var sb = new StringBuilder(sql);
        SqlToken? prev = null;
        foreach (var t in SqlLexer.Tokenize(sql))
        {
            if (t.Kind == SqlTokenKind.Word && SqlKeywords.IsKeyword(t.Span(sql)) && prev is not { Kind: SqlTokenKind.Dot })
                for (var i = t.Start; i < t.End; i++) sb[i] = upper ? char.ToUpperInvariant(sql[i]) : char.ToLowerInvariant(sql[i]);
            if (!t.IsTrivia) prev = t;
        }
        return sb.ToString();
    }
}
