using Dock.Model.Mvvm.Controls;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

public static class ToolIds
{
    public const string Navigator = "Navigator";
    public const string Information = "Information";
    public const string Output = "Output";
    public const string History = "History";
    public const string Snippets = "Snippets";
    public const string Help = "Help";
}

/// <summary>A tool panel tab (Navigator, Output...). Its view comes from Views/DockViewCache by id.</summary>
public sealed class ToolDockable : Tool
{
    public ToolDockable(string id, string title)
    {
        Id = id;
        Title = title;
        CanClose = false;
        CanPin = false;
    }
}

/// <summary>A document tab. Subclasses: home screen, SQL editor, table editor, admin pages.</summary>
public abstract class WorkbenchDocument : Document
{
    protected WorkbenchDocument()
    {
        Id = Guid.NewGuid().ToString();
        CanFloat = true;
        CanPin = false;
    }

    /// <summary>The connection this tab works on (null for the home screen).</summary>
    public virtual ServerConnection? Connection => null;

    /// <summary>Asked before the tab closes (unsaved script...). Return false to keep it open.</summary>
    public virtual Task<bool> ConfirmCloseAsync() => Task.FromResult(true);

    /// <summary>Called once the tab has gone.</summary>
    public virtual void Closed() { }
}

/// <summary>A tab the auto-save keeps (Services/TabAutoSaver).</summary>
public interface ISavedTab
{
    Core.Connections.SavedTab ToSavedTab();
}
