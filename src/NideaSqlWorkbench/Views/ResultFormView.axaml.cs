using Avalonia.Controls;
using Avalonia.Input;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

/// <summary>The form editor of a result: one record at a time.</summary>
public partial class ResultFormView : UserControl
{
    public ResultFormView()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (DataContext is not ResultFormViewModel vm || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Key is not (Key.PageDown or Key.PageUp)) return;
            Focus();   // the box being typed in saves as it's left, before the record changes
            (e.Key == Key.PageDown ? vm.NextCommand : vm.PreviousCommand).Execute(null);
            e.Handled = true;
        };
        Focusable = true;
    }
}
