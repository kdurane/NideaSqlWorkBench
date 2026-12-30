using System.Text.Json;

namespace NideaSqlWorkbench.Core.Connections;

/// <summary>One SQL editor tab as saved between sessions.</summary>
public sealed record SavedTab
{
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public string? FilePath { get; init; }
    /// <summary>The text differs from the file (so it's restored as edited, not re-read).</summary>
    public bool IsDirty { get; init; }
    /// <summary>Hash of the file as it was last read or written, so an edited tab can tell next time if the file changed.</summary>
    public string? FileHash { get; init; }
    /// <summary>The file's encoding when it isn't UTF-8 ("windows-1252"), to read and write it the same way.</summary>
    public string? Encoding { get; init; }
    public bool Bom { get; init; }
    /// <summary>An untitled tab whose text the app wrote (Select Rows...) and nobody has edited: closes without asking.</summary>
    public bool Generated { get; init; }
    /// <summary>A Select Rows tab: a throwaway query, closes without asking even after edits.</summary>
    public bool Scratch { get; init; }
    public string? Schema { get; init; }
    public int Caret { get; init; }
    /// <summary>An object editor tab: VIEW, PROCEDURE, FUNCTION, TRIGGER or EVENT (null for an SQL tab).</summary>
    public string? ObjectType { get; init; }
    /// <summary>The object's name as it is on the server (Text holds the DDL being edited).</summary>
    public string? ObjectName { get; init; }
}

public sealed record SavedWorkspace
{
    public List<SavedTab> Tabs { get; init; } = [];
    public int ActiveIndex { get; init; }
    /// <summary>The navigator rows left open, as paths ("/shop/Tables/customers").</summary>
    public List<string> ExpandedNodes { get; init; } = [];
}

/// <summary>
/// The open SQL editor tabs of each connection, saved as workspaces/&lt;connection id&gt;.json so they come back on the
/// next connect (as Workbench's auto-saved SQL workspaces do).
/// </summary>
public sealed class TabWorkspaceStore(string? folder = null)
{
    private readonly string _folder = folder ?? Path.Combine(AppPaths.DataFolder, "workspaces");

    private string PathFor(string connectionId) => Path.Combine(_folder, string.Concat(connectionId.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".json");

    public SavedWorkspace? Load(string connectionId)
    {
        var path = PathFor(connectionId);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<SavedWorkspace>(File.ReadAllText(path)); }
        catch (JsonException)
        {
            // unreadable (cut short?): kept aside for recovery, not overwritten by the next save
            try { File.Move(path, path + $".bad-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true); } catch (IOException) { }
            return null;
        }
    }

    public void Save(string connectionId, SavedWorkspace workspace)
    {
        AppPaths.CreatePrivate(_folder);
        AppPaths.WriteAtomic(PathFor(connectionId), JsonSerializer.Serialize(workspace));
    }

    public void Delete(string connectionId)
    {
        var path = PathFor(connectionId);
        if (File.Exists(path)) File.Delete(path);
    }
}
