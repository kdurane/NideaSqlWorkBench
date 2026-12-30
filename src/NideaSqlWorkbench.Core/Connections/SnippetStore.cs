using System.Text.Json;

namespace NideaSqlWorkbench.Core.Connections;

/// <summary>A piece of SQL kept to use again. $0 marks where the caret goes once it's put in.</summary>
public sealed record Snippet(string Name, string Sql, string Group = "");

/// <summary>The user's snippets (snippets.json in the data folder).</summary>
public sealed class SnippetStore
{
    private static string FilePath => AppPaths.File("snippets.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public List<Snippet> Items { get; } = [];

    public SnippetStore()
    {
        try
        {
            Items.AddRange(File.Exists(FilePath) ? JsonSerializer.Deserialize<List<Snippet>>(File.ReadAllText(FilePath)) ?? [] : Starters);
        }
        catch (JsonException)
        {
            // damaged: start again, but keep what's there for the user to look at
            File.Move(FilePath, FilePath + ".damaged", overwrite: true);
            Items.AddRange(Starters);
        }
    }

    public void Save() => AppPaths.WriteAtomic(FilePath, JsonSerializer.Serialize(Items, Options));

    private static readonly Snippet[] Starters =
    [
        new("Table sizes", "SELECT TABLE_SCHEMA, TABLE_NAME, ENGINE, TABLE_ROWS,\n       ROUND((DATA_LENGTH + INDEX_LENGTH) / 1048576, 1) AS size_mb\nFROM information_schema.TABLES\nWHERE TABLE_TYPE = 'BASE TABLE'\nORDER BY DATA_LENGTH + INDEX_LENGTH DESC\nLIMIT 50;\n", "Server"),
        new("Running queries", "SELECT ID, USER, DB, TIME, STATE, INFO\nFROM information_schema.PROCESSLIST\nWHERE COMMAND <> 'Sleep'\nORDER BY TIME DESC;\n", "Server"),
        new("Duplicate values", "SELECT $0, COUNT(*) AS n\nFROM \nGROUP BY 1\nHAVING n > 1\nORDER BY n DESC;\n", "Queries"),
        new("Transaction", "START TRANSACTION;\n\n$0\n\n-- ROLLBACK;\nCOMMIT;\n", "Queries"),
        new("Loop over a query (procedure)", "DELIMITER $$\nCREATE PROCEDURE $0()\nBEGIN\n    FOR r IN (SELECT id FROM t) DO\n        SELECT r.id;\n    END FOR;\nEND$$\nDELIMITER ;\n", "Routines"),
    ];

    /// <summary>The text to put in and where the caret goes in it.</summary>
    public static (string Text, int Caret) Expand(string sql)
    {
        var at = sql.IndexOf("$0", StringComparison.Ordinal);
        return at < 0 ? (sql, sql.Length) : (sql.Remove(at, 2), at);
    }
}
