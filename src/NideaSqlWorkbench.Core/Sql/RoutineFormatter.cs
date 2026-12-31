using System.Text;

namespace NideaSqlWorkbench.Core.Sql;

/// <summary>
/// Lays out stored program bodies (procedures, functions, triggers, events) that are stored as one long line: each
/// statement on its own lines (through <see cref="SqlFormatter"/>), blocks indented — BEGIN … END, IF … THEN / ELSEIF /
/// ELSE / END IF, WHILE … DO, LOOP, REPEAT … UNTIL, CASE … WHEN … THEN (as a statement, not CASE in an expression).
/// </summary>
public static class RoutineFormatter
{
    private const string Indent = "    ";

    public static string Format(string sql, bool upperKeywords = true)
    {
        var laidOut = Layout(sql, upperKeywords);
        return SqlFormatter.SameCode(sql, laidOut) ? laidOut : sql;
    }

    private static string Layout(string sql, bool upperKeywords)
    {
        var tokens = SqlLexer.Tokenize(sql).Where(t => t.Kind != SqlTokenKind.Whitespace).ToList();
        var sb = new StringBuilder();
        var depth = 0;
        var statement = new List<SqlToken>();   // tokens of the statement being collected
        var atStart = true;                     // the next token starts a statement
        var parens = 0;
        var caseStatements = 0;                 // open CASE statements (their WHEN … THEN lines sit one level in)

        string K(string word) => upperKeywords ? word.ToUpperInvariant() : word.ToLowerInvariant();

        void Line(string text, int level)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(string.Concat(Enumerable.Repeat(Indent, Math.Max(0, level)))).Append(text);
        }

        // a condition on one line, unless a comment or string in it has line breaks that have to stay
        string Condition(string cond) =>
            cond.Contains('\n') ? SqlFormatter.CaseOnly(cond, upperKeywords) : SqlFormatter.Format(cond, upperKeywords).Replace("\n", " ");

        // a plain statement: through the SQL formatter, every line indented to the block
        void FlushStatement(bool withSemicolon)
        {
            if (statement.Count == 0) return;
            var raw = Join(sql, statement);
            var formatted = SqlFormatter.Format(raw, upperKeywords).TrimEnd();
            var formattedTokens = SqlLexer.Tokenize(formatted);
            // a ';' right after a line comment would be part of it
            if (withSemicolon) formatted += formattedTokens is [.., { Kind: SqlTokenKind.LineComment }] ? "\n;" : ";";
            var start = 0;
            foreach (var line in formatted.Split('\n'))
            {
                // the later lines of a string or block comment stay as they are: indenting would change the string
                if (formattedTokens.Any(t => t.Kind != SqlTokenKind.Whitespace && t.Start < start && start < t.End)) sb.Append('\n').Append(line);
                else Line(line, line.Length > 0 ? depth : 0);
                start += line.Length + 1;
            }
            statement.Clear();
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            var word = t.Kind == SqlTokenKind.Word ? t.Text(sql).ToUpperInvariant() : "";
            if (t.Kind == SqlTokenKind.OpenParen) parens++;
            if (t.Kind == SqlTokenKind.CloseParen) parens--;

            if (t.Kind is SqlTokenKind.LineComment or SqlTokenKind.BlockComment && statement.Count == 0)
            {
                Line(t.Text(sql).TrimEnd(), depth);
                continue;
            }

            if (parens == 0 && t.Kind == SqlTokenKind.Semicolon)
            {
                FlushStatement(withSemicolon: true);
                atStart = true;
                continue;
            }

            if (atStart && parens == 0 && t.Kind == SqlTokenKind.Word)
            {
                // label:  (lbl: BEGIN / lbl: LOOP …)
                var label = "";
                if (i + 1 < tokens.Count && tokens[i + 1].Kind == SqlTokenKind.Operator && tokens[i + 1].Text(sql) == ":" ||
                    i + 1 < tokens.Count && tokens[i + 1].Text(sql).StartsWith(':'))
                {
                    label = t.Text(sql) + ": ";
                    i++;
                    while (i + 1 < tokens.Count && tokens[i + 1].Kind is SqlTokenKind.LineComment or SqlTokenKind.BlockComment)
                        label += tokens[++i].Text(sql).TrimEnd() + "\n" + string.Concat(Enumerable.Repeat(Indent, depth));
                    if (i + 1 >= tokens.Count) break;
                    t = tokens[++i];
                    word = t.Kind == SqlTokenKind.Word ? t.Text(sql).ToUpperInvariant() : "";
                }

                switch (word)
                {
                    case "BEGIN" when !(i + 1 < tokens.Count && tokens[i + 1].Text(sql).ToUpperInvariant() is "WORK" or "TRANSACTION"):
                        if (i + 1 < tokens.Count && tokens[i + 1].Text(sql).Equals("NOT", StringComparison.OrdinalIgnoreCase))
                        {
                            // BEGIN NOT ATOMIC
                            Line(label + K("BEGIN NOT ATOMIC"), depth);
                            i += 2;
                        }
                        else Line(label + K("BEGIN"), depth);
                        depth++;
                        continue;
                    case "END":
                    {
                        var what = i + 1 < tokens.Count && tokens[i + 1].Kind == SqlTokenKind.Word &&
                                   tokens[i + 1].Text(sql).ToUpperInvariant() is "IF" or "LOOP" or "WHILE" or "REPEAT" or "CASE"
                            ? tokens[++i].Text(sql).ToUpperInvariant() : "";
                        if (what == "CASE") { caseStatements--; depth--; }
                        depth--;
                        var rest = new List<SqlToken>();
                        while (i + 1 < tokens.Count && tokens[i + 1].Kind is not (SqlTokenKind.Semicolon) && !(tokens[i + 1].Kind == SqlTokenKind.Word && IsBlockStart(tokens[i + 1].Text(sql))))
                            rest.Add(tokens[++i]);   // end label, or "$$"-style junk left by a delimiter
                        Line(K("END") + (what.Length > 0 ? " " + K(what) : "") + (rest.Count > 0 ? " " + Join(sql, rest) : "") +
                             (i + 1 < tokens.Count && tokens[i + 1].Kind == SqlTokenKind.Semicolon ? ";" : ""), depth);
                        if (i + 1 < tokens.Count && tokens[i + 1].Kind == SqlTokenKind.Semicolon) i++;
                        atStart = true;
                        continue;
                    }
                    case "IF" or "ELSEIF" or "WHILE":
                    {
                        if (word == "ELSEIF") depth--;
                        var cond = CollectUntil(tokens, ref i, sql, word == "WHILE" ? "DO" : "THEN");
                        Line(label + K(word) + " " + Condition(cond) + " " + K(word == "WHILE" ? "DO" : "THEN"), depth);
                        depth++;
                        continue;
                    }
                    case "ELSE":
                        Line(K("ELSE"), depth - 1);
                        continue;
                    case "LOOP" or "REPEAT":
                        Line(label + K(word), depth);
                        depth++;
                        continue;
                    case "UNTIL":
                    {
                        var cond = CollectUntil(tokens, ref i, sql, "END");
                        depth--;
                        Line(K("UNTIL") + " " + cond, depth);
                        i--;   // let END REPEAT be read as END
                        depth++;
                        continue;
                    }
                    case "CASE":
                    {
                        var subject = CollectUntil(tokens, ref i, sql, "WHEN");
                        Line(K("CASE") + (subject.Length > 0 ? " " + subject : ""), depth);
                        caseStatements++;
                        depth += 2;
                        i--;   // read WHEN next
                        continue;
                    }
                    case "WHEN" when caseStatements > 0:
                    {
                        var cond = CollectUntil(tokens, ref i, sql, "THEN");
                        Line(K("WHEN") + " " + cond + " " + K("THEN"), depth - 1);
                        continue;
                    }
                }
                if (label.Length > 0) statement.Add(t);
            }

            statement.Add(t);
            atStart = false;
        }
        FlushStatement(withSemicolon: false);
        return sb.ToString();
    }

    private static bool IsBlockStart(string w) => w.ToUpperInvariant() is "BEGIN" or "IF" or "WHILE" or "LOOP" or "REPEAT" or "CASE" or "DECLARE";

    /// <summary>Reads tokens after <paramref name="i"/> up to the keyword <paramref name="until"/> at paren depth 0; leaves i on it.</summary>
    private static string CollectUntil(List<SqlToken> tokens, ref int i, string sql, string until)
    {
        var parts = new List<SqlToken>();
        var depth = 0;
        while (i + 1 < tokens.Count)
        {
            var t = tokens[i + 1];
            if (t.Kind == SqlTokenKind.OpenParen) depth++;
            if (t.Kind == SqlTokenKind.CloseParen) depth--;
            if (depth == 0 && t.Kind == SqlTokenKind.Word && t.Text(sql).Equals(until, StringComparison.OrdinalIgnoreCase))
            {
                i++;
                break;
            }
            parts.Add(t);
            i++;
        }
        return Join(sql, parts);
    }

    /// <summary>
    /// Tokens back to text with single spaces, none around dots/inside parens where they'd look odd. A line comment
    /// keeps its line break, or what follows would become part of it.
    /// </summary>
    private static string Join(string sql, List<SqlToken> ts)
    {
        var sb = new StringBuilder();
        SqlToken? prev = null;
        foreach (var t in ts)
        {
            var glue = prev is null or { Kind: SqlTokenKind.LineComment } || t.Kind is SqlTokenKind.Comma or SqlTokenKind.CloseParen or SqlTokenKind.Dot or SqlTokenKind.Semicolon ||
                       prev.Value.Kind is SqlTokenKind.OpenParen or SqlTokenKind.Dot ||
                       t.Kind == SqlTokenKind.OpenParen && prev.Value.Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier && !SqlKeywords.Reserved.Contains(prev.Value.Span(sql));
            if (!glue) sb.Append(' ');
            sb.Append(t.Text(sql));
            if (t.Kind == SqlTokenKind.LineComment) sb.Append('\n');
            prev = t;
        }
        return sb.ToString();
    }
}
