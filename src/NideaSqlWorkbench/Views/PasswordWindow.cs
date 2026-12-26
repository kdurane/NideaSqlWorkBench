using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Views;

/// <summary>Asks for a connection's password, with "Save password in keyring".</summary>
public sealed class PasswordWindow : Window
{
    private readonly TextBox _password = new() { PasswordChar = '•', RevealPassword = false };
    private readonly CheckBox _save = new() { Content = "Save password in the system keyring", IsChecked = true };

    public PasswordWindow(ConnectionProfile profile, bool retry)
    {
        Title = "Connect to MariaDB Server";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var ok = new Button { Content = "Connect", IsDefault = true, Classes = { "dialog", "accent" } };
        ok.Click += (_, _) => Close(true);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "dialog" } };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(18), Spacing = 6 };
        root.Children.Add(new TextBlock { Text = retry ? "Access denied. Please check the password." : "Please enter the password for:", TextWrapping = TextWrapping.Wrap });
        root.Children.Add(new TextBlock { Text = $"{profile.Name}  ({profile.Summary})", FontWeight = FontWeight.SemiBold });
        root.Children.Add(new TextBlock { Text = "Password", Margin = new Thickness(0, 8, 0, 0) });
        root.Children.Add(_password);
        root.Children.Add(_save);
        root.Children.Add(buttons);
        Content = root;
        WindowTitleBar.Apply(this, captionButtons: false);
        Opened += (_, _) => _password.Focus();
    }

    public string Password => _password.Text ?? "";
    public bool Save => _save.IsChecked == true;
}
