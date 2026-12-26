using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Dock.Avalonia.Controls;
using Dock.Model.Core;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

/// <summary>
/// Tool panes that hold only the Navigator and/or Information have nothing to offer in Dock's pane menu (they're
/// always there), so its button is hidden. A pane the Output or History is dragged into gets it back.
/// </summary>
public static class DockChrome
{
    public static void Register() =>
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<ToolChromeControl>((chrome, e) =>
        {
            if (e.NameScope.Find<Button>("PART_MenuButton") is not { } menu) return;
            void Update()
            {
                var tools = (chrome.DataContext as IDock)?.VisibleDockables?.OfType<ToolDockable>().ToList();
                menu.IsVisible = !(tools is { Count: > 0 } && tools.All(t => t.Id is ToolIds.Navigator or ToolIds.Information));
            }
            Update();
            chrome.DataContextChanged += (_, _) => Update();
            if (chrome.DataContext is IDock { VisibleDockables: System.Collections.Specialized.INotifyCollectionChanged list })
                list.CollectionChanged += (_, _) => Update();
        });
}
