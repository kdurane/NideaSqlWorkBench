using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Search;
using NideaSqlWorkbench.Core.Completion;
using NideaSqlWorkbench.Core.Db;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Editor;

/// <summary>
/// What every SQL text editor in the app gets: our colouring (following the theme), error underlines with tooltips,
/// find/replace, the selected word marked elsewhere, details of the name under the pointer, completion as you type and on Ctrl+Space, and Ctrl+/ to comment lines. Views add their own keys.
/// </summary>
public sealed class SqlEditorSupport
{
    private static readonly HashSet<string> CompleteAfterSpace =
        [with(StringComparer.OrdinalIgnoreCase), "FROM", "JOIN", "INTO", "UPDATE", "TABLE", "USE", "CALL", "DESCRIBE", "DESC", "TRUNCATE", "WHERE", "AND", "OR", "ON", "SELECT", "BY", "SET"];

    private readonly TextEditor _editor;
    private readonly Services.AppSettings? _settings = App.Services?.GetService(typeof(Services.AppSettings)) as Services.AppSettings;
    private readonly Func<CompletionEngine?> _engine;
    private readonly Func<string?> _schema;
    private readonly Func<bool> _autoComplete;
    private SqlColorizer? _colorizer;
    private CompletionWindow? _completion;
    private CancellationTokenSource? _completionCts;
    private readonly Avalonia.Threading.DispatcherTimer _idle = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private CancellationTokenSource? _checkCts;
    private FoldingManager? _folding;
    private readonly SameWordRenderer _sameWord;
    private HoverResult? _hover;      // the name whose details are showing
    private int _hoverRequest;
    private int? _clickedAt;          // no popup over a name just clicked, until the pointer has rested elsewhere
    private readonly Dictionary<string, SyntaxError?> _checked = [];

    public SqlEditorSupport(TextEditor editor, Func<CompletionEngine?> engine, Func<string?> schema, Func<bool> autoComplete)
    {
        _editor = editor;
        _engine = engine;
        _schema = schema;
        _autoComplete = autoComplete;
        Search = SearchPanel.Install(editor);
        editor.Options.ConvertTabsToSpaces = true;
        editor.Options.IndentationSize = 4;
        editor.Options.EnableHyperlinks = false;
        editor.Options.EnableEmailHyperlinks = false;
        editor.Options.HighlightCurrentLine = true;
        editor.TextArea.TextEntered += OnTextEntered;
        editor.TextArea.TextEntering += OnTextEntering;
        editor.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        editor.TextArea.TextView.PointerMoved += OnPointerMoved;
        editor.TextArea.TextView.PointerHover += OnPointerHover;
        editor.TextArea.TextView.PointerExited += (_, _) => CloseHover();
        editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => CloseHover();
        editor.TextArea.TextView.BackgroundRenderers.Add(_sameWord = new SameWordRenderer(editor.TextArea) { IsEnabled = _settings?.HighlightSameWord != false });
        editor.ActualThemeVariantChanged += (_, _) => ApplyTheme();
        editor.TextArea.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        // a gap between the line numbers and the text (otherwise the text touches them)
        editor.TextArea.LeftMargins.Add(new Avalonia.Controls.Shapes.Rectangle { Width = 8, Fill = Brushes.Transparent });
        // settings live for the whole app: only listen while on screen, or a closed tab (and its results) is never freed
        if (_settings is { } st)
        {
            editor.AttachedToVisualTree += (_, _) =>
            {
                st.PropertyChanged += OnSettingChanged;
                ApplyBoldKeywords();
                _sameWord.IsEnabled = st.HighlightSameWord;
            };
            editor.DetachedFromVisualTree += (_, _) => st.PropertyChanged -= OnSettingChanged;
        }
        editor.ContextMenu = BuildContextMenu();
        _idle.Tick += (_, _) =>
        {
            _idle.Stop();
            _ = LookAsync();
        };
        editor.AttachedToVisualTree += (_, _) => LookSoon();
        editor.DetachedFromVisualTree += (_, _) =>
        {
            _idle.Stop();
            _checkCts?.Cancel();
            CloseHover();
        };
        editor.TextChanged += (_, _) =>
        {
            CloseHover();
            _clickedAt = null;
            LookSoon();
        };
    }

    // ---------------------------------------------------------------- folding and syntax, once typing pauses

    /// <summary>Checks statements against the server's grammar; null while not connected. Set by views that want it.</summary>
    public Func<SyntaxChecker?>? Syntax { get; set; }

    /// <summary>The text is one statement whatever ';' it has (a routine's or trigger's DDL), not a script.</summary>
    public bool OneStatement { get; init; }

    /// <summary>How the session reads '\\' in strings (see <see cref="SqlScript"/>).</summary>
    public Func<bool> BackslashEscapes { get; init; } = () => true;

    private const int MaxFoldedText = 2_000_000;
    private const int MaxChecksAtOnce = 40;

    private void LookSoon()
    {
        _idle.Stop();
        _idle.Start();
    }

    private async Task LookAsync()
    {
        _checkCts?.Cancel();
        var cts = _checkCts = new CancellationTokenSource();
        var doc = _editor.Document;
        if (doc is null || doc.TextLength > MaxFoldedText) return;
        var version = doc.Version;
        var text = doc.Text;
        var backslash = BackslashEscapes();
        bool Current() => !cts.IsCancellationRequested && ReferenceEquals(doc, _editor.Document) && version.CompareAge(doc.Version) == 0;
        try
        {
            if (_folding is { } folding && _settings?.CodeFolding != false)
            {
                var regions = await Task.Run(() => OneStatement ? SqlFolding.Find("DELIMITER \u0001\n" + text + "\u0001") : SqlFolding.Find(text, backslash), cts.Token);
                if (!Current() || folding != _folding) return;
                var shift = OneStatement ? 12 : 0;
                folding.UpdateFoldings(regions.Where(r => r.Start >= shift && r.End - shift <= text.Length)
                    .Select(r => new NewFolding(r.Start - shift, r.End - shift) { Name = r.Title }), -1);
            }
            await CheckSyntaxAsync(text, backslash, Current, cts.Token);
        }
        catch (OperationCanceledException) { }
    }

    private async Task CheckSyntaxAsync(string text, bool backslash, Func<bool> current, CancellationToken ct)
    {
        if (SyntaxErrors is not { } markers) return;
        if (Syntax?.Invoke() is not { } checker || _settings?.SyntaxCheck == false)
        {
            markers.Clear();
            return;
        }
        var statements = OneStatement ? [new SqlStatement(text, 0, text.Length, 1)] : await Task.Run(() => SqlScript.Split(text, backslash), ct);
        // those nearest the caret first: a long script is checked as it's worked through, not all at once
        var caret = _editor.CaretOffset;
        var near = statements.Where(s => s.Text.Trim().Length > 0).OrderBy(s => caret < s.Start ? s.Start - caret : Math.Max(0, caret - s.End)).Take(MaxChecksAtOnce).ToList();
        if (_checked.Count > 500) _checked.Clear();
        foreach (var s in near)
        {
            if (_checked.ContainsKey(s.Text)) continue;
            var error = await Task.Run(() => checker.CheckAsync(s.Text, ct), ct);
            if (!current()) return;
            _checked[s.Text] = error;
        }
        if (!current()) return;
        markers.Clear();
        foreach (var s in near)
            if (_checked.GetValueOrDefault(s.Text) is { } e) markers.Add(s.Start + e.Start, e.Length, e.Message);
    }

    /// <summary>Folds everything away, or opens it all.</summary>
    public void FoldAll(bool folded)
    {
        foreach (var f in _folding?.AllFoldings ?? []) f.IsFolded = folded;
    }

    private void InstallFolding()
    {
        if (_folding is not null) FoldingManager.Uninstall(_folding);
        _folding = _settings?.CodeFolding == false ? null : FoldingManager.Install(_editor.TextArea);
        ApplyFoldingColours();
    }

    private void ApplyFoldingColours()
    {
        if (_editor.TextArea.LeftMargins.OfType<FoldingMargin>().FirstOrDefault() is not { } margin) return;
        IBrush? B(string key) => _editor.TryFindResource(key, _editor.ActualThemeVariant, out var v) ? v as IBrush : null;
        margin.FoldingMarkerBrush = B("EditorLineNumberBrush") ?? Brushes.Gray;
        margin.FoldingMarkerBackgroundBrush = B("EditorBackgroundBrush") ?? Brushes.Transparent;
        margin.SelectedFoldingMarkerBrush = B("AppAccentBrush") ?? Brushes.Gray;
        margin.SelectedFoldingMarkerBackgroundBrush = margin.FoldingMarkerBackgroundBrush;
        FoldingElementGenerator.TextBrush = B("EditorLineNumberBrush") ?? Brushes.Gray;
    }

    private void OnSettingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Services.AppSettings.BoldKeywords)) ApplyBoldKeywords();
        else if (e.PropertyName == nameof(Services.AppSettings.CodeFolding)) { InstallFolding(); LookSoon(); }
        else if (e.PropertyName == nameof(Services.AppSettings.SyntaxCheck)) LookSoon();
        else if (e.PropertyName == nameof(Services.AppSettings.HighlightSameWord)) _sameWord.IsEnabled = _settings?.HighlightSameWord != false;
    }

    private void ApplyBoldKeywords()
    {
        if (_colorizer is null || _settings is null || _colorizer.BoldKeywords == _settings.BoldKeywords) return;
        _colorizer.BoldKeywords = _settings.BoldKeywords;
        _editor.TextArea.TextView.Redraw();
    }

    /// <summary>Items a view adds to the right-click menu (run, beautify...), after the editing ones.</summary>
    public Func<IEnumerable<Control>>? ExtraMenuItems { get; set; }

    /// <summary>A right click outside the selection moves the caret there (so "execute current" runs what was clicked).</summary>
    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        CloseHover();
        _clickedAt = OffsetUnder(e);
        if (!e.GetCurrentPoint(_editor.TextArea).Properties.IsRightButtonPressed) return;
        var view = _editor.TextArea.TextView;
        if (view.GetPosition(e.GetPosition(view) + view.ScrollOffset) is not { } pos) return;
        var offset = _editor.Document.GetOffset(pos.Location);
        var sel = _editor.TextArea.Selection;
        if (!sel.IsEmpty && offset >= _editor.SelectionStart && offset <= _editor.SelectionStart + _editor.SelectionLength) return;
        _editor.TextArea.ClearSelection();
        _editor.CaretOffset = offset;
    }

    /// <summary>The editor's right-click menu: undo/redo, cut/copy/paste, select all, find, comment, then the view's items.</summary>
    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, string? gesture, Action action) =>
            new() { Header = header, InputGesture = gesture is null ? null : KeyGesture.Parse(gesture), Command = new Relay(action) };
        var undo = Item("Undo", "Ctrl+Z", () => _editor.Undo());
        var redo = Item("Redo", "Ctrl+Y", () => _editor.Redo());
        var cut = Item("Cut", "Ctrl+X", _editor.Cut);
        var copy = Item("Copy", "Ctrl+C", _editor.Copy);
        var paste = Item("Paste", "Ctrl+V", _editor.Paste);
        var delete = Item("Delete", "Delete", () => { if (_editor.SelectionLength > 0) _editor.SelectedText = ""; });
        menu.Opening += (_, _) =>
        {
            var hasSel = _editor.SelectionLength > 0;
            var readOnly = _editor.IsReadOnly;
            undo.IsEnabled = _editor.CanUndo && !readOnly;
            redo.IsEnabled = _editor.CanRedo && !readOnly;
            cut.IsEnabled = hasSel && !readOnly;
            copy.IsEnabled = hasSel;
            delete.IsEnabled = hasSel && !readOnly;
            paste.IsEnabled = !readOnly;
            var items = new List<Control>
            {
                undo, redo, new Separator(), cut, copy, paste, delete, new Separator(),
                Item("Select All", "Ctrl+A", () => _editor.SelectAll()),
                Item("Find / Replace…", "Ctrl+F", OpenSearch),
                Item("Comment / Uncomment Lines   (Ctrl+/)", null, ToggleComment),
                Item("Fold All", null, () => FoldAll(true)),
                Item("Unfold All", null, () => FoldAll(false)),
            };
            if (ExtraMenuItems?.Invoke() is { } extra && extra.Any())
            {
                items.Add(new Separator());
                items.AddRange(extra);
            }
            menu.ItemsSource = items;
        };
        return menu;
    }

    private sealed class Relay(Action action) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => action();
    }

    public SearchPanel Search { get; }
    /// <summary>Where statements that were run failed.</summary>
    public ErrorMarkerRenderer? Errors { get; private set; }
    /// <summary>Where the text isn't valid SQL (checked while typing).</summary>
    public ErrorMarkerRenderer? SyntaxErrors { get; private set; }

    /// <summary>Shows a document (colouring and error markers belong to it).</summary>
    public void Attach(TextDocument document)
    {
        _editor.Document = document;
        var view = _editor.TextArea.TextView;
        if (_colorizer is not null) view.LineTransformers.Remove(_colorizer);
        _colorizer = new SqlColorizer(document) { BoldKeywords = _settings?.BoldKeywords ?? true };
        view.LineTransformers.Add(_colorizer);
        if (Errors is not null) view.BackgroundRenderers.Remove(Errors);
        Errors = new ErrorMarkerRenderer(view, document);
        view.BackgroundRenderers.Add(Errors);
        if (SyntaxErrors is not null) view.BackgroundRenderers.Remove(SyntaxErrors);
        SyntaxErrors = new ErrorMarkerRenderer(view, document);
        view.BackgroundRenderers.Add(SyntaxErrors);
        InstallFolding();
        LookSoon();
        ApplyTheme();
    }

    public void ApplyTheme()
    {
        if (_colorizer is null) return;
        var theme = _editor.ActualThemeVariant;
        _colorizer.SetPalette(key => _editor.TryFindResource(key, theme, out var v) && v is Color c ? c : null);
        if (Errors is not null && _editor.TryFindResource("SqlErrorColor", theme, out var ec) && ec is Color err)
        {
            Errors.Brush = new SolidColorBrush(err);
            SyntaxErrors?.Brush = Errors.Brush;
        }
        ApplyFoldingColours();
        if (_editor.TryFindResource("EditorSelectionBrush", theme, out var sel) && sel is IBrush sb)
            _editor.TextArea.SelectionBrush = sb;
        if (_editor.TryFindResource("EditorCurrentLineBrush", theme, out var cl) && cl is IBrush clb)
            _editor.TextArea.TextView.CurrentLineBackground = clb;
        if (_editor.TryFindResource("EditorSameWordBrush", theme, out var sw) && sw is IBrush swb)
            _sameWord.Brush = swb;
        _editor.TextArea.TextView.Redraw();
    }

    public void OpenSearch()
    {
        _editor.TextArea.Focus();
        Search.Open();
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (Errors is null) return;
        var view = _editor.TextArea.TextView;
        var message = ErrorAt(e);
        if (message is null && _hover is { } h && OffsetUnder(e) is { } at && at >= h.Start && at < h.Start + h.Length) return;   // still on the name
        CloseHover();
        ToolTip.SetTip(view, message);
        ToolTip.SetIsOpen(view, message is not null);
    }

    private string? ErrorAt(PointerEventArgs e)
    {
        var view = _editor.TextArea.TextView;
        if (view.GetPosition(e.GetPosition(view) + view.ScrollOffset) is not { } p) return null;
        var offset = _editor.Document.GetOffset(p.Location);
        return Errors?.MessageAt(offset) ?? SyntaxErrors?.MessageAt(offset);
    }

    /// <summary>The character under the pointer; null when it isn't over text.</summary>
    private int? OffsetUnder(PointerEventArgs e)
    {
        var view = _editor.TextArea.TextView;
        return _editor.Document is { } doc && view.GetPositionFloor(e.GetPosition(view) + view.ScrollOffset) is { } p ? doc.GetOffset(p.Location) : null;
    }

    /// <summary>The pointer rests on a name: say what it is, unless there's an error to tell or a menu or list is open.</summary>
    private async void OnPointerHover(object? sender, PointerEventArgs e)
    {
        try
        {
            var (names, functions) = (_settings?.HoverDetails != false, _settings?.FunctionHints != false);
            if ((!names && !functions) || _hover is not null || _completion is not null || _editor.ContextMenu?.IsOpen == true) return;
            var buttons = e.GetCurrentPoint(null).Properties;
            if (buttons.IsLeftButtonPressed || buttons.IsRightButtonPressed) return;
            if (_engine() is not { } engine || OffsetUnder(e) is not { } offset || ErrorAt(e) is not null) return;
            var doc = _editor.Document;
            if (doc.TextLength > MaxFoldedText) return;
            var (text, schema, request) = (doc.Text, _schema(), ++_hoverRequest);
            var hover = await Task.Run(() => engine.DescribeAsync(text, offset, schema, names, functions));
            // the pointer moved, or the text changed, while the schema was being read
            if (request != _hoverRequest) return;
            // after a double-click it would cover the words that just lit up
            if (hover is not null && _clickedAt >= hover.Start && _clickedAt < hover.Start + hover.Length) return;
            _clickedAt = null;
            if (hover is null || _completion is not null || _editor.ContextMenu?.IsOpen == true) return;
            var view = _editor.TextArea.TextView;
            _hover = hover;
            ToolTip.SetTip(view, HoverTip.Build(hover));
            ToolTip.SetIsOpen(view, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // only a hint: never worth an error message
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private void CloseHover()
    {
        _hoverRequest++;
        if (_hover is null) return;
        _hover = null;
        var view = _editor.TextArea.TextView;
        ToolTip.SetIsOpen(view, false);
        ToolTip.SetTip(view, null);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (ctrl && e.Key == Key.Space)
        {
            _ = ShowCompletionAsync(explicitRequest: true);
            e.Handled = true;
        }
        else if (ctrl && e.Key is Key.OemQuestion or Key.Divide)
        {
            ToggleComment();
            e.Handled = true;
        }
    }

    /// <summary>Ctrl+/: comments or uncomments the selected lines with "-- ".</summary>
    public void ToggleComment()
    {
        var doc = _editor.Document;
        var first = doc.GetLineByOffset(_editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset);
        var last = doc.GetLineByOffset(_editor.SelectionLength > 0 ? _editor.SelectionStart + _editor.SelectionLength : _editor.CaretOffset);
        var lines = new List<DocumentLine>();
        for (var l = first; l is not null && l.LineNumber <= last.LineNumber; l = l.NextLine) lines.Add(l);
        var allCommented = lines.Where(l => doc.GetText(l).Trim().Length > 0).All(l => doc.GetText(l).TrimStart().StartsWith("--"));
        doc.BeginUpdate();
        try
        {
            foreach (var l in Enumerable.Reverse(lines))
            {
                var text = doc.GetText(l);
                if (allCommented)
                {
                    var i = text.IndexOf("--", StringComparison.Ordinal);
                    if (i >= 0) doc.Remove(l.Offset + i, text.Length > i + 2 && text[i + 2] == ' ' ? 3 : 2);
                }
                else if (text.Trim().Length > 0 || lines.Count == 1)
                    doc.Insert(l.Offset, "-- ");
            }
        }
        finally { doc.EndUpdate(); }
    }

    // ---------------------------------------------------------------- completion

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        // a character that can't be part of a name accepts the selected suggestion
        if (_completion is not null && e.Text is { Length: > 0 } t && !char.IsLetterOrDigit(t[0]) && t[0] != '_' && t[0] != '$')
        {
            if (t[0] is ' ' or '\t' or '\n') { _completion.Close(); return; }
            _completion.CompletionList.RequestInsertion(e);
        }
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (!_autoComplete() || e.Text is not { Length: > 0 } t || _completion is not null) return;
        var doc = _editor.Document;
        var c = t[0];
        if (c is '.' or '@')
            _ = ShowCompletionAsync(false);
        else if (char.IsLetter(c) || c == '_')
        {
            // start after the second letter of a word, so short words don't pop a list every time
            var offset = _editor.CaretOffset;
            var start = offset;
            while (start > 0 && (char.IsLetterOrDigit(doc.GetCharAt(start - 1)) || doc.GetCharAt(start - 1) == '_')) start--;
            if (offset - start >= 2) _ = ShowCompletionAsync(false);
        }
        else if (c == ' ')
        {
            var end = _editor.CaretOffset - 1;
            var start = end;
            while (start > 0 && char.IsLetter(doc.GetCharAt(start - 1))) start--;
            if (end > start && CompleteAfterSpace.Contains(doc.GetText(start, end - start)))
                _ = ShowCompletionAsync(false);
        }
    }

    public async Task ShowCompletionAsync(bool explicitRequest)
    {
        if (_engine() is not { } engine) return;
        _completionCts?.Cancel();
        var cts = _completionCts = new CancellationTokenSource();
        var text = _editor.Document.Text;
        var caret = _editor.CaretOffset;
        var schema = _schema();
        CompletionResult result;
        try
        {
            result = await Task.Run(() => engine.CompleteAsync(text, caret, schema, cts.Token), cts.Token);
        }
        catch (OperationCanceledException) { return; }
        if (cts.IsCancellationRequested || _editor.CaretOffset != caret || _completion is not null || result.Items.Count == 0) return;
        var prefix = result.Prefix;
        if (!explicitRequest && result.Items.Count == 1 && result.Items[0].Label.Equals(prefix, StringComparison.OrdinalIgnoreCase)) return;
        if (!explicitRequest && prefix.Length > 0 && !result.Items.Any(i => i.Label.Contains(prefix, StringComparison.OrdinalIgnoreCase))) return;

        var window = new CompletionWindow(_editor.TextArea)
        {
            StartOffset = result.ReplaceStart,
            EndOffset = caret,
            CloseWhenCaretAtBeginning = !explicitRequest,
            CloseAutomatically = true,
            MinWidth = 300,
        };
        window.CompletionList.IsFiltering = true;
        foreach (var item in result.Items) window.CompletionList.CompletionData.Add(new SqlCompletionData(item));
        window.Closed += (_, _) => { if (_completion == window) _completion = null; };
        _completion = window;
        window.Show();
        if (prefix.Length > 0) window.CompletionList.SelectItem(prefix);
    }
}
