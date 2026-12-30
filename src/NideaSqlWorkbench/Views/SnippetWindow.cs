using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Views;

/// <summary>Edits a snippet: its name, group and SQL.</summary>
public sealed class SnippetWindow : Window
{
    private readonly TextBox _name, _sql;
    private readonly AutoCompleteBox _group;

    public SnippetWindow(Snippet s, IReadOnlyList<string> groups)
    {
        Title = s.Name.Length > 0 ? "Edit Snippet" : "New Snippet";
        Width = 620;
        Height = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _name = new TextBox { Text = s.Name };
        _group = new AutoCompleteBox { Text = s.Group, ItemsSource = groups, MinimumPrefixLength = 0, FilterMode = AutoCompleteFilterMode.Contains };
        _sql = new TextBox
        {
            Text = s.Sql, AcceptsReturn = true, AcceptsTab = true, Margin = new Thickness(0, 8, 0, 0), VerticalContentAlignment = VerticalAlignment.Top,
        };
        _sql[!FontFamilyProperty] = _sql.GetResourceObservable("EditorFontFamily").ToBinding();
        var ok = new Button { Content = "Save", Classes = { "dialog", "accent" } };
        void Enable() => ok.IsEnabled = !string.IsNullOrWhiteSpace(_name.Text) && !string.IsNullOrWhiteSpace(_sql.Text);
        _name.TextChanged += (_, _) => Enable();
        _sql.TextChanged += (_, _) => Enable();
        Enable();
        ok.Click += (_, _) => Close(true);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "dialog" } };
        cancel.Click += (_, _) => Close(false);

        var form = new Grid { Classes = { "form" }, ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), RowDefinitions = RowDefinitions.Parse("Auto,Auto") };
        void Put(Control c, int row, int column) { Grid.SetRow(c, row); Grid.SetColumn(c, column); form.Children.Add(c); }
        Put(new TextBlock { Text = "Name" }, 0, 0);
        Put(_name, 0, 1);
        Put(new TextBlock { Text = "Group" }, 1, 0);
        Put(_group, 1, 1);
        var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { ok, cancel } };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(new TextBlock { Text = "$0 marks where the cursor goes.", Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center });
        var root = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(form, Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(bottom, Avalonia.Controls.Dock.Bottom);
        root.Children.Add(form);
        root.Children.Add(bottom);
        root.Children.Add(_sql);
        Content = root;
        WindowTitleBar.Apply(this, captionButtons: true);
        Opened += (_, _) => _name.Focus();
    }

    public Snippet Result => new((_name.Text ?? "").Trim(), _sql.Text ?? "", (_group.Text ?? "").Trim());
}
