using System.Text.Json;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Services;

/// <summary>
/// column-widths.json in the data folder: result grid column widths the user set (dragged or double-click fitted),
/// keyed by connection and the column's real schema.table.column, so the next query showing that column uses them.
/// </summary>
public static class ColumnWidthStore
{
    private static string FilePath => AppPaths.File("column-widths.json");
    private static Dictionary<string, double>? _widths;

    private static Dictionary<string, double> Widths => _widths ??= Load();

    public static string Key(string connectionId, string schema, string table, string column) =>
        $"{connectionId}|{schema}.{table}.{column}";

    public static double? Get(string key) => Widths.TryGetValue(key, out var w) ? w : null;

    public static void Set(string key, double width)
    {
        Widths[key] = Math.Round(width);
        // never let a full disk or a locked file get in the way of resizing a column
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Widths)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Dictionary<string, double> Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(FilePath)) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return []; }
    }
}
