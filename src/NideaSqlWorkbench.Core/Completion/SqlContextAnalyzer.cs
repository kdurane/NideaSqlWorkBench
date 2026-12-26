using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Completion;

/// <summary>What kind of name fits at the caret.</summary>
public enum CompletionContext
{
    StatementStart,   // first word: SELECT, INSERT...
    TableName,        // after FROM, JOIN, UPDATE, INTO...
    SchemaName,       // after USE, DATABASE
    ColumnOrExpression, // select list, WHERE, ON, SET, ORDER BY...
    ColumnList,       // INSERT INTO t ( | , GROUP BY in a column list
    QualifiedMember,  // after "x."
    ProcedureName,    // after CALL
    DataType,         // column definition in CREATE/ALTER TABLE
    Engine,           // ENGINE =
    Charset,          // CHARACTER SET / CHARSET
    Collation,        // COLLATE
    SystemVariable,   // @@
    UserVariable,     // @
    ShowWhat,         // SHOW |
    AfterObject,      // just after a name: AS, WHERE, JOIN...
    None,             // inside a string/comment
}

/// <summary>
/// Reads the statement around the caret (tokens only, no full parse, so it copes with half-typed SQL): which tables it
/// names (with aliases), what kind of name belongs at the caret, and the qualifier before a dot.
/// </summary>
public sealed class SqlContextAnalyzer
{
    public CompletionContext Context { get; private set; }
    public List<TableReference> Tables { get; } = [];
    /// <summary>Names before the caret's dot: "a." gives ["a"], "s.t." gives ["s","t"].</summary>
    public List<string> Qualifier { get; } = [];
    public string Prefix { get; private set; } = "";
    public int PrefixStart { get; private set; }
    /// <summary>The table an INSERT/REPLACE column list belongs to.</summary>
    public TableReference? InsertTable { get; private set; }
    public string? PreviousKeyword { get; private set; }

    private static readonly HashSet<string> TableKeywords = new(StringComparer.OrdinalIgnoreCase)
        { "FROM", "JOIN", "UPDATE", "INTO", "TABLE", "DESCRIBE", "DESC", "EXPLAIN", "TRUNCATE", "STRAIGHT_JOIN", "TABLES" };

    private static readonly HashSet<string> ClauseKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "WHERE", "ON", "AND", "OR", "NOT", "SET", "BY", "HAVING", "WHEN", "THEN", "ELSE", "CASE", "DISTINCT",
        "VALUES", "VALUE", "LIKE", "IN", "BETWEEN", "IS", "XOR", "RETURNING", "USING", "DIV", "MOD", "REGEXP", "RLIKE", "ALL",
        "ANY", "SOME", "EXISTS", "INTERVAL", "AS", "PARTITION", "OVER", "IF", "ELSEIF", "WHILE", "UNTIL", "RETURN", "DO",
    };

    // clause starts that end a FROM list
    private static readonly HashSet<string> FromEnders = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "GROUP", "ORDER", "HAVING", "LIMIT", "ON", "USING", "UNION", "EXCEPT", "INTERSECT", "SET", "WINDOW", "FOR",
        "LOCK", "INTO", "VALUES", "SELECT", "JOIN", "INNER", "LEFT", "RIGHT", "CROSS", "NATURAL", "FULL", "OUTER", "STRAIGHT_JOIN",
        "RETURNING", "PARTITION", "FORCE", "IGNORE", "USE", "WITH", "LATERAL", "AS",
    };

    public static SqlContextAnalyzer Analyze(string text, int caret)
    {
        var a = new SqlContextAnalyzer();
        a.Run(text, caret);
        return a;
    }

    private void Run(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var statement = FindStatement(text, caret, out var stmtStart);
        var localCaret = caret - stmtStart;
        var tokens = SqlLexer.Tokenize(statement);

        // the token the caret is in or touching
        var caretTokenIndex = -1;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Start < localCaret && localCaret <= t.End) { caretTokenIndex = i; break; }
            if (t.Start >= localCaret) break;
        }

        PrefixStart = caret;
        var beforeIndex = tokens.Count;   // tokens before this index are "before the prefix"
        for (var i = 0; i < tokens.Count; i++)
            if (tokens[i].Start >= localCaret) { beforeIndex = i; break; }

        if (caretTokenIndex >= 0)
        {
            var t = tokens[caretTokenIndex];
            switch (t.Kind)
            {
                case SqlTokenKind.LineComment or SqlTokenKind.BlockComment:
                case SqlTokenKind.String when localCaret < t.End || !IsClosedString(statement, t):
                    Context = CompletionContext.None;
                    CollectTables(statement, tokens);
                    return;
                case SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier:
                    Prefix = statement[t.Start..localCaret].TrimStart('`');
                    PrefixStart = stmtStart + t.Start;
                    beforeIndex = caretTokenIndex;
                    break;
                case SqlTokenKind.Variable:
                    Prefix = statement[t.Start..localCaret];
                    PrefixStart = stmtStart + t.Start;
                    Context = Prefix.StartsWith("@@") ? CompletionContext.SystemVariable : CompletionContext.UserVariable;
                    CollectTables(statement, tokens);
                    return;
                case SqlTokenKind.String:
                    // just after a closed string: not inside it
                    break;
                case SqlTokenKind.Operator when statement[t.Start..localCaret] == "@":
                    Prefix = "@";
                    PrefixStart = stmtStart + t.Start;
                    Context = CompletionContext.UserVariable;
                    return;
            }
        }

        CollectTables(statement, tokens);

        // significant tokens before the prefix
        var before = new List<SqlToken>();
        for (var i = 0; i < beforeIndex; i++)
            if (!tokens[i].IsTrivia) before.Add(tokens[i]);

        // qualifier chain: name . name . |
        var k = before.Count - 1;
        while (k >= 1 && before[k].Kind == SqlTokenKind.Dot && before[k - 1].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)
        {
            Qualifier.Insert(0, Unquote(before[k - 1].Text(statement)));
            k -= 2;
        }
        if (Qualifier.Count > 0)
        {
            Context = CompletionContext.QualifiedMember;
            // is this qualified name a table position? (FROM s.|) — record via PreviousKeyword
            PreviousKeyword = k >= 0 && before[k].Kind == SqlTokenKind.Word ? before[k].Text(statement).ToUpperInvariant() : null;
            return;
        }

        Context = Classify(statement, before);
    }

    private static bool IsClosedString(string s, SqlToken t) =>
        t.Length >= 2 && s[t.End - 1] == s[t.Start] && (t.Length == 2 || s[t.End - 2] != '\\');

    private CompletionContext Classify(string s, List<SqlToken> before)
    {
        if (before.Count == 0) return CompletionContext.StatementStart;
        var last = before[^1];
        var lastText = last.Text(s);
        var lastUpper = last.Kind == SqlTokenKind.Word ? lastText.ToUpperInvariant() : "";
        PreviousKeyword = lastUpper.Length > 0 && SqlKeywords.IsKeyword(lastText) ? lastUpper : null;

        if (last.Kind == SqlTokenKind.Semicolon) return CompletionContext.StatementStart;

        // data type position inside CREATE TABLE ( ... ) / ALTER TABLE ADD [COLUMN] name |
        if (IsColumnDefinitionType(s, before)) return CompletionContext.DataType;

        if (last.Kind == SqlTokenKind.Operator && lastText == "=" && before.Count >= 2)
        {
            var prev = before[^2].Text(s).ToUpperInvariant();
            if (prev == "ENGINE") return CompletionContext.Engine;
            if (prev is "CHARSET" or "SET" && before.Count >= 3 && before[^3].Text(s).Equals("CHARACTER", StringComparison.OrdinalIgnoreCase) || prev == "CHARSET")
                return CompletionContext.Charset;
            if (prev == "COLLATE") return CompletionContext.Collation;
        }

        switch (lastUpper)
        {
            case "USE" or "DATABASE" or "SCHEMA" or "DATABASES" when !IsCreateContext(s, before):
                return CompletionContext.SchemaName;
            case "CALL":
                return CompletionContext.ProcedureName;
            case "ENGINE":
                return CompletionContext.Engine;
            case "CHARSET":
                return CompletionContext.Charset;
            case "SET" when before.Count >= 2 && before[^2].Text(s).Equals("CHARACTER", StringComparison.OrdinalIgnoreCase):
                return CompletionContext.Charset;
            case "COLLATE":
                return CompletionContext.Collation;
            case "SHOW" when before.Count == 1:
                return CompletionContext.ShowWhat;
            case "FROM" or "IN" when before.Count >= 2 && IsShowStatement(s, before):
                return IsShowTablesLike(s, before) ? CompletionContext.SchemaName : CompletionContext.TableName;
        }

        if (lastUpper.Length > 0 && TableKeywords.Contains(lastUpper))
        {
            if (lastUpper == "INTO" && IsSelectInto(s, before)) return CompletionContext.UserVariable;
            return CompletionContext.TableName;
        }

        // INSERT INTO t ( |   or  INSERT INTO t (a, |
        if (InsertTable is not null && InColumnListOfInsert(s, before)) return CompletionContext.ColumnList;

        // comma inside a FROM list → another table
        if (last.Kind == SqlTokenKind.Comma && InFromList(s, before)) return CompletionContext.TableName;

        if (last.Kind is SqlTokenKind.Comma or SqlTokenKind.OpenParen or SqlTokenKind.Operator)
            return CompletionContext.ColumnOrExpression;

        if (lastUpper.Length > 0 && ClauseKeywords.Contains(lastUpper))
            return CompletionContext.ColumnOrExpression;

        // after a name / value / closing paren: keywords that can follow
        return CompletionContext.AfterObject;
    }

    private static bool IsCreateContext(string s, List<SqlToken> before) =>
        before.Count >= 2 && before[^2].Text(s).ToUpperInvariant() is "CREATE" or "IF" or "EXISTS" or "NOT";

    private static bool IsShowStatement(string s, List<SqlToken> before) =>
        before[0].Text(s).Equals("SHOW", StringComparison.OrdinalIgnoreCase);

    private static bool IsShowTablesLike(string s, List<SqlToken> before) =>
        before.Any(t => t.Kind == SqlTokenKind.Word && t.Text(s).ToUpperInvariant() is "TABLES" or "EVENTS" or "TRIGGERS");

    private static bool IsSelectInto(string s, List<SqlToken> before) =>
        before[0].Text(s).Equals("SELECT", StringComparison.OrdinalIgnoreCase);

    private bool InColumnListOfInsert(string s, List<SqlToken> before)
    {
        // walk back to the open paren at depth 0 relative to caret; the token before it must be the insert table name
        var depth = 0;
        for (var i = before.Count - 1; i >= 0; i--)
        {
            var t = before[i];
            if (t.Kind == SqlTokenKind.CloseParen) depth++;
            else if (t.Kind == SqlTokenKind.OpenParen)
            {
                if (depth == 0)
                {
                    if (i == 0) return false;
                    var prev = before[i - 1];
                    if (prev.Kind is not (SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)) return false;
                    if (!Unquote(prev.Text(s)).Equals(InsertTable!.Table, StringComparison.OrdinalIgnoreCase)) return false;
                    return true;
                }
                depth--;
            }
        }
        return false;
    }

    private static bool InFromList(string s, List<SqlToken> before)
    {
        var depth = 0;
        for (var i = before.Count - 1; i >= 0; i--)
        {
            var t = before[i];
            if (t.Kind == SqlTokenKind.CloseParen) { depth++; continue; }
            if (t.Kind == SqlTokenKind.OpenParen) { if (depth == 0) return false; depth--; continue; }
            if (depth > 0 || t.Kind != SqlTokenKind.Word) continue;
            var w = t.Text(s).ToUpperInvariant();
            if (w is "FROM" or "UPDATE") return true;
            if (w is "SELECT" or "WHERE" or "SET" or "ON" or "BY" or "HAVING" or "VALUES" or "USING" or "JOIN") return false;
        }
        return false;
    }

    private static bool IsColumnDefinitionType(string s, List<SqlToken> before)
    {
        if (before.Count < 2) return false;
        var last = before[^1];
        if (last.Kind is not (SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)) return false;
        if (last.Kind == SqlTokenKind.Word && SqlKeywords.Reserved.Contains(last.Span(s))) return false;
        var prev = before[^2];
        var prevText = prev.Text(s).ToUpperInvariant();
        // ALTER TABLE t ADD [COLUMN] name |, MODIFY [COLUMN] name |, CHANGE [COLUMN] old new |
        if (prevText is "COLUMN" or "ADD" or "MODIFY" && before.Any(t => t.Text(s).Equals("ALTER", StringComparison.OrdinalIgnoreCase)))
            return prevText != "ADD" || !SqlKeywords.IsKeyword(last.Span(s));
        if (before.Count >= 3 && before[^3].Text(s).ToUpperInvariant() is "CHANGE" or "COLUMN" &&
            before.Any(t => t.Text(s).Equals("CHANGE", StringComparison.OrdinalIgnoreCase)))
            return true;
        // CREATE TABLE t ( name |   or  , name |  at depth 1
        if (prev.Kind is not (SqlTokenKind.OpenParen or SqlTokenKind.Comma)) return false;
        if (!before.Take(3).Any(t => t.Text(s).Equals("CREATE", StringComparison.OrdinalIgnoreCase))) return false;
        var depth = 0;
        for (var i = before.Count - 2; i >= 0; i--)
        {
            var t = before[i];
            if (t.Kind == SqlTokenKind.CloseParen) depth++;
            else if (t.Kind == SqlTokenKind.OpenParen)
            {
                if (depth == 0)
                    return i >= 2 && before[i - 2].Text(s).Equals("TABLE", StringComparison.OrdinalIgnoreCase) ||
                           i >= 4 && before[i - 4].Text(s).Equals("TABLE", StringComparison.OrdinalIgnoreCase) && before[i - 2].Kind == SqlTokenKind.Dot;
                depth--;
            }
        }
        return false;
    }

    /// <summary>Finds every table reference in the statement (anywhere, any subquery), with aliases.</summary>
    private void CollectTables(string s, List<SqlToken> all)
    {
        var tokens = all.Where(t => !t.IsTrivia).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != SqlTokenKind.Word) continue;
            var w = tokens[i].Text(s).ToUpperInvariant();
            if (w is "FROM" or "JOIN" or "STRAIGHT_JOIN" or "UPDATE")
            {
                // FROM a, b c, (select ...) d
                var j = i + 1;
                while (j < tokens.Count)
                {
                    j = ReadTableRef(s, tokens, j, out var reference);
                    if (reference is not null) Tables.Add(reference);
                    if (w is not ("FROM" or "UPDATE")) break;
                    if (j < tokens.Count && tokens[j].Kind == SqlTokenKind.Comma) { j++; continue; }
                    break;
                }
            }
            else if (w is "INTO" or "TABLE" or "DESCRIBE" or "DESC" or "TRUNCATE")
            {
                if (w == "INTO" && i > 0 && tokens[0].Text(s).Equals("SELECT", StringComparison.OrdinalIgnoreCase)) continue;
                ReadTableRef(s, tokens, i + 1, out var reference);
                if (reference is null) continue;
                Tables.Add(reference);
                if (w == "INTO" && tokens[0].Text(s).ToUpperInvariant() is "INSERT" or "REPLACE")
                    InsertTable = reference;
            }
        }
    }

    /// <summary>Reads "[schema.]table [[AS] alias]" or "(subquery) [AS] alias" starting at <paramref name="i"/>; returns the index after it.</summary>
    private static int ReadTableRef(string s, List<SqlToken> t, int i, out TableReference? reference)
    {
        reference = null;
        if (i >= t.Count) return i;
        if (t[i].Kind == SqlTokenKind.OpenParen)
        {
            // derived table: skip to the matching paren
            var depth = 0;
            for (; i < t.Count; i++)
            {
                if (t[i].Kind == SqlTokenKind.OpenParen) depth++;
                else if (t[i].Kind == SqlTokenKind.CloseParen && --depth == 0) { i++; break; }
            }
            var alias = ReadAlias(s, t, ref i);
            if (alias is not null) reference = new TableReference(null, alias, alias, IsDerived: true);
            return i;
        }
        if (!IsName(s, t[i])) return i;
        string? schema = null;
        var name = Unquote(t[i].Text(s));
        i++;
        if (i + 1 < t.Count && t[i].Kind == SqlTokenKind.Dot && IsName(s, t[i + 1]))
        {
            schema = name;
            name = Unquote(t[i + 1].Text(s));
            i += 2;
        }
        else if (i < t.Count && t[i].Kind == SqlTokenKind.Dot)
        {
            // "schema." being typed: no table yet
            return i;
        }
        var a = ReadAlias(s, t, ref i);
        reference = new TableReference(schema, name, a);
        return i;
    }

    private static string? ReadAlias(string s, List<SqlToken> t, ref int i)
    {
        if (i < t.Count && t[i].Kind == SqlTokenKind.Word && t[i].Text(s).Equals("AS", StringComparison.OrdinalIgnoreCase)) i++;
        if (i < t.Count && IsName(s, t[i]) && !FromEnders.Contains(t[i].Text(s)) && !SqlKeywords.Reserved.Contains(t[i].Span(s)))
            return Unquote(t[i++].Text(s));
        if (i < t.Count && t[i].Kind == SqlTokenKind.QuotedIdentifier)
            return Unquote(t[i++].Text(s));
        return null;
    }

    private static bool IsName(string s, SqlToken t) =>
        t.Kind == SqlTokenKind.QuotedIdentifier || (t.Kind == SqlTokenKind.Word && !SqlKeywords.Reserved.Contains(t.Span(s)));

    public static string Unquote(string name) =>
        name.Length >= 2 && name[0] == '`' && name[^1] == '`' ? name[1..^1].Replace("``", "`") : name.TrimStart('`');

    /// <summary>The text of the statement around the caret, and where it starts.</summary>
    private static string FindStatement(string text, int caret, out int start)
    {
        // Only look at a window around the caret for big scripts: statements are split within it.
        const int window = 200_000;
        var from = Math.Max(0, caret - window);
        var to = Math.Min(text.Length, caret + window);
        var chunk = text[from..to];
        var statements = SqlScript.Split(chunk);
        var local = caret - from;
        foreach (var st in statements)
        {
            // in the statement, or after it with only blanks between (no delimiter yet)
            if (local >= st.Start && (local <= st.End || chunk.AsSpan(st.End, local - st.End).IsWhiteSpace()))
            {
                start = from + st.Start;
                return chunk[st.Start..Math.Max(st.End, local)];
            }
        }
        // after a delimiter: a new, empty statement starts after the last one
        var prevEnd = statements.Where(st => st.End <= local).Select(st => st.End).DefaultIfEmpty(0).Max();
        var begin = prevEnd;
        while (begin < local && !char.IsWhiteSpace(chunk[begin])) begin++;   // skip the delimiter itself
        start = from + begin;
        return chunk[begin..local];
    }
}
