using System.Collections;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NideaSqlWorkbench.Controls;

namespace NideaSqlWorkbench.ViewModels;

public enum NavKind
{
    Schema, TablesFolder, ViewsFolder, ProceduresFolder, FunctionsFolder, TriggersFolder, EventsFolder, SequencesFolder,
    Table, View, Procedure, Function, Trigger, Event, Sequence,
    ColumnsFolder, IndexesFolder, ForeignKeysFolder, Column, Index, ForeignKey,
    AdminSection, AdminPage, Message,
}

/// <summary>A row in the navigator: a schema, a folder, a table, a column... Children load when first opened.</summary>
public sealed partial class NavNode : ObservableObject, ITreeNode
{
    private bool _loaded;
    private bool _isExpanded;

    public NavNode(NavKind kind, string text, string schema = "", string? table = null)
    {
        Kind = kind;
        Text = text;
        Schema = schema;
        Table = table;
    }

    public NavKind Kind { get; }
    public string Text { get; }
    public string Schema { get; }
    /// <summary>The table / view / routine name for objects and their sub-folders.</summary>
    public string? Table { get; }
    /// <summary>Muted text after the name (a column's type).</summary>
    public string Detail { get; init; } = "";
    public string ToolTip { get; init; } = "";
    /// <summary>For the row's tooltip: null when there's nothing to say, so no empty box pops up.</summary>
    public string? ToolTipOrNull => ToolTip.Length > 0 ? ToolTip : null;
    /// <summary>For admin pages: which page.</summary>
    public string? PageId { get; init; }
    public bool IsKey { get; init; }

    [ObservableProperty]
    public partial bool IsDefault { get; set; }   // the editor's default schema: shown bold

    [ObservableProperty]
    public partial bool IsVisible { get; set; } = true;
    public ObservableCollection<NavNode> Children { get; } = [];
    public IList TreeChildren => Children;

    /// <summary>Loads the children (set by the navigator for nodes that have any).</summary>
    public Func<NavNode, Task>? Loader { get; init; }

    public bool HasChildren => Loader is not null || Children.Count > 0;
    public bool CanExpand => HasChildren;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value) || !value || _loaded || Loader is null) return;
            _loaded = true;
            Children.Add(new NavNode(NavKind.Message, "Loading…"));
            _ = LoadAsync();
        }
    }

    private HashSet<string>? _reopen;   // paths that were open under this node before a reload

    private async Task LoadAsync()
    {
        try
        {
            await Loader!(this);
            if (_reopen is { } reopen)
            {
                _reopen = null;
                Reopen(this, "", reopen);
            }
        }
        catch (Exception e)
        {
            Children.Clear();
            Children.Add(new NavNode(NavKind.Message, "Error: " + e.Message));
            _loaded = false;
        }
        finally
        {
            if (Children.Count > 0 && Children[0].Kind == NavKind.Message && Children[0].Text == "Loading…")
                Children.RemoveAt(0);
        }
    }

    /// <summary>Forget the children so they load again next time it opens (or now, if it's open).</summary>
    public void Reload()
    {
        var open = new HashSet<string>();
        Collect(this, "", open);
        _reopen = open.Count > 0 ? open : null;
        _loaded = false;
        Children.Clear();
        if (_isExpanded)
        {
            _isExpanded = false;
            IsExpanded = true;
        }
    }

    /// <summary>The open rows under these top-level nodes, as paths ("/shop", "/shop/Tables"...).</summary>
    public static HashSet<string> OpenPaths(IEnumerable<NavNode> roots)
    {
        var open = new HashSet<string>();
        foreach (var r in roots)
        {
            if (!r.IsExpanded) continue;
            var p = "/" + r.Text;
            open.Add(p);
            Collect(r, p, open);
        }
        return open;
    }

    /// <summary>Opens these paths again (each level as its children load).</summary>
    public static void OpenPaths(IEnumerable<NavNode> roots, HashSet<string> open)
    {
        foreach (var r in roots.ToList())
        {
            var p = "/" + r.Text;
            if (!open.Contains(p)) continue;
            var below = open.Where(x => x.StartsWith(p + "/", StringComparison.Ordinal)).Select(x => x[p.Length..]).ToHashSet();
            if (below.Count > 0 && r.Loader is not null && !r._loaded) r._reopen = below;
            r.IsExpanded = true;
            if (r._loaded || r.Loader is null) Reopen(r, p, open);
        }
    }

    private static void Collect(NavNode node, string path, HashSet<string> open)
    {
        foreach (var c in node.Children)
        {
            if (!c.IsExpanded) continue;
            var p = path + "/" + c.Text;
            open.Add(p);
            Collect(c, p, open);
        }
    }

    /// <summary>Opens the children whose paths were open before; deeper ones follow as each one loads.</summary>
    private static void Reopen(NavNode node, string path, HashSet<string> open)
    {
        foreach (var c in node.Children)
        {
            var p = path + "/" + c.Text;
            if (!open.Contains(p)) continue;
            var below = open.Where(x => x.StartsWith(p + "/", StringComparison.Ordinal)).Select(x => x[p.Length..]).ToHashSet();
            if (below.Count > 0 && c.Loader is not null && !c._loaded) c._reopen = below;
            c.IsExpanded = true;
            if (c._loaded || c.Loader is null) Reopen(c, p, open);
        }
    }

    public string IconKey => Kind switch
    {
        NavKind.Schema => "Icon.Schema",
        NavKind.Table => "Icon.Table",
        NavKind.View => "Icon.View",
        NavKind.Procedure => "Icon.Procedure",
        NavKind.Function => "Icon.Function",
        NavKind.Trigger => "Icon.Trigger",
        NavKind.Event => "Icon.Event",
        NavKind.Sequence => "Icon.Index",
        NavKind.Column => IsKey ? "Icon.Key" : "Icon.Column",
        NavKind.Index => "Icon.Index",
        NavKind.ForeignKey => "Icon.Key",
        NavKind.AdminPage => PageId switch
        {
            "status" => "Icon.Dashboard",
            "connections" => "Icon.Connections",
            "users" => "Icon.User",
            "variables" => "Icon.Variables",
            "export" => "Icon.Export",
            "import" => "Icon.Import",
            "logs" => "Icon.Log",
            "performance" => "Icon.Dashboard",
            _ => "Icon.Settings",
        },
        NavKind.Message => "Icon.Info",
        _ => "Icon.Folder",
    };

    public string IconBrushKey => Kind switch
    {
        NavKind.Schema => "IconSchemaBrush",
        NavKind.Table or NavKind.Sequence => "IconTableBrush",
        NavKind.View => "IconViewBrush",
        NavKind.Procedure or NavKind.Function or NavKind.Trigger or NavKind.Event => "IconRoutineBrush",
        NavKind.Column => IsKey ? "IconKeyBrush" : "IconColumnBrush",
        NavKind.Index or NavKind.ForeignKey => "IconKeyBrush",
        NavKind.AdminPage or NavKind.Message => "IconForegroundBrush",
        _ => "IconFolderBrush",
    };

    // The buttons shown on the row under the pointer (Views/NavigatorView), as in Workbench's navigator.
    public bool ShowOpen => Kind is NavKind.Table or NavKind.View or NavKind.Sequence;
    public bool ShowEdit => Kind is NavKind.Table or NavKind.View or NavKind.Procedure or NavKind.Function or NavKind.Trigger or NavKind.Event;
    public bool ShowInfo => Kind is NavKind.Table or NavKind.View or NavKind.Schema or NavKind.Procedure or NavKind.Function;
    public bool ShowRun => Kind is NavKind.Procedure or NavKind.Function;
    public string EditTip => Kind == NavKind.Table ? "Alter table" : "Edit in an SQL tab";

    public bool IsObject => Kind is NavKind.Table or NavKind.View or NavKind.Procedure or NavKind.Function or NavKind.Trigger or NavKind.Event or NavKind.Sequence;
}
