using System.Globalization;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Completion;

/// <summary>Hover popups: the name under the pointer looked up the way completion does, in the same schema cache.</summary>
public sealed partial class CompletionEngine
{
    /// <summary>Reads a page of the server's own help: null when it has none by that name.</summary>
    public Func<string, Task<string?>>? HelpPage { get; set; }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, HoverInfo?> _functionHelp = new(StringComparer.OrdinalIgnoreCase);

    // called without brackets
    private static readonly HashSet<string> BareFunctions = new(StringComparer.OrdinalIgnoreCase)
        { "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP", "CURRENT_USER", "UTC_DATE", "UTC_TIME", "UTC_TIMESTAMP" };

    /// <summary>What the name at <paramref name="offset"/> is; null when it's neither a built-in function (<paramref name="functions"/>)
    /// nor a name the schema knows (<paramref name="names"/>).</summary>
    public async Task<HoverResult?> DescribeAsync(string text, int offset, string? currentSchema, bool names = true, bool functions = true)
    {
        if (cache is null || offset < 0 || offset >= text.Length || char.IsWhiteSpace(text[offset])) return null;
        var a = SqlContextAnalyzer.Analyze(text, offset + 1);
        var start = a.PrefixStart;
        if (a.Context == CompletionContext.None || start > offset) return null;

        // the whole name (the analyzer stops at the caret), and what follows it
        var lineEnd = text.IndexOf('\n', offset);
        var tokens = SqlLexer.Tokenize(text, start, lineEnd < 0 ? text.Length : lineEnd, SqlLexState.Normal, out _);
        if (tokens.Count == 0 || tokens[0].Kind is not (SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)) return null;
        var token = tokens[0];
        var name = SqlContextAnalyzer.Unquote(token.Text(text));
        var next = tokens.Skip(1).Where(t => !t.IsTrivia).Select(t => (SqlTokenKind?)t.Kind).FirstOrDefault();
        if (token.Kind == SqlTokenKind.Word && a.Qualifier.Count == 0)
        {
            if (functions && IsFunctionCall(a, name, next == SqlTokenKind.OpenParen) && await DescribeFunctionAsync(name) is { } function)
                return new HoverResult(token.Start, token.Length, [function]);
            if (SqlKeywords.Reserved.Contains(token.Span(text))) return null;
        }
        if (!names) return null;

        var items = a.Qualifier.Count switch
        {
            0 when next == SqlTokenKind.Dot => await DescribeQualifierAsync(a, name, currentSchema),
            0 => await DescribeNameAsync(a, name, currentSchema, next == SqlTokenKind.OpenParen,
                token.Kind == SqlTokenKind.Word && SqlKeywords.Functions.Contains(name)),
            1 => await DescribeMemberAsync(a, a.Qualifier[0], name, currentSchema),
            2 => One(ColumnOf((await LoadAsync(a.Qualifier[0], default))?.FindTable(a.Qualifier[1]), name)),
            _ => [],
        };
        return items.Count == 0 ? null : new HoverResult(token.Start, token.Length, items);
    }

    private bool IsFunctionCall(SqlContextAnalyzer a, string name, bool bracket)
    {
        if (!bracket) return BareFunctions.Contains(name);
        // CHAR(10) as a type, IF (...) THEN as a statement, INSERT INTO date (...)
        if (a.Context is CompletionContext.DataType or CompletionContext.StatementStart || a.PreviousKeyword is "BEGIN" or "INTO") return false;
        return SqlKeywords.Functions.Contains(name) || Functions.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    private async Task<HoverInfo?> DescribeFunctionAsync(string name)
    {
        if (HelpPage is null) return null;
        if (_functionHelp.TryGetValue(name, out var known)) return known;
        name = name.ToUpperInvariant();
        FunctionHelp? help;
        try
        {
            help = await ReadHelpAsync(name);
            // "UCASE() is a synonym for UPPER()": say what that does too
            if (help?.SynonymOf(name) is { } other && await ReadHelpAsync(other) is { } same)
                help = new FunctionHelp(help.Signature, $"{help.Summary} {same.Summary}", help.Example.Length > 0 ? help.Example : same.Example);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }   // connection trouble: asked again next time
        return _functionHelp[name] = help is null ? null
            : new HoverInfo(help.Signature.Length > 0 ? help.Signature : name, "function", [], help.Summary, []) { Example = help.Example };
    }

    /// <summary>"INSERT Function" before "INSERT", which is about the statement.</summary>
    private async Task<FunctionHelp?> ReadHelpAsync(string function) =>
        await HelpPage!(function + " Function") is { } own ? FunctionHelp.Parse(function, own)
        : await HelpPage(function) is { } page ? FunctionHelp.Parse(function, page) : null;

    private static List<HoverInfo> One(HoverInfo? info) => info is null ? [] : [info];

    /// <summary>The name before a dot: a table or alias of the statement, else a schema, else a table.</summary>
    private async Task<List<HoverInfo>> DescribeQualifierAsync(SqlContextAnalyzer a, string name, string? currentSchema)
    {
        if (a.Context != CompletionContext.TableName && await TableInStatementAsync(a, name, currentSchema) is { } t) return [Table(t)];
        return One(Schema(name) ?? Table((await LoadAsync(currentSchema, default))?.FindTable(name)));
    }

    /// <summary>x.name: a column of table or alias x, else something in schema x.</summary>
    private async Task<List<HoverInfo>> DescribeMemberAsync(SqlContextAnalyzer a, string qualifier, string name, string? currentSchema)
    {
        var tablePosition = a.PreviousKeyword is "FROM" or "JOIN" or "STRAIGHT_JOIN" or "UPDATE" or "INTO" or "TABLE" or "CALL";
        if (!tablePosition)
        {
            var table = await TableInStatementAsync(a, qualifier, currentSchema);
            if (table is null && !IsInStatement(a, qualifier)) table = (await LoadAsync(currentSchema, default))?.FindTable(qualifier);
            if (ColumnOf(table, name) is { } column) return [column];
        }
        var schema = await LoadAsync(qualifier, default);
        return One(Table(schema?.FindTable(name)) ?? Routine(schema, name));
    }

    private async Task<List<HoverInfo>> DescribeNameAsync(SqlContextAnalyzer a, string name, string? currentSchema, bool call, bool builtIn)
    {
        var current = await LoadAsync(currentSchema, default);
        switch (a.Context)
        {
            case CompletionContext.SchemaName:
                return One(Schema(name));
            case CompletionContext.ProcedureName:
                return One(Routine(current, name));
            case CompletionContext.ColumnList:
                return a.InsertTable is { } insert ? One(ColumnOf(await ResolveTableAsync(insert, currentSchema, default), name)) : [];
            case CompletionContext.TableName when Table(current?.FindTable(name)) is { } named:
                return [named];
            case CompletionContext.TableName or CompletionContext.ColumnOrExpression or CompletionContext.AfterObject:
                break;
            default:
                return [];
        }
        if (call)   // the server's own functions aren't in the schema: a column called "date" isn't what DATE( means
            return builtIn ? [] : One(Routine(current, name) ?? Table(current?.FindTable(name)));

        // after a name comes an alias; elsewhere a column wins over a table called the same
        var afterName = a.Context == CompletionContext.AfterObject || a.PreviousKeyword == "AS";
        if (afterName && await TableInStatementAsync(a, name, currentSchema) is { } aliased) return [Table(aliased)];
        if (a.PreviousKeyword == "AS") return [];

        var columns = new List<HoverInfo>();
        var seen = new HashSet<TableInfo>();
        foreach (var r in a.Tables)
            if (await ResolveTableAsync(r, currentSchema, default) is { } info && seen.Add(info) && ColumnOf(info, name) is { } column)
                columns.Add(column);
        if (columns.Count > 0) return columns;
        if (await TableInStatementAsync(a, name, currentSchema) is { } table) return [Table(table)];
        // DROP VIEW x, DROP PROCEDURE x...
        return a.Tables.Count == 0 && a.Context == CompletionContext.AfterObject
            ? One(Table(current?.FindTable(name)) ?? Routine(current, name))
            : [];
    }

    private static bool IsInStatement(SqlContextAnalyzer a, string name) =>
        a.Tables.Any(t => t.VisibleName.Equals(name, StringComparison.OrdinalIgnoreCase));

    private async Task<TableInfo?> TableInStatementAsync(SqlContextAnalyzer a, string name, string? currentSchema)
    {
        var r = a.Tables.FirstOrDefault(t => t.VisibleName.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? a.Tables.FirstOrDefault(t => t.Table.Equals(name, StringComparison.OrdinalIgnoreCase));
        return r is null ? null : await ResolveTableAsync(r, currentSchema, default);
    }

    private HoverInfo? Schema(string name)
    {
        if (cache?.SchemaNames.FirstOrDefault(s => s.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } found) return null;
        // counts only when they're already known: not worth reading a whole schema for
        List<string> details = cache.TryGet(found) is { } s
            ? [$"{Count(s.BaseTables.Count(), "table")} · {Count(s.Views.Count(), "view")} · {Count(s.Routines.Count, "routine")}"]
            : [];
        return new HoverInfo(found, "schema", details, "", []);
    }

    private static string Count(int n, string what) => $"{n.ToString("N0", CultureInfo.CurrentCulture)} {what}{(n == 1 ? "" : "s")}";

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(t))]
    private static HoverInfo? Table(TableInfo? t)
    {
        if (t is null) return null;
        var isTable = t.Kind == TableKind.Table;
        var facts = new List<string>();
        if (isTable && t.Engine.Length > 0) facts.Add(t.Engine);
        if (isTable && t.Rows is { } rows) facts.Add($"about {rows.ToString("N0", CultureInfo.CurrentCulture)} row{(rows == 1 ? "" : "s")}");
        return new HoverInfo($"{t.Schema}.{t.Name}", t.Kind switch { TableKind.Table => "table", TableKind.Sequence => "sequence", _ => "view" },
            facts.Count > 0 ? [string.Join(" · ", facts)] : [], isTable ? t.Comment : "",   // a view's comment is only ever "VIEW"
            [.. t.Columns.Select(c => new HoverColumn(c.Name, c.ColumnType, c.IsPrimaryKey))]);
    }

    private static HoverInfo? ColumnOf(TableInfo? t, string name)
    {
        if (t?.Columns.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } c) return null;
        var facts = new List<string> { c.Nullable ? "nullable" : "NOT NULL" };
        if (c.Key switch { "PRI" => "primary key", "UNI" => "unique", "MUL" => "indexed", _ => null } is { } key) facts.Add(key);
        if (c.Default is { } d && !d.Equals("NULL", StringComparison.OrdinalIgnoreCase)) facts.Add($"default {(d.Length == 0 ? "''" : d)}");
        if (c.Extra.Length > 0) facts.Add(c.Extra.ToLowerInvariant());
        List<string> details = [string.Join(" · ", facts)];
        if (!string.IsNullOrEmpty(c.GenerationExpression)) details.Add("= " + c.GenerationExpression);
        return new HoverInfo($"{t.Name}.{c.Name}", c.ColumnType, details, c.Comment, []);
    }

    private static HoverInfo? Routine(SchemaInfo? s, string name)
    {
        if (s?.Routines.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } r) return null;
        return new HoverInfo($"{s.Name}.{r.Name}", r.IsFunction ? "function" : "procedure",
            r.IsFunction && r.Returns.Length > 0 ? [$"returns {r.Returns}"] : [], r.Comment, []);
    }
}
