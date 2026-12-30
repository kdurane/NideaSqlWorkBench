using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NideaSqlWorkbench.Editor;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

/// <summary>
/// The SQL editor tab: the editor (with Editor/SqlEditorSupport: colouring, completion, error underlines, find), the run
/// shortcuts, and the results under a splitter.
/// </summary>
public partial class SqlEditorView : UserControl, ISqlEditorView
{
    private readonly SqlEditorSupport _support;
    private SqlEditorViewModel? _vm;
    private GridLength _resultsHeight = new(0.42, GridUnitType.Star);

    public SqlEditorView()
    {
        InitializeComponent();
        _support = new SqlEditorSupport(Editor, () => _vm?.Completion, () => _vm?.CurrentSchema, () => _vm?.Settings.App.AutoCompletion ?? false)
        {
            BackslashEscapes = () => _vm?.BackslashEscapes ?? true,
            Syntax = () => _vm?.Syntax,
        };
        var caretRest = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        caretRest.Tick += (_, _) => { caretRest.Stop(); _vm?.CaretSettled(); };
        Editor.TextArea.Caret.PositionChanged += (_, _) => { caretRest.Stop(); caretRest.Start(); };
        Editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        Splitter.DragCompleted += (_, _) => _resultsHeight = Split.RowDefinitions[2].Height;
        _support.ExtraMenuItems = () => _vm is not { } vm ? [] :
        [
            new MenuItem { Header = "Execute Current Statement", InputGesture = new KeyGesture(Key.Enter, KeyModifiers.Control), Command = vm.ExecuteCurrentCommand },
            new MenuItem { Header = "Execute All or Selection", InputGesture = new KeyGesture(Key.Enter, KeyModifiers.Control | KeyModifiers.Shift), Command = vm.ExecuteAllCommand },
            new MenuItem { Header = "Execute All or Selection to Text", Command = vm.ExecuteAllToTextCommand },
            new MenuItem { Header = "Execute Current Statement, Vertical Text", Command = vm.ExecuteCurrentVerticalCommand },
            new MenuItem { Header = "Explain Current Statement", InputGesture = new KeyGesture(Key.X, KeyModifiers.Control | KeyModifiers.Alt), Command = vm.ExplainCommand },
            new Separator(),
            new MenuItem { Header = "Beautify / Reformat", InputGesture = new KeyGesture(Key.B, KeyModifiers.Control), Command = vm.BeautifyCommand },
            new MenuItem { Header = "Save as Snippet…", Command = vm.SaveSnippetCommand },
            new MenuItem { Header = "Help on This Word", InputGesture = new KeyGesture(Key.F1), Command = vm.HelpCommand },
        ];
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.View = null;
            _vm.PropertyChanged -= OnVmChanged;
        }
        _vm = DataContext as SqlEditorViewModel;
        if (_vm is null) return;
        _vm.View = this;
        _vm.PropertyChanged += OnVmChanged;
        _support.Attach(_vm.Document);
        Editor.ShowLineNumbers = _vm.Settings.App.ShowLineNumbers;
        UpdateResultsRow();
        if (_vm.InitialCaret > 0) Editor.CaretOffset = Math.Min(_vm.InitialCaret, Editor.Document.TextLength);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() => Editor.TextArea.Focus(), DispatcherPriority.Background);
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SqlEditorViewModel.ResultsVisible)) UpdateResultsRow();
    }

    private void UpdateResultsRow()
    {
        var rows = Split.RowDefinitions;
        if (_vm?.ResultsVisible == true)
        {
            rows[0].Height = new GridLength(1 - _resultsHeight.Value, GridUnitType.Star);
            rows[2].Height = _resultsHeight.IsAbsolute || _resultsHeight.Value <= 0 ? new GridLength(0.42, GridUnitType.Star) : _resultsHeight;
        }
        else
        {
            rows[0].Height = new GridLength(1, GridUnitType.Star);
            rows[2].Height = new GridLength(0);
        }
    }

    // ---------------------------------------------------------------- ISqlEditorView

    public int CaretOffset
    {
        get => Editor.CaretOffset;
        set => Editor.CaretOffset = Math.Clamp(value, 0, Editor.Document.TextLength);
    }

    public int SelectionStart => Editor.SelectionStart;
    public int SelectionLength => Editor.SelectionLength;

    public void Select(int start, int length)
    {
        if (start < 0 || start > Editor.Document.TextLength) return;
        Editor.TextArea.Caret.Offset = Math.Min(start + length, Editor.Document.TextLength);
        Editor.Select(start, Math.Min(length, Editor.Document.TextLength - start));
    }

    public void MarkError(int start, int length, string message) => _support.Errors?.Add(start, length, message);

    public void ClearErrors() => _support.Errors?.Clear();

    public void FocusEditor() => Dispatcher.UIThread.Post(() => Editor.TextArea.Focus());

    // ---------------------------------------------------------------- keys

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        switch (e.Key)
        {
            case Key.Enter when ctrl && shift: _vm.ExecuteAllCommand.Execute(null); break;
            case Key.Enter when ctrl: _vm.ExecuteCurrentCommand.Execute(null); break;
            case Key.X when ctrl && alt: _vm.ExplainCommand.Execute(null); break;
            case Key.B when ctrl: _vm.BeautifyCommand.Execute(null); break;
            case Key.F1: _vm.HelpCommand.Execute(null); break;
            case Key.F5 when !ctrl: _vm.ExecuteAllCommand.Execute(null); break;
            default: return;
        }
        e.Handled = true;
    }

    private void ForResult(object? sender, Func<SqlEditorViewModel, CommunityToolkit.Mvvm.Input.IAsyncRelayCommand> command)
    {
        if (_vm is { } vm && (sender as Control)?.DataContext is ResultSetViewModel r) command(vm).Execute(r);
    }

    private void OnRenameResult(object? sender, RoutedEventArgs e) => ForResult(sender, vm => vm.RenameResultCommand);
    private void OnCloseResult(object? sender, RoutedEventArgs e) => ForResult(sender, vm => vm.CloseResultCommand);
    private void OnCloseOtherResults(object? sender, RoutedEventArgs e) => ForResult(sender, vm => vm.CloseOtherResultsCommand);
    private void OnCloseAllResults(object? sender, RoutedEventArgs e) => ForResult(sender, vm => vm.CloseAllResultsCommand);

    private void OnFind(object? sender, RoutedEventArgs e) => _support.OpenSearch();
}
