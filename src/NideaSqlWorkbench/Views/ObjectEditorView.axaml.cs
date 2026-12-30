using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NideaSqlWorkbench.Editor;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

/// <summary>The view / routine / trigger / event editor tab (ViewModels/ObjectEditorViewModel).</summary>
public partial class ObjectEditorView : UserControl
{
    private readonly SqlEditorSupport _support;
    private ObjectEditorViewModel? _vm;

    public ObjectEditorView()
    {
        InitializeComponent();
        _support = new SqlEditorSupport(Editor, () => _vm?.Completion, () => _vm?.Schema, () => _vm?.AutoCompletion ?? false)
        {
            OneStatement = true,
            Syntax = () => _vm?.Connection?.Syntax,
        };
        _support.ExtraMenuItems = () => _vm is not { } vm ? [] :
        [
            new MenuItem { Header = "Beautify / Reformat", InputGesture = new KeyGesture(Key.B, KeyModifiers.Control), Command = vm.BeautifyCommand },
            new MenuItem { Header = "Apply…", InputGesture = new KeyGesture(Key.Enter, KeyModifiers.Control | KeyModifiers.Shift), Command = vm.ApplyCommand },
        ];
        Editor.AddHandler(KeyDownEvent, (_, e) =>
        {
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
            if (ctrl && e.Key == Key.B) { _vm?.BeautifyCommand.Execute(null); e.Handled = true; }
            else if (ctrl && e.Key is Key.Enter or Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { _vm?.ApplyCommand.Execute(null); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as ObjectEditorViewModel;
        if (_vm is not null) _support.Attach(_vm.Document);
    }

    private void OnFind(object? sender, RoutedEventArgs e) => _support.OpenSearch();
}
