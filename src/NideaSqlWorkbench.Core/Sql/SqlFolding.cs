namespace NideaSqlWorkbench.Core.Sql;

/// <summary>A stretch of a script that can be folded away: [Start, End) is hidden, Title shown in its place.</summary>
public sealed record FoldRegion(int Start, int End, string Title);

/// <summary>Finds what can be folded in a script: statements, BEGIN…END and CASE…END blocks, brackets and comments of several lines.</summary>
public static class SqlFolding
{
    public static List<FoldRegion> Find(string text, bool backslashEscapes = true)
    {
        var regions = new List<FoldRegion>();
        void Add(int start, int end, string title)
        {
            if (end > start && text.AsSpan(start, end - start).Contains('\n')) regions.Add(new(start, end, title));
        }

        foreach (var s in SqlScript.Split(text, backslashEscapes))
        {
            var firstLine = text.IndexOf('\n', s.Start);
            if (firstLine < 0 || firstLine >= s.End) continue;
            if (text[firstLine - 1] == '\r') firstLine--;
            Add(firstLine, s.End, " …");
            Blocks(text, s, Add);
        }
        // two folds opened on one line share its marker: the outer one (listed first) is the one that shows
        return [.. regions.OrderBy(r => r.Start).ThenByDescending(r => r.End)];
    }

    private static void Blocks(string text, SqlStatement statement, Action<int, int, string> add)
    {
        var tokens = SqlLexer.Tokenize(text, statement.Start, statement.End, SqlLexState.Normal, out _);
        var code = tokens.Where(t => !t.IsTrivia).ToList();
        foreach (var c in tokens.Where(t => t.Kind == SqlTokenKind.BlockComment)) add(c.Start, c.End, "/* … */");

        var open = new Stack<(string What, int At)>();
        for (var i = 0; i < code.Count; i++)
        {
            var t = code[i];
            switch (t.Kind)
            {
                case SqlTokenKind.OpenParen:
                    open.Push(("(", t.End));
                    break;
                case SqlTokenKind.CloseParen when open.TryPeek(out var p) && p.What == "(":
                    open.Pop();
                    add(p.At, t.Start, "…");
                    break;
                case SqlTokenKind.Word:
                    var next = i + 1 < code.Count ? code[i + 1] : default;
                    if (Is(t, "BEGIN") && next.Length > 0 && next.Kind != SqlTokenKind.Semicolon && !Is(next, "WORK")) open.Push(("BEGIN", t.End));
                    else if (Is(t, "CASE") && !(i > 0 && Is(code[i - 1], "END"))) open.Push(("CASE", t.End));
                    else if (Is(t, "END") && !(next.Length > 0 && (Is(next, "IF") || Is(next, "WHILE") || Is(next, "LOOP") || Is(next, "REPEAT") || Is(next, "FOR"))))
                    {
                        // brackets left open inside the block close with it
                        while (open.TryPeek(out var x) && x.What == "(") open.Pop();
                        if (open.TryPop(out var b)) add(b.At, t.Start, " … ");
                    }
                    break;
            }
        }

        bool Is(SqlToken t, string word) => t.Kind == SqlTokenKind.Word && t.Span(text).Equals(word, StringComparison.OrdinalIgnoreCase);
    }
}
