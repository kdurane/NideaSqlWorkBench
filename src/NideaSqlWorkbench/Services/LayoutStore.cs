using System.Text.Json;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Services;

/// <summary>One dock in a saved layout: a row/column (children), a tool panel (tools), or the documents area.</summary>
public sealed record LayoutNode
{
    public string Kind { get; init; } = "";          // "row", "tools", "documents"
    public string Id { get; init; } = "";
    public bool Vertical { get; init; }
    public double Proportion { get; init; } = double.NaN;
    public string Alignment { get; init; } = "";
    public List<string> Tools { get; init; } = [];
    public string? Active { get; init; }
    public List<LayoutNode> Children { get; init; } = [];
}

public sealed record WindowPlacement(int X, int Y, double Width, double Height, bool Maximized);

public sealed record SavedLayout
{
    public int Version { get; init; } = 1;
    public LayoutNode? Root { get; init; }
    public WindowPlacement? Window { get; init; }
}

/// <summary>layout.json in the data folder: the dock arrangement and the main window's placement, saved on exit.</summary>
public static class LayoutStore
{
    private static string FilePath => AppPaths.File("layout.json");

    // a dock that hasn't been sized yet has Proportion NaN: written as "NaN", read back as NaN
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static SavedLayout? Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<SavedLayout>(File.ReadAllText(FilePath), Options) : null; }
        catch (Exception e) when (e is JsonException or IOException or NotSupportedException) { return null; }
    }

    public static void Save(SavedLayout layout)
    {
        File.WriteAllText(FilePath, JsonSerializer.Serialize(layout, Options));
    }

    public static void Reset()
    {
        if (File.Exists(FilePath)) File.Delete(FilePath);
    }
}
