using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>
/// The dock layout:
///
///   [Navigator  ] | [ Documents: Home, SQL editors, table editors, admin pages ]
///   [Information] | [ Output, History, Snippets, SQL Help                     ]
///
/// Every tab can be dragged anywhere, including out into its own window.
/// </summary>
public sealed class DockFactory : Factory
{
    public IRootDock Root { get; private set; } = null!;
    public IDocumentDock Documents { get; private set; } = null!;
    public Dictionary<string, ToolDockable> Tools { get; } = [];

    /// <summary>Asked before a document closes; the shell can veto (unsaved changes).</summary>
    public Func<WorkbenchDocument, bool>? CanCloseDocument { get; set; }

    public event Action<WorkbenchDocument>? DocumentClosed;
    public event Action<IDockable?>? ActiveDocumentChanged;

    public override IRootDock CreateLayout()
    {
        // the tools are made once and reused by Reset Layout, so their views (and what's in them) stay
        ToolDockable Tool(string id, string title) => Tools.TryGetValue(id, out var t) ? t : Tools[id] = new ToolDockable(id, title);
        var navigator = Tool(ToolIds.Navigator, "Navigator");
        var info = Tool(ToolIds.Information, "Information");
        var output = Tool(ToolIds.Output, "Output");
        var history = Tool(ToolIds.History, "History");
        var snippets = Tool(ToolIds.Snippets, "Snippets");
        var help = Tool(ToolIds.Help, "SQL Help");

        Documents = new DocumentDock
        {
            Id = "Documents",
            Title = "Documents",
            IsCollapsable = false,
            CanCreateDocument = false,
            EnableWindowDrag = true,
            VisibleDockables = CreateList<IDockable>(),
        };

        var navDock = new ToolDock { Id = "NavigatorDock", Alignment = Alignment.Left, Proportion = 0.75, ActiveDockable = navigator, VisibleDockables = CreateList<IDockable>(navigator) };
        var infoDock = new ToolDock { Id = "InfoDock", Alignment = Alignment.Left, Proportion = 0.25, ActiveDockable = info, VisibleDockables = CreateList<IDockable>(info) };
        var left = new ProportionalDock
        {
            Id = "Left", Orientation = Orientation.Vertical, Proportion = 0.2, IsCollapsable = false,
            VisibleDockables = CreateList<IDockable>(navDock, new ProportionalDockSplitter(), infoDock),
        };
        var bottom = new ToolDock { Id = "BottomDock", Alignment = Alignment.Bottom, Proportion = 0.22, ActiveDockable = output, VisibleDockables = CreateList<IDockable>(output, history, snippets, help) };
        var centre = new ProportionalDock
        {
            Id = "Centre", Orientation = Orientation.Vertical, IsCollapsable = false,
            VisibleDockables = CreateList<IDockable>(Documents, new ProportionalDockSplitter(), bottom),
        };
        var main = new ProportionalDock
        {
            Id = "Main", Orientation = Orientation.Horizontal, IsCollapsable = false,
            VisibleDockables = CreateList<IDockable>(left, new ProportionalDockSplitter(), centre),
        };

        var root = CreateRootDock();
        root.Id = "Root";
        root.IsCollapsable = false;
        root.VisibleDockables = CreateList<IDockable>(main);
        root.ActiveDockable = main;
        root.DefaultDockable = main;
        Root = root;
        return root;
    }

    // ---------------------------------------------------------------- saved layouts

    /// <summary>The arrangement of the main window's docks (no documents, no floating windows), to save on exit.</summary>
    public LayoutNode? Capture() => Root.VisibleDockables?.FirstOrDefault() is IDockable main ? CaptureNode(main) : null;

    private LayoutNode? CaptureNode(IDockable d) => d switch
    {
        IDocumentDock doc when ReferenceEquals(doc, Documents) => new LayoutNode { Kind = "documents", Id = doc.Id, Proportion = doc.Proportion },
        IDocumentDock => null,   // extra document splits aren't kept: their tabs go back to the main area
        IToolDock tools when tools.VisibleDockables?.OfType<ToolDockable>().Any() == true => new LayoutNode
        {
            Kind = "tools", Id = tools.Id, Proportion = tools.Proportion, Alignment = tools.Alignment.ToString(),
            Tools = tools.VisibleDockables!.OfType<ToolDockable>().Select(t => t.Id).ToList(),
            Active = (tools.ActiveDockable as ToolDockable)?.Id,
        },
        IProportionalDock row => CaptureRow(row),
        _ => null,
    };

    private LayoutNode? CaptureRow(IProportionalDock row)
    {
        var children = (row.VisibleDockables ?? []).Where(c => c is not IProportionalDockSplitter).Select(CaptureNode).OfType<LayoutNode>().ToList();
        if (children.Count == 0) return null;
        return new LayoutNode { Kind = "row", Id = row.Id, Vertical = row.Orientation == Orientation.Vertical, Proportion = row.Proportion, Children = children };
    }

    /// <summary>
    /// Rebuilds the main window's docks from a saved arrangement. Tools missing from it go back to their usual panel.
    /// False (and nothing changed) if it doesn't hold the documents area or a known tool.
    /// </summary>
    public bool TryRestore(LayoutNode saved)
    {
        if (!Valid(saved, out var docsCount) || docsCount != 1) return false;
        var placed = new HashSet<string>();
        var main = Build(saved, placed);
        if (main is null) return false;
        // tools the saved layout didn't have (new in this version): into the bottom-most tool panel, else a new one
        foreach (var tool in Tools.Values.Where(t => !placed.Contains(t.Id)))
        {
            var target = AllToolDocks(main).LastOrDefault();
            if (target is null) continue;
            target.VisibleDockables!.Add(tool);
            tool.Owner = target;
        }
        Root.VisibleDockables = CreateList<IDockable>(main);
        Root.ActiveDockable = main;
        Root.DefaultDockable = main;
        main.Owner = Root;
        InitLayout(Root);
        return true;
    }

    private bool Valid(LayoutNode n, out int docs)
    {
        docs = n.Kind == "documents" ? 1 : 0;
        if (n.Kind == "tools" && n.Tools.All(t => !Tools.ContainsKey(t))) return true;   // nothing known in it: dropped
        foreach (var c in n.Children)
        {
            if (!Valid(c, out var d)) return false;
            docs += d;
        }
        return n.Kind is "row" or "tools" or "documents";
    }

    private IDockable? Build(LayoutNode n, HashSet<string> placed)
    {
        switch (n.Kind)
        {
            case "documents":
                Documents.Proportion = n.Proportion;
                return Documents;
            case "tools":
            {
                var tools = n.Tools.Where(id => Tools.ContainsKey(id) && placed.Add(id)).Select(id => (IDockable)Tools[id]).ToList();
                if (tools.Count == 0) return null;
                var dock = new ToolDock
                {
                    Id = n.Id.Length > 0 ? n.Id : "Tools",
                    Proportion = n.Proportion,
                    Alignment = Enum.TryParse<Alignment>(n.Alignment, out var a) ? a : Alignment.Unset,
                    VisibleDockables = CreateList(tools.ToArray()),
                };
                dock.ActiveDockable = tools.FirstOrDefault(t => t.Id == n.Active) ?? tools[0];
                foreach (var t in tools) t.Owner = dock;
                return dock;
            }
            case "row":
            {
                var children = n.Children.Select(c => Build(c, placed)).OfType<IDockable>().ToList();
                if (children.Count == 0) return null;
                if (children.Count == 1 && n.Id != "Main")
                {
                    // a row of one: just that dock, in the row's place and at its size
                    children[0].Proportion = n.Proportion;
                    return children[0];
                }
                var items = new List<IDockable>();
                foreach (var c in children)
                {
                    if (items.Count > 0) items.Add(new ProportionalDockSplitter());
                    items.Add(c);
                }
                var row = new ProportionalDock
                {
                    Id = n.Id.Length > 0 ? n.Id : "Row", Orientation = n.Vertical ? Orientation.Vertical : Orientation.Horizontal,
                    Proportion = n.Proportion, IsCollapsable = n.Id is not ("Main" or "Centre"),
                    VisibleDockables = CreateList(items.ToArray()),
                };
                foreach (var c in items) c.Owner = row;
                return row;
            }
        }
        return null;
    }

    private static IEnumerable<IToolDock> AllToolDocks(IDockable d)
    {
        if (d is IToolDock t) yield return t;
        if (d is IDock { VisibleDockables: { } kids })
            foreach (var k in kids)
                foreach (var x in AllToolDocks(k)) yield return x;
    }

    /// <summary>Back to the starting arrangement (View > Reset Layout); open documents stay.</summary>
    public void ResetLayout()
    {
        var docs = AllDocuments().ToList();
        foreach (var w in Root.Windows?.ToList() ?? []) w.Exit();
        var root = Root;   // the window is bound to this one: keep it, swap what's inside
        var fresh = CreateLayout();
        foreach (var d in docs)
        {
            Documents.VisibleDockables!.Add(d);
            d.Owner = Documents;
        }
        if (docs.Count > 0) Documents.ActiveDockable = docs[^1];
        root.VisibleDockables = fresh.VisibleDockables;
        root.ActiveDockable = fresh.ActiveDockable;
        root.DefaultDockable = fresh.DefaultDockable;
        foreach (var d in root.VisibleDockables!) d.Owner = root;
        Root = root;
        InitLayout(root);
    }

    public override IDockWindow? CreateWindowFrom(IDockable dockable)
    {
        var window = base.CreateWindowFrom(dockable);
        if (window is null) return null;
        window.Title = dockable.Title ?? "Nidea SQL Workbench";
        // a torn-off tab gets a window of its own (minimises separately, can go behind the main window)
        window.OwnerMode = DockWindowOwnerMode.None;
        return window;
    }

    public override bool OnDockableClosing(IDockable? dockable)
    {
        if (dockable is WorkbenchDocument doc && CanCloseDocument is { } ask && !ask(doc))
            return false;
        return base.OnDockableClosing(dockable);
    }

    public override void OnDockableClosed(IDockable? dockable)
    {
        base.OnDockableClosed(dockable);
        if (dockable is WorkbenchDocument doc)
        {
            doc.Closed();
            DocumentClosed?.Invoke(doc);
        }
    }

    public override void OnActiveDockableChanged(IDockable? dockable)
    {
        base.OnActiveDockableChanged(dockable);
        if (dockable is WorkbenchDocument) ActiveDocumentChanged?.Invoke(dockable);
    }

    public override void OnFocusedDockableChanged(IDockable? dockable)
    {
        base.OnFocusedDockableChanged(dockable);
        if (dockable is WorkbenchDocument) ActiveDocumentChanged?.Invoke(dockable);
    }

    /// <summary>All document tabs, in the main window and floating windows.</summary>
    public IEnumerable<WorkbenchDocument> AllDocuments()
    {
        IEnumerable<IDockable> Walk(IDockable d)
        {
            yield return d;
            if (d is IDock { VisibleDockables: { } kids })
                foreach (var k in kids.ToArray())
                    foreach (var x in Walk(k)) yield return x;
        }
        var all = Walk(Root);
        if (Root.Windows is { } windows)
            all = all.Concat(windows.Where(w => w.Layout is not null).SelectMany(w => Walk(w.Layout!)));
        return all.OfType<WorkbenchDocument>().Distinct();
    }
}
