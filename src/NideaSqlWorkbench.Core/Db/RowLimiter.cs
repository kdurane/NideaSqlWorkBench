using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Core.Db;

/// <summary>
/// Adds "LIMIT n" to a plain top-level SELECT that has none, so a careless "select * from big" doesn't pull millions
/// of rows into the grid (the editor's row-limit setting, as in Workbench).
/// </summary>
public static class RowLimiter
{
    public static string Apply(string sql, int limit, out bool applied)
    {
        applied = false;
        if (limit <= 0) return sql;
        var tokens = SqlLexer.Tokenize(sql);
        var significant = tokens.Where(t => !t.IsTrivia).ToList();
        if (significant.Count == 0) return sql;
        // "(select ...) union (select ...)": the first word after the opening brackets
        var first = significant.FindIndex(t => t.Kind != SqlTokenKind.OpenParen);
        var firstWord = first >= 0 && significant[first].Kind == SqlTokenKind.Word ? significant[first].Text(sql) : "";
        if (!firstWord.Equals("SELECT", StringComparison.OrdinalIgnoreCase) &&
            !(first == 0 && firstWord.Equals("WITH", StringComparison.OrdinalIgnoreCase)))   // MariaDB has no "(WITH ...)"
            return sql;

        var depth = 0;
        foreach (var t in significant)
        {
            if (t.Kind == SqlTokenKind.OpenParen) depth++;
            else if (t.Kind == SqlTokenKind.CloseParen) depth--;
            else if (depth == 0 && t.Kind == SqlTokenKind.Word)
            {
                var w = t.Text(sql);
                // already limited, or a form where an added LIMIT would be wrong/odd
                // (OFFSET n ROWS is valid on its own in MariaDB, and LIMIT can't follow it)
                if (w.Equals("LIMIT", StringComparison.OrdinalIgnoreCase) || w.Equals("INTO", StringComparison.OrdinalIgnoreCase) ||
                    w.Equals("OFFSET", StringComparison.OrdinalIgnoreCase) ||
                    w.Equals("FETCH", StringComparison.OrdinalIgnoreCase) || w.Equals("PROCEDURE", StringComparison.OrdinalIgnoreCase) ||
                    w.Equals("FOR", StringComparison.OrdinalIgnoreCase) || w.Equals("LOCK", StringComparison.OrdinalIgnoreCase))
                    return sql;
            }
        }
        // a WITH must lead to a SELECT, not UPDATE/DELETE
        if (firstWord.Equals("WITH", StringComparison.OrdinalIgnoreCase) &&
            significant.Any(t => t.Kind == SqlTokenKind.Word && (t.Text(sql).Equals("UPDATE", StringComparison.OrdinalIgnoreCase) ||
                                                                 t.Text(sql).Equals("DELETE", StringComparison.OrdinalIgnoreCase) ||
                                                                 t.Text(sql).Equals("INSERT", StringComparison.OrdinalIgnoreCase))))
            return sql;

        // only a FROM-less select of expressions? still fine to limit.
        applied = true;
        // insert before a trailing comment so it isn't commented out
        var end = significant[^1].End;
        return sql[..end] + $" LIMIT {limit}" + sql[end..];
    }
}
