using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace NideaSqlWorkbench.Views;

/// <summary>Create Schema / Alter Schema: the name (fixed once made), character set and collation.</summary>
public sealed class SchemaWindow : Window
{
    private readonly TextBox _name;
    private readonly ComboBox _charset, _collation;
    private readonly IReadOnlyList<(string Collation, string Charset)> _collations;

    /// <param name="existing">The schema being altered, null for a new one.</param>
    public SchemaWindow(string? existing, string charset, string collation, IReadOnlyList<(string Collation, string Charset)> collations)
    {
        _collations = collations;
        Title = existing is null ? "Create Schema" : "Alter Schema";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _name = new TextBox { Text = existing ?? "", IsReadOnly = existing is not null };
        _charset = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = collations.Select(c => c.Charset).Where(c => c.Length > 0).Distinct().Order().ToList() };
        _collation = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _charset.SelectionChanged += (_, _) => FillCollations(null);
        _charset.SelectedItem = charset;
        FillCollations(collation);

        var ok = new Button { Content = existing is null ? "Create" : "Apply", IsDefault = true, Classes = { "dialog", "accent" }, IsEnabled = existing is not null };
        _name.TextChanged += (_, _) => ok.IsEnabled = !string.IsNullOrWhiteSpace(_name.Text);
        ok.Click += (_, _) => Close(true);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "dialog" } };
        cancel.Click += (_, _) => Close(false);
        var form = new Grid { Classes = { "form" }, ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), RowDefinitions = RowDefinitions.Parse("Auto,Auto,Auto") };
        void Row(int row, string label, Control c)
        {
            var text = new TextBlock { Text = label };
            Grid.SetRow(text, row);
            Grid.SetRow(c, row);
            Grid.SetColumn(c, 1);
            form.Children.Add(text);
            form.Children.Add(c);
        }
        Row(0, "Name", _name);
        Row(1, "Character set", _charset);
        Row(2, "Collation", _collation);
        Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 10,
            Children =
            {
                form,
                new TextBlock
                {
                    Classes = { "muted" }, TextWrapping = TextWrapping.Wrap,
                    Text = existing is null ? "The character set and collation are what new tables get unless they say otherwise."
                        : "Only tables made from now on get the new character set and collation: existing ones keep theirs. A schema can't be renamed; use Copy Schema.",
                },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { ok, cancel } },
            },
        };
        WindowTitleBar.Apply(this, captionButtons: false);
        Opened += (_, _) => (existing is null ? (Control)_name : _charset).Focus();
    }

    private const string Default = "(the character set's default)";

    private void FillCollations(string? select)
    {
        var list = _collations.Where(c => c.Charset == Charset).Select(c => c.Collation).Order().Prepend(Default).ToList();
        _collation.ItemsSource = list;
        _collation.SelectedItem = select is not null && list.Contains(select) ? select : Default;
    }

    public string SchemaName => (_name.Text ?? "").Trim();
    public string Charset => _charset.SelectedItem as string ?? "";
    /// <summary>Empty: the character set's default.</summary>
    public string Collation => _collation.SelectedItem is string s && s != Default ? s : "";
}
