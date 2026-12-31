using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Completion;

/// <summary>Completion options the editor can change.</summary>
public sealed class CompletionOptions
{
    public bool UpperCaseKeywords { get; set; } = true;
}

/// <summary>
/// Suggestions for the caret in an SQL editor: keywords, schemas, tables, columns of the tables in the statement (by
/// name or alias), functions, procedures, types, engines, variables — chosen by <see cref="SqlContextAnalyzer"/>.
/// Schema details come from the connection's <see cref="SchemaCache"/> (loaded on first need).
/// </summary>
public sealed partial class CompletionEngine(SchemaCache? cache, CompletionOptions? options = null)
{
    private readonly CompletionOptions _options = options ?? new CompletionOptions();

    /// <summary>Extra lists the app can fill once per connection (SHOW VARIABLES, ENGINES...).</summary>
    public IReadOnlyList<string> SystemVariables { get; set; } = [];
    public IReadOnlyList<string> Engines { get; set; } = ["InnoDB", "Aria", "MyISAM", "MEMORY", "CSV", "ARCHIVE", "SEQUENCE"];
    public IReadOnlyList<string> Charsets { get; set; } = ["utf8mb4", "utf8mb3", "latin1", "ascii", "binary"];
    public IReadOnlyList<string> Collations { get; set; } = ["utf8mb4_general_ci", "utf8mb4_unicode_ci", "utf8mb4_uca1400_ai_ci", "utf8mb4_bin"];
    /// <summary>Function names offered: the common ones, plus this server's own list (newer functions) once read.</summary>
    public IReadOnlyList<string> Functions { get; set; } = SqlKeywords.CommonFunctions;

    private static readonly string[] StatementStarts =
    [
        "SELECT", "INSERT INTO", "UPDATE", "DELETE FROM", "REPLACE INTO", "CREATE", "ALTER", "DROP", "SHOW", "USE", "WITH",
        "SET", "CALL", "EXPLAIN", "DESCRIBE", "TRUNCATE TABLE", "RENAME TABLE", "GRANT", "REVOKE", "BEGIN", "START TRANSACTION",
        "COMMIT", "ROLLBACK", "LOCK TABLES", "UNLOCK TABLES", "ANALYZE TABLE", "OPTIMIZE TABLE", "CHECK TABLE", "REPAIR TABLE",
        "FLUSH", "KILL", "LOAD DATA", "PREPARE", "EXECUTE", "DEALLOCATE PREPARE", "DECLARE", "DELIMITER", "HANDLER", "DO",
        "CREATE TABLE", "CREATE VIEW", "CREATE PROCEDURE", "CREATE FUNCTION", "CREATE TRIGGER", "CREATE EVENT", "CREATE INDEX",
        "CREATE DATABASE", "CREATE USER", "CREATE SEQUENCE", "CREATE OR REPLACE", "ALTER TABLE", "ALTER USER", "DROP TABLE",
        "DROP VIEW", "DROP DATABASE", "DROP PROCEDURE", "DROP FUNCTION", "DROP TRIGGER", "DROP INDEX", "DROP USER",
    ];

    private static readonly string[] ShowWhat =
    [
        "DATABASES", "TABLES", "FULL TABLES", "COLUMNS FROM", "FULL COLUMNS FROM", "INDEX FROM", "CREATE TABLE", "CREATE VIEW",
        "CREATE PROCEDURE", "CREATE FUNCTION", "CREATE TRIGGER", "CREATE EVENT", "CREATE DATABASE", "CREATE USER", "PROCESSLIST",
        "FULL PROCESSLIST", "VARIABLES", "GLOBAL VARIABLES", "SESSION VARIABLES", "STATUS", "GLOBAL STATUS", "TABLE STATUS",
        "GRANTS", "GRANTS FOR", "WARNINGS", "ERRORS", "ENGINES", "ENGINE INNODB STATUS", "PLUGINS", "TRIGGERS", "EVENTS",
        "PROCEDURE STATUS", "FUNCTION STATUS", "CHARACTER SET", "COLLATION", "PRIVILEGES", "BINARY LOGS", "MASTER STATUS",
        "SLAVE STATUS", "REPLICA STATUS", "OPEN TABLES", "PROFILES", "EXPLAIN",
    ];

    // keywords likely after a table/column/expression
    private static readonly string[] Followers =
    [
        "AS", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "IS NULL", "IS NOT NULL", "LIKE", "BETWEEN", "JOIN", "INNER JOIN",
        "LEFT JOIN", "RIGHT JOIN", "CROSS JOIN", "ON", "USING", "GROUP BY", "ORDER BY", "HAVING", "LIMIT", "OFFSET", "UNION",
        "UNION ALL", "ASC", "DESC", "SET", "VALUES", "DESC", "WITH ROLLUP", "FOR UPDATE", "LOCK IN SHARE MODE", "INTO",
        "WINDOW", "OVER", "PARTITION BY", "RETURNING", "THEN", "ELSE", "END", "WHEN", "COLLATE", "DEFAULT", "NULL",
        "NOT NULL", "AUTO_INCREMENT", "PRIMARY KEY", "UNIQUE", "COMMENT", "CHARACTER SET", "ENGINE", "IF NOT EXISTS", "IF EXISTS",
    ];

    public async Task<CompletionResult> CompleteAsync(string text, int caret, string? currentSchema, CancellationToken ct = default)
    {
        var a = SqlContextAnalyzer.Analyze(text, caret);
        var items = new List<CompletionItem>();
        var replaceLength = caret - a.PrefixStart;

        switch (a.Context)
        {
            case CompletionContext.None:
                break;
            case CompletionContext.StatementStart:
                items.AddRange(StatementStarts.Select(k => Keyword(k, 0)));
                break;
            case CompletionContext.ShowWhat:
                items.AddRange(ShowWhat.Select(k => Keyword(k, 0)));
                break;
            case CompletionContext.SchemaName:
                AddSchemas(items, 0);
                break;
            case CompletionContext.TableName:
                await AddTablesAsync(items, currentSchema, 0, ct);
                AddSchemas(items, 2);
                break;
            case CompletionContext.ProcedureName:
                if (await LoadAsync(currentSchema, ct) is { } ps)
                    items.AddRange(ps.Routines.Where(r => !r.IsFunction).Select(r => Item(r.Name, CompletionKind.Procedure, "procedure", 0)));
                AddSchemas(items, 2);
                break;
            case CompletionContext.QualifiedMember:
                await AddQualifiedAsync(items, a, currentSchema, ct);
                break;
            case CompletionContext.ColumnList:
                if (a.InsertTable is { } ins && await ResolveTableAsync(ins, currentSchema, ct) is { } it)
                    items.AddRange(it.Columns.Select(c => Item(c.Name, CompletionKind.Column, c.ColumnType, 0)));
                break;
            case CompletionContext.ColumnOrExpression:
                await AddColumnsAsync(items, a, currentSchema, 0, ct);
                items.AddRange(a.Tables.Select(t => Item(t.VisibleName, t.Alias is null ? CompletionKind.Table : CompletionKind.Alias,
                    t.Alias is null ? "table" : $"alias of {t.Table}", 1)));
                items.AddRange(Functions.Select(f => new CompletionItem(f, CompletionKind.Function, Case(f) + "(", "function", 2)));
                items.AddRange(new[] { "DISTINCT", "CASE", "WHEN", "NULL", "NOT", "EXISTS", "TRUE", "FALSE", "INTERVAL", "AND", "OR", "IN",
                    "LIKE", "IS", "BETWEEN", "FROM", "AS" }.Select(k => Keyword(k, 3)));
                if (a.Tables.Count == 0) await AddTablesAsync(items, currentSchema, 4, ct);
                break;
            case CompletionContext.DataType:
                items.AddRange(SqlKeywords.DataTypes.Words.Order().Select(d => new CompletionItem(d, CompletionKind.DataType, Case(d), "type", 0)));
                break;
            case CompletionContext.Engine:
                items.AddRange(Engines.Select(e => Item(e, CompletionKind.Engine, "engine", 0, quote: false)));
                break;
            case CompletionContext.Charset:
                items.AddRange(Charsets.Select(e => Item(e, CompletionKind.Charset, "character set", 0, quote: false)));
                break;
            case CompletionContext.Collation:
                items.AddRange(Collations.Select(e => Item(e, CompletionKind.Collation, "collation", 0, quote: false)));
                break;
            case CompletionContext.SystemVariable:
                items.AddRange(SystemVariables.Select(v => new CompletionItem("@@" + v, CompletionKind.Variable, "@@" + v, "system variable", 0)));
                break;
            case CompletionContext.UserVariable:
                items.AddRange(UserVariables(text).Select(v => new CompletionItem(v, CompletionKind.Variable, v, "user variable", 0)));
                break;
            case CompletionContext.AfterObject:
                items.AddRange(Followers.Distinct().Select(k => Keyword(k, 0)));
                await AddColumnsAsync(items, a, currentSchema, 1, ct);
                items.AddRange(SqlKeywords.AllKeywords.Select(k => Keyword(k, 5)));
                break;
        }

        // de-duplicate by label (keep the best rank), keep the analyzer's order within a rank
        var result = items.GroupBy(i => i.Label, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.MinBy(i => i.Priority)!)
            .OrderBy(i => i.Priority).ThenBy(i => i.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new CompletionResult(result, a.PrefixStart, replaceLength, a.Prefix);
    }

    private CompletionItem Keyword(string k, int priority) => new(k, CompletionKind.Keyword, Case(k), "keyword", priority);

    private string Case(string keyword) => _options.UpperCaseKeywords ? keyword.ToUpperInvariant() : keyword.ToLowerInvariant();

    private static CompletionItem Item(string name, CompletionKind kind, string detail, int priority, bool quote = true) =>
        new(name, kind, quote ? SqlQuote.IdentifierIfNeeded(name) : name, detail, priority);

    private void AddSchemas(List<CompletionItem> items, int priority)
    {
        if (cache is null) return;
        items.AddRange(cache.SchemaNames.Select(s => Item(s, CompletionKind.Schema, "schema", priority)));
    }

    private async Task<SchemaInfo?> LoadAsync(string? schema, CancellationToken ct)
    {
        if (cache is null || string.IsNullOrEmpty(schema)) return null;
        if (!cache.SchemaNames.Contains(schema, StringComparer.OrdinalIgnoreCase)) return null;
        try { return await cache.GetSchemaAsync(schema, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
    }

    private async Task AddTablesAsync(List<CompletionItem> items, string? schema, int priority, CancellationToken ct)
    {
        if (await LoadAsync(schema, ct) is not { } s) return;
        foreach (var t in s.Tables)
            items.Add(Item(t.Name, t.Kind == TableKind.Table ? CompletionKind.Table : CompletionKind.View,
                t.Kind switch { TableKind.Table => "table", TableKind.Sequence => "sequence", _ => "view" }, priority));
    }

    private async Task<TableInfo?> ResolveTableAsync(TableReference r, string? currentSchema, CancellationToken ct)
    {
        if (r.IsDerived) return null;
        var schema = await LoadAsync(r.Schema ?? currentSchema, ct);
        return schema?.FindTable(r.Table);
    }

    private async Task AddColumnsAsync(List<CompletionItem> items, SqlContextAnalyzer a, string? currentSchema, int priority, CancellationToken ct)
    {
        var tables = new List<(TableReference Ref, TableInfo Info)>();
        foreach (var r in a.Tables)
            if (await ResolveTableAsync(r, currentSchema, ct) is { } info)
                tables.Add((r, info));
        var counts = tables.SelectMany(t => t.Info.Columns).GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        foreach (var (r, info) in tables)
            foreach (var c in info.Columns)
            {
                // a name in more than one table is offered qualified, so it inserts unambiguously
                var ambiguous = counts[c.Name] > 1;
                var label = ambiguous ? $"{r.VisibleName}.{c.Name}" : c.Name;
                var insert = ambiguous ? $"{SqlQuote.IdentifierIfNeeded(r.VisibleName)}.{SqlQuote.IdentifierIfNeeded(c.Name)}" : SqlQuote.IdentifierIfNeeded(c.Name);
                items.Add(new CompletionItem(label, CompletionKind.Column, insert, $"{c.ColumnType} · {info.Name}", priority));
            }
    }

    private async Task AddQualifiedAsync(List<CompletionItem> items, SqlContextAnalyzer a, string? currentSchema, CancellationToken ct)
    {
        var q = a.Qualifier;
        if (q.Count == 1)
        {
            // alias or table in this statement → its columns
            var r = a.Tables.FirstOrDefault(t => t.VisibleName.Equals(q[0], StringComparison.OrdinalIgnoreCase))
                    ?? a.Tables.FirstOrDefault(t => t.Table.Equals(q[0], StringComparison.OrdinalIgnoreCase));
            if (r is not null && await ResolveTableAsync(r, currentSchema, ct) is { } info)
            {
                items.AddRange(info.Columns.Select(c => Item(c.Name, CompletionKind.Column, c.ColumnType, 0)));
                return;
            }
            // a table of the current schema not (yet) in FROM
            if (await LoadAsync(currentSchema, ct) is { } cur && cur.FindTable(q[0]) is { } t2 && a.PreviousKeyword is not ("FROM" or "JOIN" or "UPDATE" or "INTO"))
            {
                items.AddRange(t2.Columns.Select(c => Item(c.Name, CompletionKind.Column, c.ColumnType, 0)));
                return;
            }
            // schema → its tables, views and routines
            if (await LoadAsync(q[0], ct) is { } s)
            {
                foreach (var t in s.Tables)
                    items.Add(Item(t.Name, t.Kind == TableKind.Table ? CompletionKind.Table : CompletionKind.View, t.Kind == TableKind.Table ? "table" : "view", 0));
                foreach (var rt in s.Routines)
                    items.Add(Item(rt.Name, rt.IsFunction ? CompletionKind.Function : CompletionKind.Procedure, rt.IsFunction ? "function" : "procedure", 1));
            }
        }
        else if (q.Count == 2 && await LoadAsync(q[0], ct) is { } s2 && s2.FindTable(q[1]) is { } t3)
        {
            items.AddRange(t3.Columns.Select(c => Item(c.Name, CompletionKind.Column, c.ColumnType, 0)));
        }
    }

    private static IEnumerable<string> UserVariables(string text)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in SqlLexer.Tokenize(text))
            if (t.Kind == SqlTokenKind.Variable && !t.Span(text).StartsWith("@@") && t.Length > 1)
                found.Add(t.Text(text));
        return found.Order();
    }
}
