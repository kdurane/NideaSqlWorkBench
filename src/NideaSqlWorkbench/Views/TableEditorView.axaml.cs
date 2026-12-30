using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit.Document;
using NideaSqlWorkbench.Editor;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

public partial class TableEditorView : UserControl
{
    private readonly SqlEditorSupport _triggerSupport;
    private TableEditorViewModel? _vm;

    public TableEditorView()
    {
        InitializeComponent();
        _triggerSupport = new SqlEditorSupport(TriggerEditor, () => _vm?.Completion, () => _vm?.Schema, () => _vm?.AutoCompletion ?? false) { OneStatement = true };
        _triggerSupport.ExtraMenuItems = () => _vm is not { } vm ? [] :
        [
            new MenuItem { Header = "Beautify / Reformat", InputGesture = new KeyGesture(Key.B, KeyModifiers.Control), Command = vm.BeautifyTriggerCommand },
        ];
        TriggerEditor.AddHandler(KeyDownEvent, (_, e) =>
        {
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
            if (ctrl && e.Key == Key.B) { _vm?.BeautifyTriggerCommand.Execute(null); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        _triggerSupport.Attach(new TextDocument());
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = DataContext as TableEditorViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVmPropertyChanged;
        ShowSelectedTrigger();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TableEditorViewModel.SelectedTrigger)) ShowSelectedTrigger();
    }

    /// <summary>The editor shows the selected trigger's own document (each keeps its text, caret and undo).</summary>
    private void ShowSelectedTrigger()
    {
        if (_vm?.SelectedTrigger?.Document is { } doc && TriggerEditor.Document != doc) _triggerSupport.Attach(doc);
    }

    private void OnTriggerTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: TriggerRow row } && _vm is not null)
        {
            _vm.SelectTrigger(row);
            TriggerEditor.Focus();
        }
    }

    private void OnFindInTrigger(object? sender, RoutedEventArgs e) => _triggerSupport.OpenSearch();
}
