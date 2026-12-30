using System.Text;
using System.Text.RegularExpressions;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Schema;

/// <summary>One named partition: Values is what goes in the brackets of LESS THAN / IN ("2020", "MAXVALUE", "1,2"); empty for HASH and KEY.</summary>
public sealed record PartitionDef(string Name, string Values, string Comment = "");

/// <summary>
/// A table's PARTITION BY clause. What the editor's boxes can't hold (system versioning, subpartitions with names…) is
/// kept as the text it is: <see cref="Parse"/> gives null and the clause is edited as text.
/// </summary>
public sealed partial record PartitionScheme
{
    /// <summary>RANGE, RANGE COLUMNS, LIST, LIST COLUMNS, HASH, LINEAR HASH, KEY, LINEAR KEY.</summary>
    public string Method { get; init; } = "";
    /// <summary>What's in the brackets after the method: an expression, or columns.</summary>
    public string Expression { get; init; } = "";
    /// <summary>PARTITIONS n (HASH and KEY without named partitions).</summary>
    public int Count { get; init; }
    public string SubMethod { get; init; } = "";
    public string SubExpression { get; init; } = "";
    public int SubCount { get; init; }
    public IReadOnlyList<PartitionDef> Partitions { get; init; } = [];

    public static readonly string[] Methods = ["RANGE", "RANGE COLUMNS", "LIST", "LIST COLUMNS", "HASH", "LINEAR HASH", "KEY", "LINEAR KEY"];
    public static readonly string[] SubMethods = ["", "HASH", "LINEAR HASH", "KEY", "LINEAR KEY"];

    public bool NeedsPartitions => Method.StartsWith("RANGE") || Method.StartsWith("LIST");

    /// <summary>The PARTITION BY clause of a SHOW CREATE TABLE, or "" if the table isn't partitioned.</summary>
    public static string ClauseOf(string createTable)
    {
        // on a line of its own after the table's options (line breaks in comments are written \n, so it can't be one)
        var m = ClauseStart().Match(createTable);
        if (!m.Success) return "";
        var text = createTable[m.Groups[1].Index..].Trim();
        return text.EndsWith("*/", StringComparison.Ordinal) ? text[..^2].TrimEnd() : text;
    }

    [GeneratedRegex(@"\n\)[^\n]*\n\s*(?:/\*!\d+ )?(PARTITION BY )")]
    private static partial Regex ClauseStart();

    public string ToSql()
    {
        var sb = new StringBuilder("PARTITION BY ").Append(Method).Append(" (").Append(Expression).Append(')');
        if (SubMethod.Length > 0)
        {
            sb.Append("\nSUBPARTITION BY ").Append(SubMethod).Append(" (").Append(SubExpression).Append(')');
            if (SubCount > 0) sb.Append("\nSUBPARTITIONS ").Append(SubCount);
        }
        if (Partitions.Count > 0) sb.Append("\n(").Append(string.Join(",\n ", Partitions.Select(PartitionSql))).Append(')');
        else if (Count > 0) sb.Append("\nPARTITIONS ").Append(Count);
        return sb.ToString();
    }

    private string PartitionSql(PartitionDef p)
    {
        var sb = new StringBuilder("PARTITION ").Append(SqlQuote.Identifier(p.Name));
        if (Method.StartsWith("RANGE")) sb.Append(" VALUES LESS THAN ").Append(p.Values.Trim().Equals("MAXVALUE", StringComparison.OrdinalIgnoreCase) ? "MAXVALUE" : $"({p.Values})");
        else if (Method.StartsWith("LIST"))
            sb.Append(p.Values.Trim().Equals("DEFAULT", StringComparison.OrdinalIgnoreCase) ? " DEFAULT" : $" VALUES IN ({p.Values})");
        if (p.Comment.Length > 0) sb.Append(" COMMENT = ").Append(SqlQuote.String(p.Comment));
        return sb.ToString();
    }

    /// <summary>Reads a clause as the server writes it; null if it has something this can't hold (checked by writing it back).</summary>
    public static PartitionScheme? Parse(string clause)
    {
        var tokens = SqlLexer.Tokenize(clause).Where(t => !t.IsTrivia).ToList();
        var i = 0;
        bool Word(string w) => i < tokens.Count && tokens[i].Kind == SqlTokenKind.Word && tokens[i].Span(clause).Equals(w, StringComparison.OrdinalIgnoreCase);
        bool Take(params string[] words)
        {
            var at = i;
            foreach (var w in words)
            {
                if (!Word(w)) { i = at; return false; }
                i++;
            }
            return true;
        }
        string? Method()
        {
            var words = new List<string>();
            while (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Word) words.Add(tokens[i++].Text(clause).ToUpperInvariant());
            return words.Count > 0 ? string.Join(' ', words) : null;
        }
        string? Brackets()
        {
            if (i >= tokens.Count || tokens[i].Kind != SqlTokenKind.OpenParen) return null;
            var start = tokens[i].End;
            for (var depth = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Kind == SqlTokenKind.OpenParen) depth++;
                else if (tokens[i].Kind == SqlTokenKind.CloseParen && --depth == 0) return clause[start..tokens[i++].Start].Trim();
            }
            return null;
        }
        int Number() => i < tokens.Count && tokens[i].Kind == SqlTokenKind.Number && int.TryParse(tokens[i].Span(clause), out var n) ? (i++, n).n : 0;
        void Equal() { if (i < tokens.Count && tokens[i].Span(clause) is "=") i++; }

        if (!Take("PARTITION", "BY") || Method() is not { } method || !Methods.Contains(method) || Brackets() is not { } expression) return null;
        var scheme = new PartitionScheme { Method = method, Expression = expression };
        if (Take("SUBPARTITION", "BY"))
        {
            if (Method() is not { } sub || Brackets() is not { } subExpression) return null;
            scheme = scheme with { SubMethod = sub, SubExpression = subExpression };
            if (Take("SUBPARTITIONS")) scheme = scheme with { SubCount = Number() };
        }
        if (Take("PARTITIONS")) scheme = scheme with { Count = Number() };
        if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.OpenParen)
        {
            i++;
            var list = new List<PartitionDef>();
            while (Take("PARTITION") && i < tokens.Count)
            {
                var name = tokens[i].Text(clause);
                if (tokens[i++].Kind == SqlTokenKind.QuotedIdentifier) name = name[1..^1].Replace("``", "`");
                var values = "";
                var comment = "";
                if (Take("VALUES", "LESS", "THAN")) values = Take("MAXVALUE") ? "MAXVALUE" : Brackets() ?? "";
                else if (Take("VALUES", "IN")) values = Brackets() ?? "";
                else if (Take("DEFAULT")) values = "DEFAULT";
                for (var more = true; more;)
                {
                    if (Take("ENGINE") || Take("STORAGE", "ENGINE")) { Equal(); i++; }
                    else if (Take("COMMENT") && i < tokens.Count)
                    {
                        Equal();
                        comment = SqlQuote.Unquote(tokens[i++].Text(clause));
                    }
                    else more = false;
                }
                list.Add(new PartitionDef(name, values, comment));
                if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Comma) i++;
            }
            scheme = scheme with { Partitions = list };
        }
        return Same(scheme.ToSql(), clause) ? scheme : null;
    }

    /// <summary>Whether two clauses mean the same: layout, quoting of names, the engine the server adds and capitals aside.</summary>
    public static bool Same(string a, string b) => Normal(a) == Normal(b);

    private static string Normal(string clause)
    {
        var sb = new StringBuilder();
        var tokens = SqlLexer.Tokenize(clause).Where(t => !t.IsTrivia).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            var text = tokens[i].Text(clause);
            if (tokens[i].Kind == SqlTokenKind.Word && text.Equals("ENGINE", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < tokens.Count && tokens[i + 1].Span(clause) is "=") i++;
                i++;
                continue;
            }
            sb.Append(tokens[i].Kind switch
            {
                SqlTokenKind.QuotedIdentifier => text[1..^1].ToUpperInvariant(),
                SqlTokenKind.String => "'" + SqlQuote.Unquote(text) + "'",
                _ => text.ToUpperInvariant(),
            }).Append(' ');
        }
        return sb.ToString();
    }

    /// <summary>
    /// The ALTER TABLE action (after the table's name) that turns one clause into another, or null if they're the same.
    /// Partitions added after the last one are just added. Anything else partitions the table again, which moves the
    /// rows: a partition taken off the list never takes its rows with it (the server refuses if they fit nowhere).
    /// </summary>
    public static string? Change(string old, string now)
    {
        if (Same(old, now)) return null;
        if (now.Trim().Length == 0) return "REMOVE PARTITIONING";
        if (old.Trim().Length > 0 && Parse(old) is { NeedsPartitions: true } o && Parse(now) is { } n && n.Partitions.Count > o.Partitions.Count &&
            Same((n with { Partitions = [.. n.Partitions.Take(o.Partitions.Count)] }).ToSql(), old))
            return $"ADD PARTITION ({string.Join(",\n ", n.Partitions.Skip(o.Partitions.Count).Select(n.PartitionSql))})";
        return now.Trim();
    }
}
