namespace NideaSqlWorkbench.Core.Sql;

/// <summary>Statements worth a second look on a live server.</summary>
public static class Dangerous
{
    /// <summary>Why the statement is dangerous ("drops something", "changes every row"), or null.</summary>
    public static string? Why(SqlStatement statement)
    {
        var text = Unwrap(statement.Text);
        var words = new List<string>();
        var depth = 0;
        foreach (var t in SqlLexer.Tokenize(text))
        {
            if (t.Kind == SqlTokenKind.OpenParen) depth++;
            else if (t.Kind == SqlTokenKind.CloseParen) depth--;
            else if (t.Kind == SqlTokenKind.Word && depth <= 0) words.Add(t.Text(text).ToUpperInvariant());   // a subquery's WHERE isn't the statement's
        }
        if (words.Count == 0) return null;
        var verb = words[0] == "WITH" ? words.FirstOrDefault(w => w is "SELECT" or "UPDATE" or "DELETE" or "INSERT" or "REPLACE") ?? "WITH" : words[0];
        var second = words.ElementAtOrDefault(1);
        return verb switch
        {
            "DROP" when second is not ("TEMPORARY" or "PREPARE") => "drops " + (second ?? "something").ToLowerInvariant(),
            "TRUNCATE" => "deletes every row",
            "DELETE" when !words.Contains("WHERE") => "deletes every row",
            "UPDATE" when !words.Contains("WHERE") => "changes every row",
            "ALTER" => "alters " + (second is "ONLINE" or "IGNORE" ? words.ElementAtOrDefault(2) ?? "" : second ?? "something").ToLowerInvariant(),
            "RENAME" => "renames",
            "CREATE" when second == "OR" => "replaces what has that name",
            "REVOKE" => "takes privileges away",
            "SHUTDOWN" => "shuts the server down",
            "RESET" or "PURGE" => "removes logs",
            "SET" when second == "GLOBAL" || text.Contains("@@GLOBAL", StringComparison.OrdinalIgnoreCase) => "changes the server's settings",
            _ => null,
        };
    }

    /// <summary>The statement inside /*! … */ (the server runs it).</summary>
    private static string Unwrap(string text)
    {
        if (!text.StartsWith("/*!", StringComparison.Ordinal) && !text.StartsWith("/*M!", StringComparison.Ordinal)) return text;
        var end = text.IndexOf("*/", StringComparison.Ordinal);
        if (end < 0) return text;
        return text[(text.IndexOf('!') + 1)..end].TrimStart('0', '1', '2', '3', '4', '5', '6', '7', '8', '9') + text[(end + 2)..];
    }
}
