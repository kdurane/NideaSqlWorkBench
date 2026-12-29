namespace NideaSqlWorkbench.Core.Sql;

/// <summary>
/// The object editor's DDL (views, procedures, functions, triggers, events): what's shown — the plain CREATE statement,
/// laid out, without the schema in front of names — and what Apply runs to put the edited version in place.
/// </summary>
public static class ObjectScript
{
    public static readonly string[] Types = ["VIEW", "PROCEDURE", "FUNCTION", "TRIGGER", "EVENT"];

    /// <summary>
    /// SHOW CREATE output → the DDL the editor shows. A view's text is the server's own (it rewrites it, every name
    /// schema-qualified), so the schema goes from its names. A routine's, trigger's or event's text is the user's own
    /// code and stays exactly as written, `schema`.`name` included (as Workbench shows it): Apply of an unchanged one
    /// puts back the very same text.
    /// </summary>
    public static string ForDisplay(string create, string type, string schema)
    {
        var sql = create.Trim().TrimEnd(';');
        return Layout(type == "VIEW" ? SqlNames.StripSchema(sql, schema) : sql, type);
    }

    /// <summary>
    /// Views come back from the server as one line: header options one per line, the SELECT laid out under it.
    /// Routines, triggers and events keep the text they were written with, unless that's one line too: then the body
    /// (from its first BEGIN) gets a block layout.
    /// </summary>
    public static string Layout(string create, string type)
    {
        if (type == "VIEW")
        {
            var tokens = SqlLexer.Tokenize(create).Where(t => !t.IsTrivia).ToList();
            var viewAt = tokens.FindIndex(t => t.Kind == SqlTokenKind.Word && t.Text(create).Equals("VIEW", StringComparison.OrdinalIgnoreCase));
            var asAt = viewAt < 0 ? -1 : tokens.FindIndex(viewAt, t => t.Kind == SqlTokenKind.Word && t.Text(create).Equals("AS", StringComparison.OrdinalIgnoreCase));
            if (viewAt < 0 || asAt < 0) return SqlFormatter.Format(create);
            // CREATE [OR REPLACE] / ALGORITHM = x / DEFINER = y / SQL SECURITY z / VIEW `v` AS / select…
            var head = new List<string>();
            var i = 0;
            var first = new List<string>();
            while (i < viewAt && (first.Count == 0 || tokens[i].Text(create).ToUpperInvariant() is "OR" or "REPLACE"))
                first.Add(tokens[i++].Text(create).ToUpperInvariant());
            head.Add(string.Join(' ', first));
            while (i < viewAt)
            {
                // one option: from its keyword to the next option keyword, as written, with "a=b" spaced as "a = b"
                var startTok = i;
                var word = tokens[i].Text(create).ToUpperInvariant();
                i++;
                if (word == "SQL") i = Math.Min(viewAt, i + 2);   // SQL SECURITY DEFINER|INVOKER
                while (i < viewAt && tokens[i].Text(create).ToUpperInvariant() is not ("ALGORITHM" or "DEFINER" or "SQL")) i++;
                var text = create[tokens[startTok].Start..tokens[i - 1].End].Trim();
                var eq = text.IndexOf('=');
                if (eq > 0) text = text[..eq].TrimEnd().ToUpperInvariant() + " = " + text[(eq + 1)..].TrimStart();
                else text = text.ToUpperInvariant();
                head.Add("    " + text);
            }
            // the keywords in capitals, the name exactly as written (a text replace of "view" once renamed
            // `stock_view` to `stock_VIEW`, and Apply then dropped the original)
            var name = create[tokens[viewAt].End..tokens[asAt].Start].Trim();
            var select = SqlFormatter.Format(create[tokens[asAt].End..].Trim());
            var body = string.Join('\n', select.Split('\n').Select(l => "    " + l));
            return string.Join('\n', head) + "\nVIEW " + name + " AS\n" + body;
        }
        if (create.Contains('\n')) return create;
        var begin = SqlLexer.Tokenize(create).FirstOrDefault(t => t.Kind == SqlTokenKind.Word && t.Text(create).Equals("BEGIN", StringComparison.OrdinalIgnoreCase));
        if (begin.Length == 0) return create;
        return create[..begin.Start].TrimEnd() + "\n" + RoutineFormatter.Format(create[begin.Start..]);
    }

    /// <summary>The object's name as the DDL has it now (after VIEW / PROCEDURE…, skipping IF NOT EXISTS), or null.</summary>
    public static string? ParseName(string ddl, string type)
    {
        var tokens = SqlLexer.Tokenize(ddl).Where(t => !t.IsTrivia).ToList();
        var at = tokens.FindIndex(t => t.Kind == SqlTokenKind.Word && t.Text(ddl).Equals(type, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return null;
        var i = at + 1;
        while (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Word && tokens[i].Text(ddl).ToUpperInvariant() is "IF" or "NOT" or "EXISTS") i++;
        if (i >= tokens.Count || tokens[i].Kind is not (SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)) return null;
        var name = Unquote(tokens[i].Text(ddl));
        if (i + 2 < tokens.Count && tokens[i + 1].Kind == SqlTokenKind.Dot) name = Unquote(tokens[i + 2].Text(ddl));   // schema.name
        return name;
    }

    private static string Unquote(string s) => s.Length >= 2 && s[0] == '`' ? s[1..^1].Replace("``", "`") : s;

    /// <summary>
    /// Whether the DDL's name makes it another object. Routine and event names ignore case on every server, so MyProc →
    /// myproc is still the same one; views and triggers may be two (it depends on the server).
    /// </summary>
    public static bool IsRename(string type, string? originalName, string? name) =>
        originalName is not null && name is not null &&
        !originalName.Equals(name, type is "PROCEDURE" or "FUNCTION" or "EVENT" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>
    /// The statements that put the edited DDL in place (run with its schema as the default schema).
    /// An edited object: CREATE OR REPLACE where the server has it, else DROP IF EXISTS + CREATE. A new or renamed one: a
    /// plain CREATE, which the server refuses if the name is taken, so it can't replace another object; a rename then
    /// drops the old name.
    /// </summary>
    public static List<string> ForApply(string ddl, string type, string? originalName, bool mariaDb)
    {
        ddl = ddl.Trim().TrimEnd(';').Trim();
        var name = ParseName(ddl, type) ?? originalName ?? "";
        var renamed = IsRename(type, originalName, name);
        var list = new List<string>();
        if (renamed)
            // also when OR REPLACE was typed: if the server takes both names for the same object, the DROP would remove the new one
            ddl = WithOrReplace(ddl, false);
        else if (originalName is not null)
        {
            if (mariaDb || type == "VIEW") ddl = WithOrReplace(ddl, true);
            else list.Add($"DROP {type} IF EXISTS {SqlQuote.Identifier(originalName)}");
        }
        list.Add(ddl);
        // only after the new one was created: a CREATE the server refuses leaves the old one in place
        if (renamed) list.Add($"DROP {type} IF EXISTS {SqlQuote.Identifier(originalName!)}");
        return list;
    }

    /// <summary>The CREATE statement with or without its OR REPLACE.</summary>
    private static string WithOrReplace(string ddl, bool replace)
    {
        var tokens = SqlLexer.Tokenize(ddl).Where(t => !t.IsTrivia).Take(3).ToList();
        bool Is(int i, string word) => i < tokens.Count && tokens[i].Text(ddl).Equals(word, StringComparison.OrdinalIgnoreCase);
        if (!Is(0, "CREATE") || (Is(1, "OR") && Is(2, "REPLACE")) == replace) return ddl;
        return replace ? ddl.Insert(tokens[0].End, " OR REPLACE") : ddl.Remove(tokens[0].End, tokens[2].End - tokens[0].End);
    }

    /// <summary>The statements as a script to show for review (DELIMITER around bodies with ';').</summary>
    public static string AsScript(IEnumerable<string> statements, string schema) =>
        $"USE {SqlQuote.Identifier(schema)};\n" + string.Join("\n", statements.Select(s => s.Contains(';') ? $"DELIMITER $$\n{s}$$\nDELIMITER ;" : s + ";"));

    /// <summary>A new object's starting DDL.</summary>
    /// <param name="table">For a trigger: the table it's on.</param>
    public static string Template(string type, string name, string? table = null) => type switch
    {
        "VIEW" => $"CREATE VIEW {SqlQuote.Identifier(name)} AS\n    SELECT 1",
        "PROCEDURE" => $"CREATE PROCEDURE {SqlQuote.Identifier(name)}()\nBEGIN\n\nEND",
        "FUNCTION" => $"CREATE FUNCTION {SqlQuote.Identifier(name)}() RETURNS INT\nDETERMINISTIC\nBEGIN\n    RETURN 1;\nEND",
        "TRIGGER" => TriggerTemplate(name, table ?? "table_name", "BEFORE", "INSERT"),
        _ => $"CREATE EVENT {SqlQuote.Identifier(name)} ON SCHEDULE EVERY 1 DAY\nDO\nBEGIN\n\nEND",
    };

    public static readonly string[] TriggerTimings = ["BEFORE", "AFTER"];
    public static readonly string[] TriggerEvents = ["INSERT", "UPDATE", "DELETE"];

    /// <summary>A new trigger's starting DDL, for one timing and event (BEFORE / AFTER, INSERT / UPDATE / DELETE).</summary>
    public static string TriggerTemplate(string name, string table, string timing, string ev) =>
        $"CREATE TRIGGER {SqlQuote.Identifier(name)} {timing} {ev} ON {SqlQuote.Identifier(table)} FOR EACH ROW\nBEGIN\n\nEND";

    /// <summary>
    /// A trigger's timing and event as its DDL has them now (the words after its name: BEFORE UPDATE...), upper case,
    /// or null while they aren't there (being typed). A MariaDB 12.3+ trigger for several events (BEFORE INSERT OR
    /// UPDATE OF a, b) gives them comma-separated in INSERT, UPDATE, DELETE order ("INSERT,UPDATE"), as
    /// information_schema.TRIGGERS and SHOW TRIGGERS do.
    /// </summary>
    public static (string Timing, string Event)? ParseTriggerTiming(string ddl)
    {
        var tokens = SqlLexer.Tokenize(ddl).Where(t => !t.IsTrivia).ToList();
        var at = tokens.FindIndex(t => t.Kind == SqlTokenKind.Word && t.Text(ddl).Equals("TRIGGER", StringComparison.OrdinalIgnoreCase));
        if (at < 0) return null;
        var i = at + 1;
        while (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Word && tokens[i].Text(ddl).ToUpperInvariant() is "IF" or "NOT" or "EXISTS") i++;
        i++;   // the name
        if (i + 1 < tokens.Count && tokens[i].Kind == SqlTokenKind.Dot) i += 2;   // schema.name
        if (i + 1 >= tokens.Count) return null;
        var timing = tokens[i].Text(ddl).ToUpperInvariant();
        if (!TriggerTimings.Contains(timing)) return null;
        var events = new HashSet<string>();
        for (i++; i < tokens.Count; i++)
        {
            var ev = tokens[i].Text(ddl).ToUpperInvariant();
            if (!TriggerEvents.Contains(ev)) return null;
            events.Add(ev);
            i++;
            if (ev == "UPDATE" && i < tokens.Count && tokens[i].Text(ddl).Equals("OF", StringComparison.OrdinalIgnoreCase))
                while (i < tokens.Count && !(tokens[i].Kind == SqlTokenKind.Word && tokens[i].Text(ddl).ToUpperInvariant() is "OR" or "ON")) i++;
            if (i >= tokens.Count || !tokens[i].Text(ddl).Equals("OR", StringComparison.OrdinalIgnoreCase)) break;
        }
        return events.Count == 0 ? null : (timing, string.Join(",", TriggerEvents.Where(events.Contains)));
    }

    /// <summary>A trigger event as information_schema gives it ("INSERT,UPDATE") the way it's written in SQL: INSERT OR UPDATE.</summary>
    public static string TriggerEventDisplay(string ev) => ev.Replace(",", " OR ");

    /// <summary>The first of a trigger's events ("INSERT,UPDATE" → INSERT): the table editor section it's listed in.</summary>
    public static string FirstTriggerEvent(string ev) => ev.Split(',')[0].Trim().ToUpperInvariant();
}
