using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Recycling;
using Avalonia.Controls.Recycling.Model;
using Avalonia.VisualTree;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

/// <summary>
/// Makes and keeps the view of every dock tab, plugged into Dock as its control cache (App sets it on every
/// DockControl). A view is made once and moved, so a tab keeps its state (caret, scroll, results) when dragged to
/// another tab strip or torn off into its own window. Anything else Dock asks for goes to Dock's normal cache.
/// </summary>
public sealed class DockViewCache(NavigatorViewModel navigator, InformationViewModel information, OutputViewModel output, HistoryViewModel history,
    SnippetsViewModel snippets, SqlHelpViewModel help)
    : IControlRecycling
{
    private readonly ControlRecycling _dockControls = new();
    private readonly Dictionary<object, Control> _views = [];

    public bool TryToUseIdAsKey
    {
        get => _dockControls.TryToUseIdAsKey;
        set => _dockControls.TryToUseIdAsKey = value;
    }

    public object? Build(object? data, object? existing, object? parent)
    {
        var view = data switch
        {
            WorkbenchDocument doc => ViewFor(doc),
            ToolDockable tool => ViewFor(tool),
            _ => null,
        };
        if (view is null) return _dockControls.Build(data, existing, parent);
        if (ReferenceEquals(view, existing)) return view;
        return Detach(view) ? view : null;
    }

    private Control? ViewFor(object key)
    {
        if (_views.TryGetValue(key, out var v)) return v;
        Control? view = key switch
        {
            SqlEditorViewModel e => new SqlEditorView { DataContext = e },
            ObjectEditorViewModel oe => new ObjectEditorView { DataContext = oe },
            TableEditorViewModel t => new TableEditorView { DataContext = t },
            TableInspectorViewModel i => new TableInspectorView { DataContext = i },
            ExplainViewModel x => new ExplainView { DataContext = x },
            ServerStatusViewModel s => new ServerStatusView { DataContext = s },
            ClientConnectionsViewModel c => new ClientConnectionsView { DataContext = c },
            VariablesViewModel vv => new VariablesView { DataContext = vv },
            UsersViewModel u => new UsersView { DataContext = u },
            DataExportViewModel de => new DataExportView { DataContext = de },
            DataImportViewModel di => new DataImportView { DataContext = di },
            TableDataImportViewModel ti => new TableDataImportView { DataContext = ti },
            ServerLogsViewModel sl => new ServerLogsView { DataContext = sl },
            OptionsFileViewModel of => new OptionsFileView { DataContext = of },
            ServiceControlViewModel sc => new ServiceControlView { DataContext = sc },
            PerformanceReportsViewModel pr => new PerformanceReportsView { DataContext = pr },
            PerformanceSetupViewModel ps => new PerformanceSetupView { DataContext = ps },
            SchemaCompareViewModel cmp => new SchemaCompareView { DataContext = cmp },
            SchemaCopyViewModel cp => new SchemaCopyView { DataContext = cp },
            DataSearchViewModel ds => new DataSearchView { DataContext = ds },
            ToolDockable { Id: ToolIds.Navigator } => new NavigatorView { DataContext = navigator },
            ToolDockable { Id: ToolIds.Information } => new InformationView { DataContext = information },
            ToolDockable { Id: ToolIds.Output } => new OutputView { DataContext = output },
            ToolDockable { Id: ToolIds.History } => new HistoryView { DataContext = history },
            ToolDockable { Id: ToolIds.Snippets } => new SnippetsView { DataContext = snippets },
            ToolDockable { Id: ToolIds.Help } => new SqlHelpView { DataContext = help },
            _ => null,
        };
        if (view is not null) _views[key] = view;
        return view;
    }

    /// <summary>Forget a closed document's view.</summary>
    public void Forget(object key) => _views.Remove(key);

    public bool TryGetValue(object? data, out object? control)
    {
        if (data is not null && _views.TryGetValue(data, out var v))
        {
            control = v;
            return true;
        }
        return _dockControls.TryGetValue(data, out control);
    }

    public void Add(object data, object control)
    {
        if (data is not (WorkbenchDocument or ToolDockable)) _dockControls.Add(data, control);
    }

    public void Clear() => _dockControls.Clear();

    private static bool Detach(Control view)
    {
        switch (view.GetVisualParent() ?? view.Parent)
        {
            case null:
                return true;
            case ContentPresenter presenter when ReferenceEquals(presenter.Child, view):
                presenter.SetCurrentValue(ContentPresenter.ContentProperty, null);
                presenter.UpdateChild();
                break;
            case Panel panel:
                panel.Children.Remove(view);
                break;
            case ContentControl cc when ReferenceEquals(cc.Content, view):
                cc.SetCurrentValue(ContentControl.ContentProperty, null);
                break;
            case Decorator d when ReferenceEquals(d.Child, view):
                d.Child = null;
                break;
        }
        return view.GetVisualParent() is null;
    }
}
