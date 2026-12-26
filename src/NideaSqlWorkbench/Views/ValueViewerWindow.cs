using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.Views;

/// <summary>Shows a value in full (text, or hex for binary), editable when the result is.</summary>
public sealed class ValueViewerWindow : Window
{
    private readonly TextBox _text;
    private readonly CheckBox _null;

    public ValueViewerWindow(string column, object? value, bool editable)
    {
        Title = $"Value: {column}";
        Width = 640;
        Height = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var full = value is null ? "" : ValueFormatter.FormatFull(value);
        _text = new TextBox
        {
            Text = full, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap, IsReadOnly = !editable,
            FontFamily = new FontFamily("JetBrains Mono, Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        _null = new CheckBox { Content = "NULL", IsChecked = value is null, IsEnabled = editable };
        var info = new TextBlock
        {
            Text = value switch
            {
                null => "NULL",
                byte[] b => $"{b.Length:N0} bytes",
                string s => $"{s.Length:N0} characters",
                _ => value.GetType().Name,
            },
            Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center,
        };
        var ok = new Button { Content = editable ? "Apply" : "Close", IsDefault = true, Classes = { "dialog", "accent" } };
        ok.Click += (_, _) => Close(editable);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "dialog" }, IsVisible = editable };
        cancel.Click += (_, _) => Close(false);
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(_null);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(info);
        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottom, Avalonia.Controls.Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(_text);
        Content = root;
        WindowTitleBar.Apply(this, captionButtons: true);
    }

    public string Text => _text.Text ?? "";
    public bool IsNull => _null.IsChecked == true;
}
