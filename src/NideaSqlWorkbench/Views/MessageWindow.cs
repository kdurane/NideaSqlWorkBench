using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace NideaSqlWorkbench.Views;

/// <summary>Message / confirmation dialog: a message, optional detail (shown as selectable SQL), OK and Cancel.</summary>
public sealed class MessageWindow : Window
{
    public MessageWindow(string title, string message, string? detail, string okText, string? cancelText, bool isError = false)
    {
        Title = title;
        Width = detail is null ? 460 : 720;
        SizeToContent = detail is null ? SizeToContent.Height : SizeToContent.Manual;
        Height = detail is null ? double.NaN : 480;
        CanResize = detail is not null;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var ok = new Button { Content = okText, IsDefault = true, Classes = { "dialog", "accent" } };
        ok.Click += (_, _) => Close(true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        if (cancelText is not null)
        {
            var cancel = new Button { Content = cancelText, IsCancel = true, Classes = { "dialog" } };
            cancel.Click += (_, _) => Close(false);
            buttons.Children.Add(cancel);
        }

        var icon = new PathIcon { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 14, 0) };
        icon[!PathIcon.DataProperty] = this.GetResourceObservable(isError ? "Icon.Error" : cancelText is null ? "Icon.Info" : "Icon.Warning").ToBinding();
        icon[!ForegroundProperty] = this.GetResourceObservable(isError ? "AppErrorBrush" : "AppAccentBrush").ToBinding();

        var text = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var top = new DockPanel();
        DockPanel.SetDock(icon, Avalonia.Controls.Dock.Left);
        top.Children.Add(icon);
        top.Children.Add(text);

        var root = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(top, Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(buttons);
        if (detail is not null)
        {
            root.Children.Add(new TextBox
            {
                Text = detail, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(0, 12, 0, 0),
                FontFamily = new FontFamily("JetBrains Mono, Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"), FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Top,
            });
        }
        Content = root;
        WindowTitleBar.Apply(this, captionButtons: detail is not null);
    }
}

/// <summary>Asks for one line of text.</summary>
public sealed class PromptWindow : Window
{
    private readonly TextBox _box;

    public PromptWindow(string title, string message, string initial)
    {
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _box = new TextBox { Text = initial, Margin = new Thickness(0, 8, 0, 0) };
        var ok = new Button { Content = "OK", IsDefault = true, Classes = { "dialog", "accent" } };
        ok.Click += (_, _) => Close(true);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "dialog" } };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(_box);
        root.Children.Add(buttons);
        Content = root;
        WindowTitleBar.Apply(this, captionButtons: false);
        Opened += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    public string Value => _box.Text ?? "";
}

/// <summary>A question answered with one of several buttons, or Cancel (null).</summary>
public sealed class ChoiceWindow : Window
{
    public ChoiceWindow(string title, string message, IReadOnlyList<string> answers)
    {
        Title = title;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 14, 0, 0) };
        for (var i = 0; i < answers.Count; i++)
        {
            var answer = i;
            var b = new Button { Content = answers[i], IsDefault = i == 0, Classes = { "dialog" } };
            if (i == 0) b.Classes.Add("accent");
            b.Click += (_, _) => Close((int?)answer);
            buttons.Children.Add(b);
        }
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "dialog" } };
        cancel.Click += (_, _) => Close((int?)null);
        buttons.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(buttons);
        Content = root;
        WindowTitleBar.Apply(this, captionButtons: false);
    }
}

/// <summary>Picks one of a list of options, or Cancel (null).</summary>
public sealed class PickWindow : Window
{
    public PickWindow(string title, string message, IReadOnlyList<string> options, int selected)
    {
        Title = title;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var list = new ComboBox { ItemsSource = options, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 10, 0, 0) };
        var ok = new Button { Content = "OK", IsDefault = true, Classes = { "dialog", "accent" } };
        ok.Click += (_, _) => Close(list.SelectedIndex < 0 ? null : (int?)list.SelectedIndex);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "dialog" } };
        cancel.Click += (_, _) => Close((int?)null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(list);
        root.Children.Add(buttons);
        Content = root;
        WindowTitleBar.Apply(this, captionButtons: false);
    }
}
